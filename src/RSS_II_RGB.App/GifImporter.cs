using System.Text.Json;
using Avalonia;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.App;

/// <summary>Why an import did not succeed; <see cref="L.GifFailureText"/> has the user's text.</summary>
internal enum GifFailure
{
    Failed,
    NoLocalPath,
    NotAGif,
    TooLarge,
    Damaged,
    TimedOut,
    HelperMissing,
    RuntimeMissing,
}

/// <summary>An import that ends with a message for the user; the cause is in the log.</summary>
internal sealed class GifImportException(GifFailure failure) : Exception(failure.ToString())
{
    public GifFailure Failure { get; } = failure;
}

/// <summary>
/// The steps of a GIF import that need no window: the preview and the bake, both done by the GifBakeHost helper. This
/// process never decodes the GIF; it opens the helper's PNG and .kbanim.
/// </summary>
internal sealed class GifImporter
{
    private readonly IHelperRunner _runner;
    private readonly ILogSink _log;
    private readonly string _folder;

    public GifImporter(IHelperRunner runner, ILogSink log) : this(runner, log, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        CoreConstants.AppFolderName, AppConstants.AnimsFolder))
    {
    }

    internal GifImporter(IHelperRunner runner, ILogSink log, string folder)
    {
        _runner = runner;
        _log = log;
        _folder = folder;
    }

    /// <summary>Where the imported animation is kept.</summary>
    public string AnimPath => Path.Combine(_folder, AppConstants.AnimFileName);

    /// <summary>The first frame as PNG bytes, and the size of the GIF's canvas.</summary>
    public async Task<(byte[] Png, PixelSize Canvas)> PreviewAsync(string gifPath, CancellationToken ct)
    {
        using var output = new TempFile(_folder);
        GifBakeResult result = await RunAsync(new GifBakeRequest
        {
            Task = GifTask.Preview,
            SourceGifPath = gifPath,
            OutputPath = output.Path,
        }, ct).ConfigureAwait(false);
        if (result.Width < 1 || result.Height < 1)
        {
            throw Fail(GifFailure.Damaged, "The helper reported no size.");
        }
        return (await File.ReadAllBytesAsync(output.Path, ct).ConfigureAwait(false), new PixelSize(result.Width, result.Height));
    }

    /// <summary>Bake the GIF, and put the result in the place of the last one once it has proved readable.</summary>
    public async Task<KbAnim> BakeAsync(string gifPath, PixelRect crop, int cols, int rows, CancellationToken ct)
    {
        using var output = new TempFile(_folder);
        await RunAsync(new GifBakeRequest
        {
            Task = GifTask.Bake,
            SourceGifPath = gifPath,
            OutputPath = output.Path,
            CropX = crop.X,
            CropY = crop.Y,
            CropWidth = crop.Width,
            CropHeight = crop.Height,
            Cols = cols,
            Rows = rows,
        }, ct).ConfigureAwait(false);

        KbAnim anim = await KbAnim.LoadAsync(output.Path, ct).ConfigureAwait(false);
        File.Move(output.Path, AnimPath, overwrite: true);
        return anim;
    }

    private async Task<GifBakeResult> RunAsync(GifBakeRequest request, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        HelperOutcome outcome = await _runner.RunAsync(
            Path.Combine(AppContext.BaseDirectory, AppConstants.GifBakeHostPath),
            JsonSerializer.Serialize(request, GifBakeJsonContext.Default.GifBakeRequest),
            AppConstants.GifTimeout, ct).ConfigureAwait(false);

        if (outcome.Missing)
        {
            throw Fail(GifFailure.HelperMissing, "GifBakeHost is not installed.");
        }
        if (outcome.RuntimeMissing)
        {
            throw Fail(GifFailure.RuntimeMissing, $"GifBakeHost needs the .NET Runtime (0x{outcome.ExitCode:X8}).");
        }
        if (outcome.TimedOut)
        {
            throw Fail(GifFailure.TimedOut, $"GifBakeHost did not finish ({request.Task}).");
        }

        GifBakeResult? result = Parse(outcome.Output);
        if (result is null)
        {
            throw Fail(GifFailure.Failed, $"GifBakeHost gave no result (exit code {outcome.ExitCode}). {outcome.Errors}");
        }
        return result.Error switch
        {
            GifError.None => result,
            GifError.NotAGif => throw Fail(GifFailure.NotAGif, result.Message),
            GifError.TooLarge => throw Fail(GifFailure.TooLarge, result.Message),
            GifError.Damaged => throw Fail(GifFailure.Damaged, result.Message),
            _ => throw Fail(GifFailure.Failed, result.Message),
        };
    }

    private static GifBakeResult? Parse(string output)
    {
        try
        {
            return JsonSerializer.Deserialize(output, GifBakeJsonContext.Default.GifBakeResult);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private GifImportException Fail(GifFailure failure, string? cause)
    {
        _log.Log(LogLevel.Warning, $"GIF import: {failure}. {cause}");
        return new GifImportException(failure);
    }

    // A name nobody else uses, gone in any case.
    private sealed class TempFile(string folder) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(folder, $"import-{Guid.NewGuid():N}{AppConstants.TempFileSuffix}");

        public void Dispose()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It stays behind.
            }
        }
    }
}
