using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Effects.Layers;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Tests;

public class StarlightOverlayTests
{
    private static readonly Rgb Base = new(200, 0, 0);

    private static (int Darkest, int BiggestStep, bool Starred) Play(BlendMode blend)
    {
        var comp = new Compositor();
        comp.Add(new SolidLayer("base", Base, KeyMask.All));
        comp.Add(new StarlightLayer("stars", KeyMask.All, zOrder: 1, rng: new Random(5), blend: blend));
        var frame = new LedFrame();
        Rgb[]? previous = null;
        int darkest = 255, step = 0;
        bool starred = false;
        for (int n = 0; n < 3000; n++)
        {
            comp.Compose(frame, new EffectContext(TimeSpan.FromSeconds(n * 0.01), TimeSpan.FromSeconds(0.01), default));
            Rgb[] now = frame.Pixels.ToArray();
            for (int i = 0; i < now.Length; i++)
            {
                darkest = Math.Min(darkest, Math.Max(now[i].R, Math.Max(now[i].G, now[i].B)));
                starred |= now[i] != Base;
                if (previous is not null)
                {
                    step = Math.Max(step, Math.Abs(now[i].R - previous[i].R));
                }
            }
            previous = now;
        }
        return (darkest, step, starred);
    }

    [Fact]
    public void AStar_FadesInFromTheBase_WithoutADarkFlash()
    {
        (int darkest, int step, bool starred) = Play(BlendMode.Alpha);

        Assert.True(starred);
        Assert.InRange(darkest, 100, 255);
        Assert.InRange(step, 0, 60);
    }

    [Fact]
    public void OverBlend_IsNotFitForIt()
    {
        (int darkest, int step, _) = Play(BlendMode.Over);

        Assert.InRange(darkest, 0, 10);
        Assert.InRange(step, 150, 255);
    }

    [Fact]
    public void AlphaWithoutCoverage_LeavesTheBaseUntouched()
    {
        var comp = new Compositor();
        comp.Add(new SolidLayer("base", Base, KeyMask.All));
        comp.Add(new StarlightLayer("stars", KeyMask.FromIndices(new[] { 5 }), zOrder: 1, blend: BlendMode.Alpha));
        var frame = new LedFrame();

        comp.Compose(frame, new EffectContext(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.03), default));

        Assert.Equal(Base, frame[0]);
    }

    [Fact]
    public void AdoptedStars_StayInsideTheNewMask()
    {
        var old = new StarlightLayer("s", KeyMask.All, rng: new Random(1));
        var pixels = new Rgb[107];
        for (int n = 0; n < 200; n++)
        {
            Array.Clear(pixels);
            old.Render(pixels, new EffectContext(TimeSpan.FromSeconds(n * 0.03), TimeSpan.FromSeconds(0.03), default));
        }
        int lit = Array.FindIndex(pixels, p => p != Rgb.Black);
        KeyMask mask = KeyMask.FromIndices(new[] { lit });
        var layer = new StarlightLayer("s", mask, rng: new Random(2));

        layer.AdoptState(old);
        Array.Clear(pixels);
        layer.Render(pixels, new EffectContext(TimeSpan.FromSeconds(199 * 0.03), TimeSpan.Zero, default));

        Assert.All(Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != Rgb.Black), i => Assert.Equal(lit, i));
    }
}
