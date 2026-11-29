using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RSS_II_RGB.Core.Input;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows.Interop;

namespace RSS_II_RGB.Windows;

/// <summary>
/// Global key listener via a WH_KEYBOARD_LL hook. The hook lives on its own
/// thread with a message pump (LL hooks require one), so the UI/engine threads
/// stay free. Only key identity + timing leave this class — never key content.
/// Input that a program synthesised is left out: a password manager that types would
/// otherwise show the password on the keys.
/// </summary>
public sealed class Win32KeyboardHook : IKeyboardHook
{
    // The unmanaged hook proc must be static; route to the single live instance.
    private static Win32KeyboardHook? _instance;

    private readonly ScancodeResolver _resolver;
    private readonly FailureLog _failures;
    private volatile nint _hook;
    private long _lastCallback; // tick count; a sign of life, so injected input counts
    private Thread? _thread;
    private Task<uint>? _ready; // the hook thread's id once it can take WM_QUIT; fails when Windows refuses the hook

    public Win32KeyboardHook(KeyboardProfile profile, ILogSink log)
    {
        _failures = new FailureLog(log);
        _resolver = new ScancodeResolver(profile);
    }

    public event Action<KeyEvent>? KeyChanged;

    /// <summary>True once the low-level hook is installed.</summary>
    public bool IsInstalled => _hook != 0;

    /// <summary>Throws <see cref="Win32Exception"/> when Windows refuses the hook.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_thread is not null)
        {
            return;
        }

        var ready = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ready = ready.Task;
        Volatile.Write(ref _instance, this);
        _thread = new Thread(() => MessageLoop(ready)) { IsBackground = true, Name = "rss-kbd-hook" };
        _thread.Start();
        await _ready.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Remove the hook and end its thread. Throws <see cref="TimeoutException"/> when the thread does not
    /// end; the hook then stays routed to this instance and the call can be repeated.
    /// </summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        Thread? thread = _thread;
        if (thread is null)
        {
            return;
        }

        // A cancelled StartAsync leaves the thread starting: its id has to be known before WM_QUIT can reach it.
        uint threadId = 0;
        try
        {
            threadId = await _ready!.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Win32Exception)
        {
            // The hook was refused, so the thread ends by itself.
        }
        if (threadId != 0 && !NativeMethods.PostThreadMessageW(threadId, NativeMethods.WM_QUIT, 0, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not ask the keyboard hook thread to quit.");
        }
        if (!await Task.Run(() => thread.Join(WindowsConstants.HookStopTimeout), ct).ConfigureAwait(false))
        {
            throw new TimeoutException("The keyboard hook thread did not end.");
        }

        _thread = null;
        Interlocked.CompareExchange(ref _instance, null, this);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void MessageLoop(TaskCompletionSource<uint> ready)
    {
        // A thread has no message queue until it asks for one, and WM_QUIT posted before that is lost.
        NativeMethods.PeekMessageW(out _, 0, 0, 0, NativeMethods.PM_NOREMOVE);
        _hook = Install();
        if (_hook == 0)
        {
            ready.SetException(new Win32Exception(Marshal.GetLastPInvokeError()));
            return;
        }
        Volatile.Write(ref _lastCallback, Environment.TickCount64);
        NativeMethods.SetTimer(0, 0, WindowsConstants.HookCheckMs, 0);
        ready.SetResult(NativeMethods.GetCurrentThreadId());

        // Pump messages so the hook stays alive; WM_QUIT (from StopAsync) ends it.
        while (NativeMethods.GetMessageW(out NativeMethods.MSG message, 0, 0, 0) > 0)
        {
            if (message.message == NativeMethods.WM_TIMER)
            {
                RenewIfInDoubt();
            }
        }

        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private static unsafe nint Install() => NativeMethods.SetWindowsHookExW(
        NativeMethods.WH_KEYBOARD_LL,
        (nint)(delegate* unmanaged<int, nint, nint, nint>)&HookProc,
        NativeMethods.GetModuleHandleW(null), 0);

    // Windows removes a hook that answered too slowly and tells nobody. There was input and the hook saw none: it may
    // have been the mouse, but a new hook costs nothing. The new one goes in first and no message is taken in between,
    // so no key is lost or seen twice.
    private void RenewIfInDoubt()
    {
        var info = new NativeMethods.LASTINPUTINFO { cbSize = (uint)Unsafe.SizeOf<NativeMethods.LASTINPUTINFO>() };
        if (!NativeMethods.GetLastInputInfo(ref info))
        {
            return;
        }
        int newer = unchecked((int)(info.dwTime - (uint)Volatile.Read(ref _lastCallback)));
        if (newer <= WindowsConstants.HookDoubtMs)
        {
            return;
        }

        nint renewed = Install();
        if (renewed == 0)
        {
            Report("The keyboard hook could not be renewed.", new Win32Exception(Marshal.GetLastPInvokeError()));
            return;
        }
        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = renewed;
    }

    // Not on the hook thread: what it does slowly delays every key press of the system.
    private void Report(string message, Exception ex)
        => ThreadPool.UnsafeQueueUserWorkItem(_ => _failures.Report(LogLevel.Warning, message, ex), null);

    [UnmanagedCallersOnly]
    private static nint HookProc(int nCode, nint wParam, nint lParam)
    {
        Win32KeyboardHook? instance = Volatile.Read(ref _instance);
        if (nCode >= 0 && instance is not null)
        {
            try
            {
                instance.Dispatch((int)wParam, lParam);
            }
            catch (Exception ex)
            {
                // An exception that leaves an unmanaged callback ends the process.
                instance.Report("Handling a key event failed.", ex);
            }
        }
        return NativeMethods.CallNextHookEx(0, nCode, wParam, lParam);
    }

    private void Dispatch(int message, nint lParam)
    {
        long now = Environment.TickCount64;
        Volatile.Write(ref _lastCallback, now);
        bool down = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
        bool up = message is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;
        if (!down && !up)
        {
            return;
        }

        uint scanCode = (uint)Marshal.ReadInt32(lParam, 4);
        uint flags = (uint)Marshal.ReadInt32(lParam, 8);
        if ((flags & NativeMethods.LLKHF_INJECTED) != 0)
        {
            return;
        }
        bool extended = (flags & NativeMethods.LLKHF_EXTENDED) != 0;
        KeyChanged?.Invoke(new KeyEvent(_resolver.ToKeyIndex(scanCode, extended), down, now));
    }
}
