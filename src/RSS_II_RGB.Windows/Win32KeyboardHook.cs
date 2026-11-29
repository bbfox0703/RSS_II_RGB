using System.ComponentModel;
using System.Runtime.InteropServices;
using RSS_II_RGB.Core.Input;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Windows.Interop;

namespace RSS_II_RGB.Windows;

/// <summary>
/// Global key listener via a WH_KEYBOARD_LL hook. The hook lives on its own
/// thread with a message pump (LL hooks require one), so the UI/engine threads
/// stay free. Only key identity + timing leave this class — never key content.
/// </summary>
public sealed class Win32KeyboardHook : IKeyboardHook
{
    // The unmanaged hook proc must be static; route to the single live instance.
    private static Win32KeyboardHook? _instance;

    private readonly KeyboardProfile _profile;
    private readonly ScancodeResolver _resolver;
    private volatile nint _hook;
    private Thread? _thread;
    private Task<uint>? _ready; // the hook thread's id once it can take WM_QUIT; 0 when it has no hook

    public Win32KeyboardHook(KeyboardProfile profile)
    {
        _profile = profile;
        _resolver = new ScancodeResolver(profile);
    }

    public event Action<KeyEvent>? KeyChanged;

    /// <summary>True once the low-level hook is installed.</summary>
    public bool IsInstalled => _hook != 0;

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
        uint threadId = await _ready!.WaitAsync(ct).ConfigureAwait(false);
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

    private unsafe void MessageLoop(TaskCompletionSource<uint> ready)
    {
        // A thread has no message queue until it asks for one, and WM_QUIT posted before that is lost.
        NativeMethods.PeekMessageW(out _, 0, 0, 0, NativeMethods.PM_NOREMOVE);
        nint hmod = NativeMethods.GetModuleHandleW(null);
        _hook = NativeMethods.SetWindowsHookExW(
            NativeMethods.WH_KEYBOARD_LL,
            (nint)(delegate* unmanaged<int, nint, nint, nint>)&HookProc,
            hmod, 0);
        ready.SetResult(_hook == 0 ? 0 : NativeMethods.GetCurrentThreadId());

        if (_hook == 0)
        {
            return;
        }

        // Pump messages so the hook stays alive; WM_QUIT (from StopAsync) ends it.
        while (NativeMethods.GetMessageW(out NativeMethods.MSG _, 0, 0, 0) > 0)
        {
        }

        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    [UnmanagedCallersOnly]
    private static nint HookProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            Volatile.Read(ref _instance)?.Dispatch((int)wParam, lParam);
        }
        return NativeMethods.CallNextHookEx(0, nCode, wParam, lParam);
    }

    private void Dispatch(int message, nint lParam)
    {
        bool down = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
        bool up = message is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;
        if (!down && !up)
        {
            return;
        }

        uint scanCode = (uint)Marshal.ReadInt32(lParam, 4);
        uint flags = (uint)Marshal.ReadInt32(lParam, 8);
        bool extended = (flags & NativeMethods.LLKHF_EXTENDED) != 0;

        int index = _resolver.ToKeyIndex(scanCode, extended);
        byte keyId = index >= 0 ? _profile.ByIndex(index).KeyId : (byte)0;

        KeyChanged?.Invoke(new KeyEvent(index, keyId, down, Environment.TickCount64));
    }
}
