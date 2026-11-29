using System.Text.Json.Serialization;

namespace RSS_II_RGB.Core.Ipc;

/// <summary>What the GifBakeHost helper is asked to do.</summary>
public enum GifTask
{
    /// <summary>Write the first frame as a PNG, no larger than <see cref="CoreConstants.GifPreviewSide"/>.</summary>
    Preview,

    /// <summary>Crop and shrink every frame to the grid and write a .kbanim.</summary>
    Bake,
}

/// <summary>Why the helper could not do it. The text of the cause is for the log.</summary>
public enum GifError
{
    None,
    NotAGif,
    TooLarge,
    Damaged,
    Failed,
}

/// <summary>
/// One-shot request to the non-AOT GifBakeHost helper, as JSON on its standard input. The image library (Magick.NET)
/// lives only in the helper, never in the AOT main app (rule 5).
/// </summary>
public sealed record GifBakeRequest
{
    public GifTask Task { get; init; }
    public string SourceGifPath { get; init; } = "";

    /// <summary>A file that does not exist yet.</summary>
    public string OutputPath { get; init; } = "";

    // Crop rectangle in pixels of the GIF's canvas.
    public int CropX { get; init; }
    public int CropY { get; init; }
    public int CropWidth { get; init; }
    public int CropHeight { get; init; }

    // Target grid of a bake.
    public int Cols { get; init; }
    public int Rows { get; init; }
}

/// <summary>The helper's answer: a single JSON line on its standard output.</summary>
public sealed record GifBakeResult
{
    public GifError Error { get; init; }
    public string? Message { get; init; }

    // The GIF's canvas, which the crop rectangle refers to.
    public int Width { get; init; }
    public int Height { get; init; }
}

/// <summary>Source-generated JSON context for the bake IPC (AOT-safe — rule 5).</summary>
[JsonSerializable(typeof(GifBakeRequest))]
[JsonSerializable(typeof(GifBakeResult))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public partial class GifBakeJsonContext : JsonSerializerContext
{
}
