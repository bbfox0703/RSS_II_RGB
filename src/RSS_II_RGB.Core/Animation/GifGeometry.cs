using System.Buffers.Binary;

namespace RSS_II_RGB.Core.Animation;

/// <summary>Pure geometry and header checks of the GIF import.</summary>
public static class GifGeometry
{
    public const int HeaderSize = 10;

    /// <summary>The canvas size, when the bytes begin with a GIF's signature.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = height = 0;
        if (bytes.Length < HeaderSize || (!bytes.StartsWith("GIF87a"u8) && !bytes.StartsWith("GIF89a"u8)))
        {
            return false;
        }
        width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
        height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]);
        return true;
    }

    /// <summary>
    /// The whole-pixel rectangle closest to a wish that lies inside the source and has the grid's aspect, as closely as
    /// whole pixels allow.
    /// </summary>
    public static (int X, int Y, int Width, int Height) FitCrop(
        double x, double y, double width, int sourceWidth, int sourceHeight, int cols, int rows)
    {
        double aspect = (double)cols / rows;
        int w = (int)Math.Clamp(Math.Round(width), 1, sourceWidth);
        int h = HeightFor(w);
        if (h > sourceHeight)
        {
            h = sourceHeight;
            w = Math.Clamp((int)Math.Round(h * aspect), 1, sourceWidth);
        }
        return ((int)Math.Clamp(Math.Round(x), 0, sourceWidth - w),
                (int)Math.Clamp(Math.Round(y), 0, sourceHeight - h), w, h);

        int HeightFor(int wide) => Math.Max(1, (int)Math.Round(wide / aspect));
    }

    /// <summary>The largest centred rectangle of the grid's aspect.</summary>
    public static (int X, int Y, int Width, int Height) DefaultCrop(int sourceWidth, int sourceHeight, int cols, int rows)
    {
        (_, _, int w, int h) = FitCrop(0, 0, sourceWidth, sourceWidth, sourceHeight, cols, rows);
        return ((sourceWidth - w) / 2, (sourceHeight - h) / 2, w, h);
    }

    /// <summary>A frame's duration; a delay too short to mean anything plays at the usual 100 ms, as in browsers.</summary>
    public static ushort FrameDelayMs(long delayMs) => delayMs <= 10 ? (ushort)100 : (ushort)Math.Min(delayMs, ushort.MaxValue);
}
