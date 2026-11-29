using System.Buffers.Binary;

namespace RSS_II_RGB.Core.Audio;

/// <summary>How a sample is stored.</summary>
public enum SampleFormat
{
    Float32,
    Pcm16,
    Pcm24,
    Pcm32,
}

/// <summary>Converts interleaved sample bytes to mono floats in -1..1.</summary>
public static class SampleConverter
{
    public static int BytesPerSample(SampleFormat format) => format switch
    {
        SampleFormat.Pcm16 => 2,
        SampleFormat.Pcm24 => 3,
        _ => 4,
    };

    /// <summary>
    /// Average the channels of as many whole frames as both spans hold; returns how many. Values are passed on as they
    /// are, so a float that is not finite stays so.
    /// </summary>
    public static int ToMono(ReadOnlySpan<byte> bytes, SampleFormat format, int channels, Span<float> mono)
    {
        int size = BytesPerSample(format);
        int frames = channels <= 0 ? 0 : Math.Min(bytes.Length / (size * channels), mono.Length);
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++)
            {
                sum += Read(bytes.Slice((f * channels + c) * size, size), format);
            }
            mono[f] = sum / channels;
        }
        return frames;
    }

    private static float Read(ReadOnlySpan<byte> b, SampleFormat format) => format switch
    {
        SampleFormat.Pcm16 => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768f,
        SampleFormat.Pcm24 => ((b[0] << 8 | b[1] << 16 | b[2] << 24) >> 8) / 8388608f,
        SampleFormat.Pcm32 => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648f,
        _ => BinaryPrimitives.ReadSingleLittleEndian(b),
    };
}
