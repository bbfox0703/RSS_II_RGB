using System.Text;
using System.Text.Json;
using Avalonia;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App.Tests;

// The real helper, as built beside these tests.
public sealed class GifImportTests : IDisposable
{
    // 48x12: red, green, blue, each with a white 2x2 corner; delays 0, 50 and 300 ms.
    private static readonly byte[] Gif = Convert.FromBase64String(
        "R0lGODlhMAAMAIEAAP////8AAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAsAAAAADAADAAACC0AAQAIQLCgwYMIEypcGEAgw4cQI0qcSLGixYsYM2rc"
        + "yLGjx48gQ4ocSbIkw4AAIfkEAQUAAgAsAAAAADAADACB////AP8AAAAAAAAACC0ABQgIQLCgwYMIEypcGEAgw4cQI0qcSLGixYsYM2rcyLGjx48gQ4ocSbIk"
        + "w4AAIfkEAR4AAgAsAAAAADAADACB////AAD/AAAAAAAACC0ABQgIQLCgwYMIEypcGEAgw4cQI0qcSLGixYsYM2rcyLGjx48gQ4ocSbIkw4AAOw==");
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAACCAIAAADq9gq6AAAAFUlEQVR4nGNkZGJmwAaYsIoyMDAAAAG0AAqLUQZKAAAAAElFTkSuQmCC");
    private static readonly byte[] Svg = Encoding.ASCII.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"2\"/>");

    private static readonly string Helper = Path.Combine(AppContext.BaseDirectory, AppConstants.GifBakeHostPath);
    private static readonly PixelRect Whole = new(0, 0, 48, 12);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rss_gif_" + Guid.NewGuid().ToString("N"));
    private readonly ListLog _log = new();

    private string AnimFolder => Path.Combine(_dir, "anims");

    public GifImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Put(byte[] bytes)
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".gif");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private GifImporter Importer(IHelperRunner? runner = null) => new(runner ?? new RealHelper(_log), _log, AnimFolder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<GifFailure> FailureAsync(byte[] file)
        => (await Assert.ThrowsAsync<GifImportException>(() => Importer().PreviewAsync(Put(file), Ct))).Failure;

    [Fact]
    public async Task APreview_IsAPng_WithTheCanvasSize()
    {
        (byte[] png, PixelSize canvas) = await Importer().PreviewAsync(Put(Gif), Ct);

        Assert.Equal(new PixelSize(48, 12), canvas);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        Assert.Empty(Directory.GetFiles(AnimFolder));
    }

    [Fact]
    public async Task ABake_MakesTheFrames_AndKeepsThemInOneFile()
    {
        GifImporter importer = Importer();
        KbAnim anim = await importer.BakeAsync(Put(Gif), Whole, 24, 6, Ct);

        Assert.Equal((24, 6, 3), (anim.Cols, anim.Rows, anim.Frames.Count));
        Assert.Equal(new ushort[] { 100, 50, 300 }, anim.Frames.Select(f => f.DelayMs));
        Assert.Equal(new[] { new Rgb(255, 0, 0), new Rgb(0, 255, 0), new Rgb(0, 0, 255) }, anim.Frames.Select(f => f.Pixels[^1]));
        Assert.All(anim.Frames, f => Assert.True(Math.Min(f.Pixels[0].R, Math.Min(f.Pixels[0].G, f.Pixels[0].B)) > 150)); // the white corner
        Assert.Equal(new[] { importer.AnimPath }, Directory.GetFiles(AnimFolder));
        Assert.Equal(anim.ToBytes(), File.ReadAllBytes(importer.AnimPath));
    }

    [Fact]
    public async Task ACrop_TakesThatPartAlone()
    {
        KbAnim anim = await Importer().BakeAsync(Put(Gif), new PixelRect(24, 6, 24, 6), 24, 6, Ct);

        Assert.All(anim.Frames[0].Pixels.ToArray(), p => Assert.Equal(new Rgb(255, 0, 0), p));
    }

    [Fact]
    public async Task OtherFormats_AreRefused_WhateverTheirName()
    {
        Assert.Equal(GifFailure.NotAGif, await FailureAsync(Png));
        Assert.Equal(GifFailure.NotAGif, await FailureAsync(Svg));
        Assert.Equal(GifFailure.NotAGif, await FailureAsync(Array.Empty<byte>()));
        Assert.Equal(GifFailure.NotAGif, await FailureAsync(Gif[..8]));
    }

    [Fact]
    public async Task DamagedAndOversizedGifs_AreNamed()
    {
        Assert.Equal(GifFailure.Damaged, await FailureAsync(Gif[..13]));
        byte[] huge = (byte[])Gif.Clone();
        huge[7] = 0x40; // 16 432 pixels wide
        Assert.Equal(GifFailure.TooLarge, await FailureAsync(huge));
        Assert.Equal(GifFailure.Failed, (await Assert.ThrowsAsync<GifImportException>(
            () => Importer().PreviewAsync(Path.Combine(_dir, "none.gif"), Ct))).Failure);
        Assert.All(_log.Lines, l => Assert.StartsWith("Warning", l));
    }

    [Fact]
    public async Task AFrameLargerThanTheLimit_IsRefused_ThoughTheCanvasIsSmall()
    {
        byte[] gif = (byte[])Gif.Clone();
        int descriptor = Array.IndexOf(gif, (byte)0x2C, 13); // image descriptor: left, top, width, height
        gif[descriptor + 6] = 0x40;

        Assert.Contains(await FailureAsync(gif), new[] { GifFailure.TooLarge, GifFailure.Damaged });
    }

    [Fact]
    public async Task AFailedBake_LeavesTheLastAnimation()
    {
        GifImporter importer = Importer();
        await importer.BakeAsync(Put(Gif), Whole, 24, 6, Ct);
        byte[] before = File.ReadAllBytes(importer.AnimPath);

        await Assert.ThrowsAsync<GifImportException>(() => importer.BakeAsync(Put(Gif[..13]), Whole, 24, 6, Ct));

        Assert.Equal(before, File.ReadAllBytes(importer.AnimPath));
        Assert.Single(Directory.GetFiles(AnimFolder));
    }

    [Theory]
    [InlineData("missing", "HelperMissing")]
    [InlineData("runtime", "RuntimeMissing")]
    [InlineData("time", "TimedOut")]
    [InlineData("noise", "Failed")]
    public async Task HelperTrouble_IsNamed(string kind, string failure)
    {
        var runner = new FakeRunner(kind switch
        {
            "missing" => new HelperOutcome { Missing = true },
            "runtime" => new HelperOutcome { RuntimeMissing = true, ExitCode = unchecked((int)0x80008096) },
            "time" => new HelperOutcome { TimedOut = true },
            _ => new HelperOutcome { ExitCode = 3, Output = "not json", Errors = "boom" },
        });

        GifImportException ex = await Assert.ThrowsAsync<GifImportException>(() => Importer(runner).PreviewAsync("x.gif", Ct));
        Assert.Equal(failure, ex.Failure.ToString());
        Assert.Single(_log.Lines);
    }

    [Fact]
    public async Task ASuccessWithoutAReadableFile_Fails_AndLeavesTheLastAnimation()
    {
        GifImporter good = Importer();
        await good.BakeAsync(Put(Gif), Whole, 24, 6, Ct);
        var liar = new FakeRunner(new HelperOutcome { Output = JsonSerializer.Serialize(new GifBakeResult(), GifBakeJsonContext.Default.GifBakeResult) });

        await Assert.ThrowsAnyAsync<IOException>(() => Importer(liar).BakeAsync("x.gif", Whole, 24, 6, Ct));
        Assert.Equal(3, (await KbAnim.LoadAsync(good.AnimPath, Ct)).Frames.Count);
    }

    [Fact]
    public async Task TheFolderInTheWay_IsAnError_NotACrash()
    {
        File.WriteAllText(AnimFolder, "a file where the folder should be");
        await Assert.ThrowsAnyAsync<IOException>(() => Importer().PreviewAsync(Put(Gif), Ct));
        File.Delete(AnimFolder);
    }

    [Fact]
    public async Task EveryFailure_HasAText()
        => Assert.Equal(Enum.GetValues<GifFailure>().Length, (await Task.FromResult(Enum.GetValues<GifFailure>().Select(L.GifFailureText))).Distinct().Count());

    [Fact]
    public async Task ARunner_EndsAHelperThatTakesTooLong()
    {
        var runner = new Win32HelperRunner(_log);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // The helper waits for its input as long as the pipe stays open; a program that reads nothing and never ends does.
        HelperOutcome outcome = await runner.RunAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "ping -n 60 127.0.0.1\n", TimeSpan.FromSeconds(1), Ct);

        Assert.True(outcome.TimedOut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ARunner_CanBeCancelled_AndKnowsAMissingProgram()
    {
        var runner = new Win32HelperRunner(_log);
        using var cancel = new CancellationTokenSource(500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"), "ping -n 60 127.0.0.1\n", TimeSpan.FromSeconds(30), cancel.Token));
        Assert.True((await runner.RunAsync(@"C:\no\such.exe", "", TimeSpan.FromSeconds(5), Ct)).Missing);
    }

    [Fact]
    public async Task ARunner_ReadsMoreOutputThanItKeeps()
    {
        HelperOutcome outcome = await new Win32HelperRunner(_log).RunAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "@for /L %i in (1,1,20000) do @echo 0123456789\nexit 5\n", TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(5, outcome.ExitCode);
        Assert.True(outcome.Output.Length <= 64 * 1024);
    }

    private sealed class RealHelper(ILogSink log) : IHelperRunner
    {
        private readonly Win32HelperRunner _runner = new(log);

        public Task<HelperOutcome> RunAsync(string program, string input, TimeSpan timeout, CancellationToken ct = default)
            => _runner.RunAsync(Helper, input, timeout, ct);
    }

    private sealed class FakeRunner(HelperOutcome outcome) : IHelperRunner
    {
        public Task<HelperOutcome> RunAsync(string program, string input, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(outcome);
    }

    private sealed class ListLog : ILogSink
    {
        public List<string> Lines { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            lock (Lines)
            {
                Lines.Add($"{level}: {message}");
            }
        }
    }
}
