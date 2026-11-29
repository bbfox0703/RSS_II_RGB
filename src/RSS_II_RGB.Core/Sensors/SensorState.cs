using RSS_II_RGB.Core.Ipc;

namespace RSS_II_RGB.Core.Sensors;

/// <summary>
/// Thread-safe holder of the latest sensor values: written by the feed, read by the effect layers. A value that is not
/// renewed expires, so a helper that stopped does not leave its last picture on the keys. No data reads as NaN, or as
/// zero bands.
/// </summary>
public sealed class SensorState
{
    private struct Reading
    {
        public double Value;
        public long At;
    }

    private readonly object _gate = new();
    private readonly Func<long> _nowMs;
    private Reading _gpuTemp = new() { Value = double.NaN };
    private Reading _cpuUtil = new() { Value = double.NaN };
    private Reading _memUtil = new() { Value = double.NaN };
    private Reading _gpuUtil = new() { Value = double.NaN };
    private double[] _audioBands = Array.Empty<double>();
    private long _audioAt;

    public SensorState() : this(static () => Environment.TickCount64)
    {
    }

    /// <param name="nowMs">A clock in milliseconds.</param>
    public SensorState(Func<long> nowMs) => _nowMs = nowMs;

    /// <summary>An invalid sample is ignored.</summary>
    public void Apply(SensorSample sample)
    {
        if (!sample.IsValid())
        {
            return;
        }
        long now = _nowMs();
        double value = sample.Values.Length > 0 ? sample.Values[0] : double.NaN;
        lock (_gate)
        {
            switch (sample.Kind)
            {
                case SensorKind.GpuTemp:
                    _gpuTemp = new Reading { Value = value, At = now };
                    break;
                case SensorKind.CpuUtil:
                    _cpuUtil = new Reading { Value = value, At = now };
                    break;
                case SensorKind.MemUtil:
                    _memUtil = new Reading { Value = value, At = now };
                    break;
                case SensorKind.GpuUtil:
                    _gpuUtil = new Reading { Value = value, At = now };
                    break;
                case SensorKind.AudioBands:
                    _audioBands = (double[])sample.Values.Clone();
                    _audioAt = now;
                    break;
            }
        }
    }

    public double GpuTemp => Read(ref _gpuTemp);

    public double CpuUtil => Read(ref _cpuUtil);

    public double MemUtil => Read(ref _memUtil);

    public double GpuUtil => Read(ref _gpuUtil);

    private double Read(ref Reading reading)
    {
        long now = _nowMs();
        lock (_gate)
        {
            return now - reading.At <= CoreConstants.MetricLifetimeMs ? reading.Value : double.NaN;
        }
    }

    /// <summary>Copy the latest audio bands into <paramref name="dest"/>; returns the count copied.</summary>
    /// <remarks>
    /// The whole spectrum is always covered: a source with more bands than <paramref name="dest"/> holds is averaged
    /// into it, not cut off.
    /// </remarks>
    public int CopyAudioBands(Span<double> dest)
    {
        long now = _nowMs();
        lock (_gate)
        {
            if (now - _audioAt > CoreConstants.AudioLifetimeMs)
            {
                return 0;
            }

            if (_audioBands.Length > dest.Length)
            {
                for (int i = 0; i < dest.Length; i++)
                {
                    int from = i * _audioBands.Length / dest.Length;
                    int to = (i + 1) * _audioBands.Length / dest.Length;
                    double sum = 0;
                    for (int b = from; b < to; b++)
                    {
                        sum += _audioBands[b];
                    }
                    dest[i] = sum / (to - from);
                }
                return dest.Length;
            }

            _audioBands.CopyTo(dest);
            return _audioBands.Length;
        }
    }
}
