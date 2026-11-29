using System.Collections.Concurrent;
using System.Diagnostics;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Input;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Core.Sensors;

namespace RSS_II_RGB.App.Tests;

/// <summary>The connection lifecycle, with a keyboard, a hook and a session that the test controls.</summary>
public sealed class KeyboardControllerTests : IAsyncDisposable
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

    private readonly ListLog _log = new();
    private readonly FakeFactory _factory = new();
    private readonly FakeSession _session = new();
    private readonly ConcurrentQueue<FakeHook> _hooks = new();
    private readonly KeyboardController _controller;
    private bool _refuseHook;

    public KeyboardControllerTests()
        => _controller = new KeyboardController(_log, new SensorState(), _factory, NewHook, _session, Poll);

    public ValueTask DisposeAsync() => _controller.DisposeAsync();

    private FakeHook NewHook(KeyboardProfile profile)
    {
        var hook = new FakeHook { Refuses = _refuseHook };
        _hooks.Enqueue(hook);
        return hook;
    }

    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The state did not come.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private async Task<FakeKeyboard> ConnectAsync()
    {
        var keyboard = new FakeKeyboard();
        _factory.Keyboard = keyboard;
        _controller.Start();
        await Until(() => _controller.IsConnected && keyboard.Frames > 0);
        return keyboard;
    }

    [Fact]
    public async Task AKeyboardThatAppears_IsDriven_AndLeftWithAFirmwareEffect()
    {
        _controller.Start();
        await Until(() => _factory.Searches > 1);
        Assert.False(_controller.IsConnected);

        FakeKeyboard keyboard = await ConnectAsync();
        Assert.Equal(("Scope II Test", "1.2", 116), (_controller.Model, _controller.Firmware, _controller.LayoutId));

        await _controller.DisposeAsync();
        Assert.Equal(HardwareEffectKind.ColorCycle, Assert.Single(keyboard.Effects).Kind);
        Assert.True(keyboard.Disposed);
        int frames = keyboard.Frames;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(frames, keyboard.Frames);
    }

    [Fact]
    public async Task ALostKeyboard_IsReleased_AndTheNextOneDriven()
    {
        FakeKeyboard lost = await ConnectAsync();
        var next = new FakeKeyboard();
        _factory.Keyboard = next;
        lost.Gone = true;

        await Until(() => next.Frames > 0);
        Assert.True(lost.Disposed);
        Assert.Empty(lost.Effects);
        Assert.Contains(_log.Lines, l => l.Contains("disconnected"));
    }

    [Fact]
    public async Task AKeyboardThatAlwaysFails_IsTriedLessAndLessOften()
    {
        _factory.Create = () => new FakeKeyboard { Gone = true };
        _controller.Start();
        await Task.Delay(1000, TestContext.Current.CancellationToken);

        // 20, 40, 80, 160, 320, 640 ms: at most seven tries in the first second, against fifty without a back-off.
        Assert.InRange(_factory.Searches, 2, 8);
    }

    [Fact]
    public async Task AKeyboardThatIsTaken_IsReported_UntilItIsFree()
    {
        _factory.Create = () => throw new KeyboardInUseException(32);
        _controller.Start();
        await Until(() => _controller.IsInUse);

        var keyboard = new FakeKeyboard();
        _factory.Create = null;
        _factory.Keyboard = keyboard;
        await Until(() => _controller.IsConnected && !_controller.IsInUse);
        Assert.Single(_log.Lines, l => l.Contains("Another program holds") && !l.Contains("(x"));
    }

    [Fact]
    public async Task ASearchThatFails_DoesNotEndTheLifecycle()
    {
        _factory.Create = () => throw new InvalidOperationException("broken");
        _controller.Start();
        await Until(() => _factory.Searches > 2);

        _factory.Create = null;
        _factory.Keyboard = new FakeKeyboard();
        await Until(() => _controller.IsConnected);
    }

    [Fact]
    public async Task TheHook_ListensWhileSomethingReacts_AndAKeyboardIsThere()
    {
        _controller.Apply(new ControllerConfig { EnableReactive = true });
        _controller.Start();
        await Until(() => _factory.Searches > 1);
        Assert.Empty(_hooks);

        FakeKeyboard keyboard = await ConnectAsync();
        await Until(() => _hooks.Count == 1 && _hooks.First().Listening);

        _controller.Apply(new ControllerConfig { EnableReactive = false });
        await Until(() => !_hooks.First().Listening);

        _controller.Apply(new ControllerConfig { EnableReactive = true });
        await Until(() => _hooks.Count == 2 && _hooks.Last().Listening);

        _factory.Keyboard = null;
        keyboard.Gone = true;
        await Until(() => !_hooks.Last().Listening);
    }

    [Fact]
    public async Task ManyToggles_LeaveOneHookAtMost_AndTheLastChoice()
    {
        await ConnectAsync();
        for (int i = 0; i <= 50; i++)
        {
            _controller.Apply(new ControllerConfig { EnableReactive = i % 2 == 0 });
        }
        await Until(() => _hooks.Any(h => h.Listening));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Single(_hooks, h => h.Listening);
    }

    [Fact]
    public async Task AHookThatWindowsRefuses_LeavesTheKeyboardLit()
    {
        _refuseHook = true;
        _controller.Apply(new ControllerConfig { EnableReactive = true });
        FakeKeyboard keyboard = await ConnectAsync();
        int frames = keyboard.Frames;

        await Until(() => keyboard.Frames > frames + 3);
        Assert.True(_controller.IsConnected);
        Assert.All(_hooks, h => Assert.False(h.Listening));
    }

    [Fact]
    public async Task AnotherSessionAtTheComputer_GetsTheKeyboard_AndThisOneTakesItBack()
    {
        FakeKeyboard first = await ConnectAsync();
        _session.IsActive = false;
        await Until(() => first.Disposed && _controller.IsOtherSession && !_controller.IsConnected);
        Assert.Single(first.Effects);
        int searches = _factory.Searches;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(searches, _factory.Searches);

        var second = new FakeKeyboard();
        _factory.Keyboard = second;
        _session.IsActive = true;
        await Until(() => _controller.IsConnected && second.Frames > 0 && !_controller.IsOtherSession);
    }

    [Fact]
    public async Task StartedInAnotherSession_ItDoesNotTouchTheKeyboard()
    {
        _session.IsActive = false;
        _factory.Keyboard = new FakeKeyboard();
        _controller.Start();
        await Until(() => _controller.IsOtherSession);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(0, _factory.Searches);
    }

    // At any point of a connect: the keyboard is always given back, once.
    [Fact]
    public async Task Disposing_WhileItConnects_ReleasesTheKeyboard()
    {
        for (int delay = 0; delay < 40; delay++)
        {
            var keyboard = new FakeKeyboard();
            var factory = new FakeFactory { Keyboard = keyboard };
            var controller = new KeyboardController(_log, new SensorState(), factory, NewHook, _session, Poll);
            controller.Apply(new ControllerConfig { EnableReactive = true });
            controller.Start();
            await Task.Delay(TimeSpan.FromMilliseconds(delay / 4.0), TestContext.Current.CancellationToken);
            await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(factory.Searches > 0, keyboard.Disposed);
        }
        Assert.All(_hooks, h => Assert.False(h.Listening));
    }

    [Fact]
    public void Cleanup_WaitsForAllParts_AndForNoneTooLong()
    {
        var good = new Part(() => Task.Delay(50));
        var failing = new Part(() => throw new InvalidOperationException("part"));
        App.Cleanup(_log, TimeSpan.FromSeconds(5), failing, null, good);
        Assert.True(good.Done);
        Assert.Contains(_log.Lines, l => l.Contains("cleanup failed"));

        var watch = Stopwatch.StartNew();
        App.Cleanup(_log, TimeSpan.FromMilliseconds(200), new Part(() => Task.Delay(Timeout.Infinite)), good);
        Assert.InRange(watch.ElapsedMilliseconds, 150, 3000);
        Assert.Contains(_log.Lines, l => l.Contains("timed out"));
    }

    private sealed class Part(Func<Task> dispose) : IAsyncDisposable
    {
        public bool Done { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await dispose();
            Done = true;
        }
    }

    private sealed class FakeSession : IConsoleSession
    {
        private volatile bool _active = true;

        public bool IsActive { get => _active; set => _active = value; }
    }

    private sealed class FakeFactory : IKeyboardDeviceFactory
    {
        private int _searches;

        public volatile FakeKeyboard? Keyboard;
        public volatile Func<FakeKeyboard>? Create;

        public int Searches => Volatile.Read(ref _searches);

        public async Task<IKeyboardDevice?> FindAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _searches);
            await Task.Yield();
            return Create is { } create ? create() : Keyboard is { Disposed: false } k ? k : null;
        }
    }

    private sealed class FakeKeyboard : IKeyboardDevice
    {
        private int _frames;

        public volatile bool Gone;
        public volatile bool Disposed;

        public int Frames => Volatile.Read(ref _frames);

        public ConcurrentQueue<HardwareEffect> Effects { get; } = new();

        public KeyboardProfile Profile => ScopeIILayout.Profile;

        public DeviceInfo Info => new("Scope II Test", "1.2", 116);

        public Task WriteFrameAsync(LedFrame frame, CancellationToken ct = default)
        {
            Assert.False(Disposed);
            if (Gone)
            {
                throw new IOException("gone");
            }
            Interlocked.Increment(ref _frames);
            return Task.CompletedTask;
        }

        public Task ApplyHardwareEffectAsync(HardwareEffect effect, CancellationToken ct = default)
        {
            Assert.False(Disposed);
            Effects.Enqueue(effect);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Assert.False(Disposed);
            Disposed = true;
            return default;
        }
    }

    private sealed class FakeHook : IKeyboardHook
    {
        private volatile bool _listening;

        public bool Refuses { get; init; }

        public bool Listening => _listening;

        public event Action<KeyEvent>? KeyChanged
        {
            add { }
            remove { }
        }

        public async Task StartAsync(CancellationToken ct = default)
        {
            await Task.Yield();
            if (Refuses)
            {
                throw new System.ComponentModel.Win32Exception(5);
            }
            _listening = true;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            _listening = false;
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync() => await StopAsync();
    }

    private sealed class ListLog : ILogSink
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null) => Lines.Enqueue(message);
    }
}
