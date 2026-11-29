using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Engine;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Tests;

public class RenderEngineTests
{
    [Fact]
    public async Task Cancel_EndsTheRun_AndLeavesTheDeviceToItsOwner()
    {
        var device = new FakeDevice();
        var engine = new RenderEngine(device, new Compositor(device.Profile.LedCount), new NullLog(), device.Profile);
        using var cts = new CancellationTokenSource();

        Task run = engine.RunAsync(cts.Token);
        await device.FirstFrame.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        cts.Cancel();

        await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(device.Disposed);
        Assert.False(typeof(IAsyncDisposable).IsAssignableFrom(typeof(RenderEngine)));
    }

    [Fact]
    public async Task Cancelled_BeforeTheRun_WritesNoFrame()
    {
        var device = new FakeDevice();
        var engine = new RenderEngine(device, new Compositor(device.Profile.LedCount), new NullLog(), device.Profile);

        await engine.RunAsync(new CancellationToken(canceled: true));

        Assert.Equal(0, engine.FramesRendered);
    }

    private sealed class NullLog : ILogSink
    {
        public void Log(LogLevel level, string message, Exception? exception = null)
        {
        }
    }

    private sealed class FakeDevice : IKeyboardDevice
    {
        public TaskCompletionSource FirstFrame { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public bool IsOpen => !Disposed;
        public KeyboardProfile Profile => ScopeIILayout.Profile;

        public Task WriteFrameAsync(LedFrame frame, CancellationToken ct = default)
        {
            FirstFrame.TrySetResult();
            return Task.CompletedTask;
        }

        public Task ApplyHardwareEffectAsync(HardwareEffect effect, CancellationToken ct = default) => Task.CompletedTask;

        public Task SaveToFlashAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<DeviceInfo> ReadInfoAsync(CancellationToken ct = default) => Task.FromResult(new DeviceInfo("", -1));

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
