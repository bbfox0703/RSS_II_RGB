using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Effects.Layers;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Tests;

public class GifGeometryTests
{
    [Fact]
    public void ACrop_LiesInside_AndHasTheGridsAspect()
    {
        var random = new Random(1);
        for (int n = 0; n < 5000; n++)
        {
            int sw = random.Next(1, 2000), sh = random.Next(1, 2000);
            double x = random.NextDouble() * sw * 1.5 - 10, y = random.NextDouble() * sh * 1.5 - 10, w = random.NextDouble() * sw * 2;
            (int cx, int cy, int cw, int ch) = GifGeometry.FitCrop(x, y, w, sw, sh, 24, 6);

            Assert.True(cx >= 0 && cy >= 0 && cw >= 1 && ch >= 1 && cx + cw <= sw && cy + ch <= sh, $"{sw}x{sh}: {cx},{cy} {cw}x{ch}");
            bool bounded = sw < 4; // too narrow for the aspect
            Assert.True(bounded || Math.Abs(cw - ch * 4) <= 3, $"{sw}x{sh}: {cw}x{ch}");
        }
    }

    [Theory]
    [InlineData(480, 120, 0, 0, 480, 120)]
    [InlineData(480, 300, 0, 90, 480, 120)]
    [InlineData(1000, 100, 300, 0, 400, 100)]
    [InlineData(1, 1, 0, 0, 1, 1)]
    [InlineData(3, 2, 0, 0, 3, 1)]
    public void TheDefaultCrop_IsTheLargest_Centred(int sw, int sh, int x, int y, int w, int h)
        => Assert.Equal((x, y, w, h), GifGeometry.DefaultCrop(sw, sh, 24, 6));

    [Fact]
    public void ACropAgain_StaysWhereItWas()
    {
        (int X, int Y, int Width, int Height) first = GifGeometry.FitCrop(33.4, 12.6, 201.5, 640, 480, 24, 6);

        Assert.Equal(first, GifGeometry.FitCrop(first.X, first.Y, first.Width, 640, 480, 24, 6));
    }

    [Theory]
    [InlineData("GIF87a", true)]
    [InlineData("GIF89a", true)]
    [InlineData("GIF90a", false)]
    [InlineData("<svg x", false)]
    public void TheHeader_IsChecked(string signature, bool ok)
    {
        byte[] bytes = System.Text.Encoding.ASCII.GetBytes(signature).Concat(new byte[] { 0x34, 0x12, 0x78, 0x56 }).ToArray();

        Assert.Equal(ok, GifGeometry.TryReadHeader(bytes, out int w, out int h));
        Assert.Equal(ok ? (0x1234, 0x5678) : (0, 0), (w, h));
        Assert.False(GifGeometry.TryReadHeader(bytes.AsSpan(0, 9), out _, out _));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10, 100)]
    [InlineData(20, 20)]
    [InlineData(1_000_000, 65535)]
    public void ADelay_IsBounded(long ms, int expected) => Assert.Equal(expected, GifGeometry.FrameDelayMs(ms));

    private static readonly Rgb Red = new(255, 0, 0);
    private static readonly Rgb Blue = new(0, 0, 255);

    private static KbAnim TwoFrames() => new(1, 1, new[] { new KbAnim.Frame(100, new[] { Red }), new KbAnim.Frame(100, new[] { Blue }) });

    private static Rgb At(GifLayer layer, double ms)
    {
        var pixels = new Rgb[107];
        layer.Render(pixels, new EffectContext(TimeSpan.FromMilliseconds(ms), TimeSpan.Zero, default));
        return pixels[0];
    }

    [Fact]
    public void AnAnimation_StartsAtItsFirstFrame_AndGoesOnAcrossARebuild()
    {
        KbAnim anim = TwoFrames();
        var first = new GifLayer("g", anim, KeyMask.All);
        Assert.Equal(Red, At(first, 12_345_150));
        Assert.Equal(Blue, At(first, 12_345_260));

        var rebuilt = new GifLayer("g", anim, KeyMask.All);
        rebuilt.AdoptState(first);
        Assert.Equal(Blue, At(rebuilt, 12_345_270));

        var other = new GifLayer("g", TwoFrames(), KeyMask.All);
        other.AdoptState(first);
        Assert.Equal(Red, At(other, 12_345_270));
    }

    [Fact]
    public void Parse_RefusesEverythingButAnExactFile()
    {
        byte[] good = TwoFrames().ToBytes();
        Assert.Equal(2, KbAnim.Parse(good).Frames.Count);

        for (int n = 0; n < good.Length; n++)
        {
            int length = n;
            Assert.Throws<InvalidDataException>(() => KbAnim.Parse(good.AsSpan(0, length)));
        }
        Assert.Throws<InvalidDataException>(() => KbAnim.Parse(good.Append((byte)0).ToArray()));
        foreach (int at in new[] { 0, 4, 5, 6, 7 })
        {
            byte[] bad = (byte[])good.Clone();
            bad[at] = at is 5 or 6 or 7 ? (byte)0 : (byte)99;
            Assert.Throws<InvalidDataException>(() => KbAnim.Parse(bad));
        }
    }

    [Fact]
    public void AnAnimationBeyondTheFormat_IsRefused()
    {
        var frame = new KbAnim.Frame(1, new Rgb[256]);
        Assert.Throws<ArgumentOutOfRangeException>(() => new KbAnim(256, 1, new[] { frame }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KbAnim(1, 256, new[] { frame }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KbAnim(0, 1, new[] { frame }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KbAnim(1, 1, Array.Empty<KbAnim.Frame>()));
        var one = new KbAnim.Frame(1, new Rgb[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => new KbAnim(1, 1, Enumerable.Repeat(one, 65536).ToArray()));
        Assert.Equal(65535, KbAnim.Parse(new KbAnim(1, 1, Enumerable.Repeat(one, 65535).ToArray()).ToBytes()).Frames.Count);
    }

    [Fact]
    public async Task Load_ThrowsForABadFile_AndAMissingOne()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => KbAnim.LoadAsync(path, TestContext.Current.CancellationToken));
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        await Assert.ThrowsAsync<InvalidDataException>(() => KbAnim.LoadAsync(path, TestContext.Current.CancellationToken));
        File.Delete(path);
    }
}
