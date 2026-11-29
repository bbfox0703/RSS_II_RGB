using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Effects.Layers;
using RSS_II_RGB.Core.Engine;
using RSS_II_RGB.Core.Input;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Core.Sensors;

namespace RSS_II_RGB.Core.Tests;

public class RenderRobustnessTests
{
    private static readonly Rgb Red = new(255, 0, 0);
    private static readonly Rgb Blue = new(0, 0, 255);

    private static EffectContext Context(double seconds = 0)
        => new(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(0.03), default);

    // Runs an engine; the callback sees each frame on the engine thread and returns false to stop.
    private static async Task RunAsync(Func<RenderEngine, int, LedFrame, bool> onFrame, ILogSink? log = null)
    {
        var device = new CallbackDevice();
        var engine = new RenderEngine(device, new Compositor(), log ?? new ListLog(), ScopeIILayout.Profile);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int n = 0;
        device.OnFrame = frame =>
        {
            if (!onFrame(engine, n++, frame))
            {
                cts.Cancel();
            }
        };
        await engine.RunAsync(cts.Token);
    }

    private static int LitCount(LedFrame frame)
    {
        int count = 0;
        foreach (Rgb px in frame.Pixels)
        {
            count += px == Rgb.Black ? 0 : 1;
        }
        return count;
    }

    [Fact]
    public void AFaultyLayer_IsSkipped_AndTheOthersAreDrawn()
    {
        var comp = new Compositor();
        comp.Add(new SolidLayer("base", Blue, KeyMask.All));
        comp.Add(new ThrowingLayer());
        var frame = new LedFrame();

        comp.Compose(frame, Context());

        Assert.Equal(Blue, frame[0]);
    }

    [Fact]
    public async Task AFaultyLayer_DoesNotEndTheEngine_NorFloodTheLog()
    {
        var log = new ListLog();
        Rgb last = default;
        await RunAsync((engine, n, frame) =>
        {
            if (n == 0)
            {
                engine.SetEffectLayers(new IEffectLayer[] { new SolidLayer("base", Blue, KeyMask.All), new ThrowingLayer() });
            }
            last = frame[0];
            return n < 20;
        }, log);

        Assert.Equal(Blue, last);
        Assert.InRange(log.Lines.Count(l => l.Contains("bad")), 1, 6);
    }

    [Fact]
    public async Task Stars_SurviveARebuildOfTheStack()
    {
        int before = 0, after = -1, swappedAt = -1;
        await RunAsync((engine, n, frame) =>
        {
            if (n == 0)
            {
                engine.SetEffectLayers(new[] { new StarlightLayer("s", KeyMask.All, rng: new Random(3)) });
            }
            else if (swappedAt < 0 && LitCount(frame) >= 5)
            {
                before = LitCount(frame);
                swappedAt = n;
                engine.SetEffectLayers(new[] { new StarlightLayer("s", KeyMask.All, rng: new Random(4)) });
            }
            else if (n == swappedAt + 1)
            {
                after = LitCount(frame);
                return false;
            }
            return true;
        });

        Assert.True(after >= before - 1, $"{before} stars before, {after} after");
    }

    [Fact]
    public async Task AKeypressFade_SurvivesARebuildOfTheStack()
    {
        Rgb after = default;
        await RunAsync((engine, n, frame) =>
        {
            switch (n)
            {
                case 0:
                    engine.SetEffectLayers(new[] { new KeypressFadeLayer("f", Rgb.White) });
                    engine.EnqueueKeyEvent(new KeyEvent(5, 0, true, 0));
                    break;
                case 1:
                    Assert.NotEqual(Rgb.Black, frame[5]);
                    engine.SetEffectLayers(new[] { new KeypressFadeLayer("f", Rgb.White) });
                    break;
                case 2:
                    after = frame[5];
                    return false;
            }
            return true;
        });

        Assert.NotEqual(Rgb.Black, after);
    }

    [Theory]
    [InlineData(30, 1)]     // auto-repeat
    [InlineData(1000, 1)]   // the longest initial repeat delay
    [InlineData(5000, 2)]   // the key-up was lost
    public async Task ASecondKeyDown_IsANewPress_OnlyAfterALongGap(long gapMs, int hits)
    {
        var probe = new HitProbe();
        await RunAsync((engine, n, _) =>
        {
            if (n == 0)
            {
                engine.SetEffectLayers(new[] { probe });
                engine.EnqueueKeyEvent(new KeyEvent(5, 0, true, 100_000));
                engine.EnqueueKeyEvent(new KeyEvent(5, 0, true, 100_000 + gapMs));
            }
            return n < 3;
        });

        Assert.Equal(hits, probe.Hits);
    }

    [Fact]
    public async Task AKeyHeldForLong_IsOnePress()
    {
        var probe = new HitProbe();
        await RunAsync((engine, n, _) =>
        {
            if (n == 0)
            {
                engine.SetEffectLayers(new[] { probe });
                for (int i = 0; i < 300; i++)
                {
                    engine.EnqueueKeyEvent(new KeyEvent(5, 0, true, 100_000 + i * 30));
                }
            }
            return n < 3;
        });

        Assert.Equal(1, probe.Hits);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(24)]
    [InlineData(48)]
    [InlineData(100)]
    public void TheHighestBand_LightsTheRightEdge_WhateverTheBandCount(int count)
    {
        var state = new SensorState();
        var bands = new double[count];
        bands[^1] = 1;
        state.Apply(new SensorSample(SensorKind.AudioBands, bands, 0));
        var layer = new AudioReactiveLayer("a", state, KeyMask.All);
        var pixels = new Rgb[ScopeIILayout.Profile.LedCount];

        layer.Render(pixels, Context());

        int rightmost = Enumerable.Range(0, pixels.Length).MaxBy(i => ScopeIILayout.Profile.ByIndex(i).Col);
        Assert.NotEqual(Rgb.Black, pixels[rightmost]);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(48)]
    [InlineData(100)]
    public void AudioBars_PutTheHighBandsInTheTrebleRow_WhateverTheBandCount(int count)
    {
        var state = new SensorState();
        state.Apply(new SensorSample(SensorKind.AudioBands,
            Enumerable.Range(0, count).Select(b => b >= count * 3 / 4 ? 1.0 : 0.0).ToArray(), 0));
        var layer = new AudioBarsLayer("b", state, new[] { 0 }, new[] { 1 }, new[] { 2 });
        var pixels = new Rgb[ScopeIILayout.Profile.LedCount];

        layer.Render(pixels, Context());

        Assert.Equal((Rgb.Black, Rgb.Black), (pixels[0], pixels[1]));
        Assert.NotEqual(Rgb.Black, pixels[2]);
    }

    [Fact]
    public void LayersOfOneZOrder_AreDrawnInTheOrderTheyWereAdded()
    {
        var comp = new Compositor();
        for (int i = 0; i < 60; i++)
        {
            comp.Add(new SolidLayer("l" + i, new Rgb((byte)i, 0, 0), KeyMask.All, zOrder: i % 2 == 0 ? 7 : 3));
        }
        var frame = new LedFrame();

        comp.Compose(frame, Context());

        Assert.Equal(new Rgb(58, 0, 0), frame[0]);
    }

    [Fact]
    public void AnAnimationLongerThanAnInt_StillPlays()
    {
        var first = new[] { Red };
        var rest = new[] { Blue };
        var frames = Enumerable.Range(0, 40_000).Select(i => new KbAnim.Frame(ushort.MaxValue, i == 0 ? first : rest)).ToArray();
        var anim = new KbAnim(1, 1, frames);

        Assert.Equal(40_000L * ushort.MaxValue, anim.TotalDurationMs);
        Assert.Equal(Blue, anim.FrameAt(TimeSpan.FromSeconds(70)).Pixels[0]);
    }

    [Fact]
    public void FrameAt_PicksTheFrameAtEveryBoundary()
    {
        var anim = new KbAnim(1, 1, new[] { new KbAnim.Frame(10, new[] { Red }), new KbAnim.Frame(1, new[] { Blue }), new KbAnim.Frame(20, new[] { Rgb.White }) });

        Assert.Equal(new[] { Red, Red, Blue, Rgb.White, Rgb.White, Red },
                     new[] { 0, 9, 10, 11, 30, 31 }.Select(ms => anim.FrameAt(TimeSpan.FromMilliseconds(ms)).Pixels[0]));
    }

    [Fact]
    public void Rgb_HasDefinedResults_OutsideItsRanges()
    {
        Assert.Equal(Rgb.FromHsv(0, 1, 1), Rgb.FromHsv(0, 5, 5));
        Assert.Equal(Rgb.White, Rgb.FromHsv(0.3, -1, 2));
        Assert.Equal(Rgb.Black, Rgb.FromHsv(0.3, 1, double.NaN));
        Assert.Equal(Rgb.FromHsv(0, 1, 1), Rgb.FromHsv(double.NaN, 1, 1));
        Assert.Equal(Red, Rgb.Lerp(Red, Blue, float.NaN));
        Assert.Equal(new Rgb(128, 128, 128), Rgb.Lerp(Rgb.Black, Rgb.White, 0.5f));
    }

    private sealed class ThrowingLayer : IEffectLayer
    {
        public string Id => "bad";
        public int ZOrder => 10;
        public BlendMode Blend => BlendMode.Normal;
        public KeyMask Mask => KeyMask.All;
        public bool IsComplete => false;

        public void Render(Span<Rgb> target, in EffectContext ctx)
        {
            target.Fill(Red);
            throw new InvalidOperationException("bad layer");
        }
    }

    private sealed class HitProbe : IEffectLayer
    {
        public int Hits { get; private set; }
        public string Id => "probe";
        public int ZOrder => 0;
        public BlendMode Blend => BlendMode.Additive;
        public KeyMask Mask => KeyMask.All;
        public bool IsComplete => false;

        public void Render(Span<Rgb> target, in EffectContext ctx) => Hits += ctx.NewHits.Length;
    }

    private sealed class ListLog : ILogSink
    {
        public List<string> Lines { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null) => Lines.Add($"{message} {exception?.Message}");
    }

    private sealed class CallbackDevice : IKeyboardDevice
    {
        public Action<LedFrame>? OnFrame { get; set; }
        public bool IsOpen => true;
        public KeyboardProfile Profile => ScopeIILayout.Profile;

        public Task WriteFrameAsync(LedFrame frame, CancellationToken ct = default)
        {
            OnFrame?.Invoke(frame);
            return Task.CompletedTask;
        }

        public Task ApplyHardwareEffectAsync(HardwareEffect effect, CancellationToken ct = default) => Task.CompletedTask;

        public Task SaveToFlashAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<DeviceInfo> ReadInfoAsync(CancellationToken ct = default) => Task.FromResult(new DeviceInfo("", -1));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
