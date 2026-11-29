namespace RSS_II_RGB.Core.Audio;

/// <summary>
/// A Hann-windowed FFT of one size that yields the amplitude of each bin: a full-scale sine reads 0.25 in its bin,
/// whatever the size. Not thread-safe.
/// </summary>
public sealed class Fft
{
    private readonly int _bits;
    private readonly double[] _window;
    private readonly double[] _cos;
    private readonly double[] _sin;
    private readonly double[] _re;
    private readonly double[] _im;

    public Fft(int size)
    {
        if (size < 2 || !int.IsPow2(size))
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "The size must be a power of two.");
        }
        Size = size;
        _bits = int.Log2(size);
        _window = new double[size];
        _cos = new double[size / 2];
        _sin = new double[size / 2];
        _re = new double[size];
        _im = new double[size];
        for (int i = 0; i < size; i++)
        {
            _window[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (size - 1)));
        }
        for (int i = 0; i < size / 2; i++)
        {
            _cos[i] = Math.Cos(2 * Math.PI * i / size);
            _sin[i] = -Math.Sin(2 * Math.PI * i / size);
        }
    }

    public int Size { get; }

    /// <summary>Square of the amplitude of the bins 0 .. Size/2-1.</summary>
    public void Power(ReadOnlySpan<float> samples, Span<double> power)
    {
        for (int i = 0; i < Size; i++)
        {
            int j = (int)(Reverse((uint)i) >> (32 - _bits));
            _re[j] = samples[i] * _window[i];
            _im[j] = 0;
        }

        for (int half = 1, step = Size / 2; half < Size; half *= 2, step /= 2)
        {
            for (int start = 0; start < Size; start += 2 * half)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = _cos[k * step], wi = _sin[k * step];
                    int a = start + k, b = a + half;
                    double re = _re[b] * wr - _im[b] * wi;
                    double im = _re[b] * wi + _im[b] * wr;
                    _re[b] = _re[a] - re;
                    _im[b] = _im[a] - im;
                    _re[a] += re;
                    _im[a] += im;
                }
            }
        }

        double scale = 1.0 / ((double)Size * Size);
        for (int k = 0; k < Size / 2; k++)
        {
            power[k] = (_re[k] * _re[k] + _im[k] * _im[k]) * scale;
        }
    }

    private static uint Reverse(uint v)
    {
        v = (v >> 1 & 0x55555555) | (v & 0x55555555) << 1;
        v = (v >> 2 & 0x33333333) | (v & 0x33333333) << 2;
        v = (v >> 4 & 0x0F0F0F0F) | (v & 0x0F0F0F0F) << 4;
        v = (v >> 8 & 0x00FF00FF) | (v & 0x00FF00FF) << 8;
        return v >> 16 | v << 16;
    }
}
