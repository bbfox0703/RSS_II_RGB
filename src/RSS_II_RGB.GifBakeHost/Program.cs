using System.Text.Json;
using ImageMagick;
using ImageMagick.Configuration;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.GifBakeHost;

// One-shot non-AOT helper for GIF imports. Reads a GifBakeRequest as JSON from standard input, does it, and writes a
// GifBakeResult as one JSON line to standard output. The GIF is untrusted: the image library may read the GIF format
// and write PNG and nothing else, within the limits below; the app limits the time.
internal static class Program
{
    private const ulong MaxMemory = 2UL * 1024 * 1024 * 1024; // all frames are held at once
    private const ulong MaxFrames = 10_000;

    private const string Policy = """
        <policymap>
          <policy domain="delegate" rights="none" pattern="*"/>
          <policy domain="filter" rights="none" pattern="*"/>
          <policy domain="path" rights="none" pattern="@*"/>
          <policy domain="coder" rights="none" pattern="*"/>
          <policy domain="coder" rights="read" pattern="GIF"/>
          <policy domain="coder" rights="write" pattern="PNG"/>
        </policymap>
        """;

    private static async Task<int> Main()
    {
        GifBakeResult result;
        try
        {
            string json = await Console.In.ReadToEndAsync();
            GifBakeRequest request = JsonSerializer.Deserialize(json, GifBakeJsonContext.Default.GifBakeRequest)
                ?? throw new InvalidDataException("There is no request.");
            result = Run(request);
        }
        catch (MagickException ex) when (ex is MagickResourceLimitErrorException or MagickCacheErrorException)
        {
            result = Failure(GifError.TooLarge, ex);
        }
        catch (MagickException ex)
        {
            result = Failure(GifError.Damaged, ex);
        }
        catch (Exception ex)
        {
            result = Failure(GifError.Failed, ex);
        }
        Console.Out.WriteLine(JsonSerializer.Serialize(result, GifBakeJsonContext.Default.GifBakeResult));
        return result.Error == GifError.None ? 0 : 1;
    }

    private static GifBakeResult Failure(GifError error, Exception ex) => new() { Error = error, Message = $"{ex.GetType().Name}: {ex.Message}" };

    private static GifBakeResult Run(GifBakeRequest request)
    {
        if (request.Task == GifTask.Bake && (request.Cols is < 1 or > byte.MaxValue || request.Rows is < 1 or > byte.MaxValue))
        {
            throw new InvalidDataException($"The grid is {request.Cols}x{request.Rows}.");
        }

        var header = new byte[GifGeometry.HeaderSize];
        int read;
        using (FileStream file = File.OpenRead(request.SourceGifPath))
        {
            read = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        }
        if (!GifGeometry.TryReadHeader(header.AsSpan(0, read), out int width, out int height))
        {
            return new GifBakeResult { Error = GifError.NotAGif };
        }
        if (width > CoreConstants.MaxGifSide || height > CoreConstants.MaxGifSide)
        {
            return new GifBakeResult { Error = GifError.TooLarge, Message = $"{width}x{height}" };
        }

        IConfigurationFiles files = ConfigurationFiles.Default;
        files.Policy.Data = Policy;
        MagickNET.Initialize(files);
        ResourceLimits.Width = CoreConstants.MaxGifSide;
        ResourceLimits.Height = CoreConstants.MaxGifSide;
        ResourceLimits.Memory = MaxMemory;
        ResourceLimits.Disk = 0;
        ResourceLimits.ListLength = MaxFrames;

        return request.Task == GifTask.Preview ? Preview(request) : Bake(request);
    }

    // Coalesced: each frame becomes a full canvas.
    private static MagickImageCollection Read(GifBakeRequest request, uint? frames = null)
    {
        var settings = new MagickReadSettings { Format = MagickFormat.Gif };
        if (frames is not null)
        {
            settings.FrameIndex = 0;
            settings.FrameCount = frames;
        }
        var collection = new MagickImageCollection();
        try
        {
            collection.Read(request.SourceGifPath, settings);
            collection.Coalesce();
            if (collection.Count == 0)
            {
                throw new InvalidDataException("The GIF contains no frames.");
            }
            return collection;
        }
        catch
        {
            collection.Dispose();
            throw;
        }
    }

    private static GifBakeResult Preview(GifBakeRequest request)
    {
        using MagickImageCollection collection = Read(request, frames: 1);
        IMagickImage<byte> image = collection[0];
        uint width = image.Width, height = image.Height;
        image.ResetPage();
        if (Math.Max(width, height) > CoreConstants.GifPreviewSide)
        {
            image.Resize(CoreConstants.GifPreviewSide, CoreConstants.GifPreviewSide);
        }
        image.Format = MagickFormat.Png;
        WriteNew(request.OutputPath, image.ToByteArray(MagickFormat.Png));
        return new GifBakeResult { Width = (int)width, Height = (int)height };
    }

    private static GifBakeResult Bake(GifBakeRequest request)
    {
        using MagickImageCollection collection = Read(request);
        int width = (int)collection[0].Width, height = (int)collection[0].Height;

        var frames = new List<KbAnim.Frame>(collection.Count);
        foreach (IMagickImage<byte> image in collection)
        {
            frames.Add(BakeFrame(request, image));
            image.Dispose(); // the canvas is not needed any more, and there can be many
        }
        WriteNew(request.OutputPath, new KbAnim(request.Cols, request.Rows, frames).ToBytes());
        return new GifBakeResult { Width = width, Height = height };
    }

    private static KbAnim.Frame BakeFrame(GifBakeRequest request, IMagickImage<byte> image)
    {
        long delayMs = image.AnimationTicksPerSecond > 0
            ? (long)Math.Round(image.AnimationDelay * 1000.0 / image.AnimationTicksPerSecond)
            : image.AnimationDelay * 10L;

        (int x, int y, int w, int h) = GifGeometry.FitCrop(request.CropX, request.CropY, request.CropWidth,
            (int)image.Width, (int)image.Height, request.Cols, request.Rows);
        image.Crop(new MagickGeometry(x, y, (uint)w, (uint)h));
        image.ResetPage();
        image.FilterType = FilterType.Triangle;
        image.Resize(new MagickGeometry((uint)request.Cols, (uint)request.Rows) { IgnoreAspectRatio = true });

        // Flatten any GIF transparency onto black so unlit areas read as "off".
        image.BackgroundColor = MagickColors.Black;
        image.Alpha(AlphaAction.Remove);

        var pixels = new Rgb[request.Cols * request.Rows];
        using IPixelCollection<byte> source = image.GetPixels();
        for (int i = 0; i < pixels.Length; i++)
        {
            IMagickColor<byte>? c = source.GetPixel(i % request.Cols, i / request.Cols).ToColor();
            pixels[i] = c is null ? Rgb.Black : new Rgb(c.R, c.G, c.B);
        }
        return new KbAnim.Frame(GifGeometry.FrameDelayMs(delayMs), pixels);
    }

    // Never over an existing file: the app moves a finished one into place.
    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }
}
