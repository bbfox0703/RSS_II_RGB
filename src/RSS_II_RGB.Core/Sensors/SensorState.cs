using RSS_II_RGB.Core.Ipc;

namespace RSS_II_RGB.Core.Sensors;

/// <summary>
/// Latest sensor readings, written by the sensor feed pump and read by sensor-
/// driven effect layers. Thread-safe (updates ~10-60 Hz, reads ~40 Hz).
/// Temperatures are NaN until the first sample arrives.
/// </summary>
public sealed class SensorState
{
    private readonly object _gate = new();
    private double _cpuTemp = double.NaN;
    private double _gpuTemp = double.NaN;
    private double _cpuUtil = double.NaN;
    private double _memUtil = double.NaN;
    private double _gpuUtil = double.NaN;
    private double[] _audioBands = Array.Empty<double>();

    public void Apply(SensorSample sample)
    {
        lock (_gate)
        {
            switch (sample.Kind)
            {
                case SensorKind.CpuTemp:
                    if (sample.Values.Length > 0) _cpuTemp = sample.Values[0];
                    break;
                case SensorKind.GpuTemp:
                    if (sample.Values.Length > 0) _gpuTemp = sample.Values[0];
                    break;
                case SensorKind.CpuUtil:
                    if (sample.Values.Length > 0) _cpuUtil = sample.Values[0];
                    break;
                case SensorKind.MemUtil:
                    if (sample.Values.Length > 0) _memUtil = sample.Values[0];
                    break;
                case SensorKind.GpuUtil:
                    if (sample.Values.Length > 0) _gpuUtil = sample.Values[0];
                    break;
                case SensorKind.AudioBands:
                    _audioBands = sample.Values;
                    break;
            }
        }
    }

    public double CpuTemp
    {
        get { lock (_gate) { return _cpuTemp; } }
    }

    public double GpuTemp
    {
        get { lock (_gate) { return _gpuTemp; } }
    }

    public double CpuUtil
    {
        get { lock (_gate) { return _cpuUtil; } }
    }

    public double MemUtil
    {
        get { lock (_gate) { return _memUtil; } }
    }

    public double GpuUtil
    {
        get { lock (_gate) { return _gpuUtil; } }
    }

    /// <summary>Copy the latest audio band magnitudes into <paramref name="dest"/>; returns the count copied.</summary>
    /// <remarks>
    /// The whole spectrum is always covered: a source with more bands than <paramref name="dest"/> holds is averaged
    /// into it, not cut off.
    /// </remarks>
    public int CopyAudioBands(Span<double> dest)
    {
        lock (_gate)
        {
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

            int n = Math.Min(dest.Length, _audioBands.Length);
            _audioBands.AsSpan(0, n).CopyTo(dest);
            return n;
        }
    }
}
