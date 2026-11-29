using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Effects.Layers;
using RSS_II_RGB.Core.Engine;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Core.Sensors;

namespace RSS_II_RGB.Core.Tests;

public class BoundsTests
{
    [Fact]
    public void KeyMask_IgnoresImpossibleIndices()
    {
        KeyMask mask = KeyMask.FromIndices(new[] { -1, 5, 500_000_000, int.MaxValue, int.MinValue });

        Assert.Equal(new[] { 5 }, Enumerable.Range(-2, 1000).Where(i => mask.Contains(i)));
    }

    [Fact]
    public void KeyMask_OfNothingUsable_IsEmptyAndSmall()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        KeyMask mask = KeyMask.FromIndices(new[] { 500_000_000 });

        Assert.False(mask.Contains(0));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 100_000);
    }

    [Fact]
    public void Compose_RefusesAFrameOfAnotherSize()
    {
        var compositor = new Compositor(10);

        Assert.Throws<ArgumentException>(() => compositor.Compose(new LedFrame(11), new EffectContext(default, default, default)));
        Assert.Throws<ArgumentException>(() => compositor.Compose(new LedFrame(10), new EffectContext(default, default, default)));
    }

    [Fact]
    public void RenderEngine_RefusesACompositorOfAnotherSize()
        => Assert.Throws<ArgumentException>(() => new RenderEngine(null!, new Compositor(1), null!, ScopeIILayout.Profile));

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 0)]
    public void MetricOverlay_NeedsThreeThresholds(int percent, int temp)
        => Assert.Throws<ArgumentException>(() => new MetricOverlayLayer(
            "m", new SensorState(), Array.Empty<MetricBar>(), new double[percent], new double[temp]));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetricOverlay_IgnoresCellsOutsideTheKeyboard(bool hasValue)
    {
        var state = new SensorState();
        if (hasValue)
        {
            state.Apply(new SensorSample(SensorKind.CpuUtil, new[] { 50.0 }, 0));
        }
        var layer = new MetricOverlayLayer("m", state, new[] { new MetricBar(MetricSource.CpuUtil, new[] { -1, 2, 9999 }) },
                                           new double[] { 30, 60, 90 }, new double[] { 55, 65, 75 });
        var pixels = new Rgb[ScopeIILayout.Profile.LedCount];

        layer.Render(pixels, new EffectContext(default, default, default));

        Assert.Equal(new[] { 2 }, Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != Rgb.Black));
    }
}
