using System.Buffers.Binary;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Animation;

/// <summary>
/// A baked keyboard animation: a sequence of small RGB frames, each with a display duration. The GIF import helper
/// makes it, so the AOT app plays it back without an image library. It loops for ever; a GIF's loop count is not kept.
///
/// File (.kbanim, little-endian): "KBAN", version byte, cols byte, rows byte, frame count u16, then per frame the
/// delay in milliseconds u16 and cols×rows RGB triples. A reader refuses a version it does not know; the version that
/// follows this one keeps a reader for it.
/// </summary>
public sealed class KbAnim
{
    public const byte CurrentVersion = 1;
    private const int HeaderSize = 9;

    private static ReadOnlySpan<byte> Magic => "KBAN"u8;

    private readonly long[] _frameEndMs; // cumulative end time (exclusive) of each frame

    public KbAnim(int cols, int rows, IReadOnlyList<Frame> frames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cols, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cols, byte.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, byte.MaxValue);
        ArgumentOutOfRangeException.ThrowIfZero(frames.Count, nameof(frames));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames.Count, ushort.MaxValue, nameof(frames));

        Cols = cols;
        Rows = rows;
        Frames = frames;

        _frameEndMs = new long[frames.Count];
        long acc = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Pixels.Length != cols * rows)
            {
                throw new ArgumentException($"Frame {i} has {frames[i].Pixels.Length} pixels, expected {cols * rows}.");
            }
            // A zero-delay frame still advances playback.
            acc += Math.Max(1, (int)frames[i].DelayMs);
            _frameEndMs[i] = acc;
        }
        TotalDurationMs = acc;
    }

    /// <summary>Grid width in cells.</summary>
    public int Cols { get; }

    /// <summary>Grid height in cells.</summary>
    public int Rows { get; }

    public IReadOnlyList<Frame> Frames { get; }

    /// <summary>Length of one loop in milliseconds.</summary>
    public long TotalDurationMs { get; }

    /// <summary>One frame: its duration and cols×rows pixels, row by row.</summary>
    public sealed class Frame
    {
        private readonly Rgb[] _pixels;

        public Frame(ushort delayMs, ReadOnlySpan<Rgb> pixels)
        {
            DelayMs = delayMs;
            _pixels = pixels.ToArray();
        }

        public ushort DelayMs { get; }

        public ReadOnlySpan<Rgb> Pixels => _pixels;
    }

    /// <summary>The frame shown at a time since the start, looping.</summary>
    public Frame FrameAt(TimeSpan elapsed)
    {
        if (Frames.Count == 1)
        {
            return Frames[0];
        }

        long t = ((long)elapsed.TotalMilliseconds % TotalDurationMs + TotalDurationMs) % TotalDurationMs;
        int index = Array.BinarySearch(_frameEndMs, t + 1); // the first frame that ends after t
        return Frames[index >= 0 ? index : ~index];
    }

    public byte[] ToBytes()
    {
        int pixels = Cols * Rows;
        var bytes = new byte[HeaderSize + (long)Frames.Count * (2 + pixels * 3)];
        Magic.CopyTo(bytes);
        bytes[4] = CurrentVersion;
        bytes[5] = (byte)Cols;
        bytes[6] = (byte)Rows;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(7), (ushort)Frames.Count);
        int at = HeaderSize;
        foreach (Frame frame in Frames)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), frame.DelayMs);
            at += 2;
            foreach (Rgb px in frame.Pixels)
            {
                bytes[at++] = px.R;
                bytes[at++] = px.G;
                bytes[at++] = px.B;
            }
        }
        return bytes;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> for anything that is not exactly one animation.</summary>
    public static KbAnim Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize || !bytes.StartsWith(Magic))
        {
            throw new InvalidDataException("Not a .kbanim file (bad magic).");
        }
        if (bytes[4] != CurrentVersion)
        {
            throw new InvalidDataException($"Unsupported .kbanim version {bytes[4]}.");
        }
        int cols = bytes[5];
        int rows = bytes[6];
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes[7..]);
        int pixelCount = cols * rows;
        long expected = HeaderSize + (long)count * (2 + pixelCount * 3);
        if (pixelCount == 0 || count == 0 || bytes.Length != expected)
        {
            throw new InvalidDataException($"Malformed .kbanim: {cols}x{rows}, {count} frames, {bytes.Length} bytes, expected {expected}.");
        }

        var frames = new Frame[count];
        var pixels = new Rgb[pixelCount];
        ReadOnlySpan<byte> rest = bytes[HeaderSize..];
        for (int i = 0; i < count; i++)
        {
            ushort delay = BinaryPrimitives.ReadUInt16LittleEndian(rest);
            rest = rest[2..];
            for (int p = 0; p < pixelCount; p++)
            {
                pixels[p] = new Rgb(rest[0], rest[1], rest[2]);
                rest = rest[3..];
            }
            frames[i] = new Frame(delay, pixels);
        }
        return new KbAnim(cols, rows, frames);
    }

    /// <summary>Throws <see cref="InvalidDataException"/> like <see cref="Parse"/>, or what opening the file throws.</summary>
    public static async Task<KbAnim> LoadAsync(string path, CancellationToken ct = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        if (file.Length > CoreConstants.MaxAnimBytes)
        {
            throw new InvalidDataException($"The .kbanim file has {file.Length} bytes.");
        }
        var bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        return await Task.Run(() => Parse(bytes), ct).ConfigureAwait(false);
    }
}
