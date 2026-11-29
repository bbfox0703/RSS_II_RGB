namespace RSS_II_RGB.Core.Audio;

/// <summary>
/// Turns mono samples into <see cref="CoreConstants.AudioBandCount"/> logarithmic band levels in 0..1, with per-band
/// auto-gain, a silence gate, and fast-attack / slow-release smoothing. All times are in seconds, so it behaves the
/// same at every sample rate. Whatever is fed, the levels are finite. Not thread-safe.
/// </summary>
public sealed class AudioAnalyzer
{
    private const int BandCount = CoreConstants.AudioBandCount;
    private const double Reference = 1024.0 / 48000; // the hop the constants below are given for, seconds
    private const double SilenceRms = 0.002;         // overall loudness below this = black (no flicker)
    private const double PeakFloor = 0.02;           // per-band gain floor
    private const double PeakDecay = 0.99;           // adaptive-gain decay per reference hop
    private const double Attack = 0.55;              // smoothing of a rising band (higher = calmer)
    private const double Release = 0.9;              // smoothing of a falling band (~0.45 s fade-out)
    private const float MaxSample = 16f;             // beyond any real signal; keeps the sums finite

    // Two windows: the long one tells the low bands apart, which lie closer than a short window resolves; the short
    // one keeps the others quick.
    private const int LongFactor = 4;
    private const double ShortSeconds = Reference;

    private readonly Fft _short;
    private readonly Fft _long;
    private readonly double[] _shortPower;
    private readonly double[] _longPower;
    private readonly float[] _ring;     // the last long window of samples
    private readonly float[] _ordered;  // the same, oldest first
    private readonly Band[] _bandMap = new Band[BandCount];
    private readonly double _peakDecay;
    private readonly double _attack;
    private readonly double _release;
    private readonly double[] _peaks = new double[BandCount];
    private readonly double[] _levels = new double[BandCount];
    private int _ringPos;
    private int _sinceHop;

    private readonly record struct Band(bool Long, int From, int To, double Divisor);

    public AudioAnalyzer(int sampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }
        SampleRate = sampleRate;
        HopSize = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(64, sampleRate * ShortSeconds * 0.75));
        _short = new Fft(HopSize);
        _long = new Fft(HopSize * LongFactor);
        _shortPower = new double[_short.Size / 2];
        _longPower = new double[_long.Size / 2];
        _ring = new float[_long.Size];
        _ordered = new float[_long.Size];

        double hops = HopSize / (double)sampleRate / Reference;
        _peakDecay = Math.Pow(PeakDecay, hops);
        _attack = Math.Pow(Attack, hops);
        _release = Math.Pow(Release, hops);
        MapBands();
        Array.Fill(_peaks, PeakFloor);
    }

    public int SampleRate { get; }

    /// <summary>The levels change once per this many samples, about 21 ms.</summary>
    public int HopSize { get; }

    /// <summary>The current levels.</summary>
    public ReadOnlySpan<double> Levels => _levels;

    // Logarithmic (constant-ratio) band edges, so bass, mid and treble each get a fair share of the keyboard width. A
    // band owns the bins whose frequency lies in it, so no two bands read the same bin.
    private void MapBands()
    {
        double ratio = CoreConstants.AudioMaxHz / CoreConstants.AudioMinHz;
        double shortBinHz = SampleRate / (double)_short.Size;
        double longBinHz = SampleRate / (double)_long.Size;
        for (int b = 0; b < BandCount; b++)
        {
            double lo = CoreConstants.AudioMinHz * Math.Pow(ratio, (double)b / BandCount);
            double hi = CoreConstants.AudioMinHz * Math.Pow(ratio, (double)(b + 1) / BandCount);
            bool useLong = hi - lo < 2 * shortBinHz;
            double binHz = useLong ? longBinHz : shortBinHz;
            int last = (useLong ? _long.Size : _short.Size) / 2 - 1;
            int from = (int)Math.Ceiling(lo / binHz);
            int to = Math.Max(from + 1, (int)Math.Ceiling(hi / binHz));
            from = Math.Clamp(from, 1, last);
            to = Math.Clamp(to, from + 1, last + 1);

            // The power of a band is shared out over the short bins it spans, so that the same sound reads the same
            // through either window.
            double divisor = useLong ? Math.Max(1, (to - from) * longBinHz / shortBinHz) : to - from;
            _bandMap[b] = new Band(useLong, from, to, divisor);
        }
    }

    /// <summary>Feed samples; a value that is not finite counts as silence.</summary>
    public void Add(ReadOnlySpan<float> samples)
    {
        foreach (float sample in samples)
        {
            Add(float.IsFinite(sample) ? Math.Clamp(sample, -MaxSample, MaxSample) : 0f);
        }
    }

    /// <summary>Feed silence, so that the levels fade while the source sends nothing.</summary>
    public void AddSilence(TimeSpan duration)
    {
        // Beyond this everything has faded, so a long gap costs no more than a short one.
        double seconds = Math.Min(duration.TotalSeconds, 3);
        for (int i = (int)(seconds * SampleRate); i > 0; i--)
        {
            Add(0f);
        }
    }

    private void Add(float sample)
    {
        _ring[_ringPos] = sample;
        _ringPos = (_ringPos + 1) % _ring.Length;
        if (++_sinceHop == HopSize)
        {
            _sinceHop = 0;
            Analyze();
        }
    }

    private void Analyze()
    {
        _ring.AsSpan(_ringPos).CopyTo(_ordered);
        _ring.AsSpan(0, _ringPos).CopyTo(_ordered.AsSpan(_ring.Length - _ringPos));
        ReadOnlySpan<float> recent = _ordered.AsSpan(_ordered.Length - HopSize);

        double energy = 0;
        foreach (float sample in recent)
        {
            energy += (double)sample * sample;
        }
        bool silent = Math.Sqrt(energy / HopSize) < SilenceRms;
        if (!silent)
        {
            _short.Power(recent, _shortPower);
            _long.Power(_ordered, _longPower);
        }

        for (int b = 0; b < BandCount; b++)
        {
            double target = 0;
            _peaks[b] = Math.Max(_peaks[b] * _peakDecay, PeakFloor);
            if (!silent)
            {
                Band band = _bandMap[b];
                double[] power = band.Long ? _longPower : _shortPower;
                double sum = 0;
                for (int k = band.From; k < band.To; k++)
                {
                    sum += power[k];
                }
                double magnitude = Math.Sqrt(sum / band.Divisor);

                // Per-band auto-gain: each band fills its own range, so the whole keyboard responds even though
                // treble carries far less energy than bass.
                _peaks[b] = Math.Max(_peaks[b], magnitude);
                target = Math.Clamp(Math.Pow(magnitude / _peaks[b], 0.7), 0, 1);
            }
            double factor = target > _levels[b] ? _attack : _release;
            _levels[b] = _levels[b] * factor + target * (1 - factor);
        }
    }
}
