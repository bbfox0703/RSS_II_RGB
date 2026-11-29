using System.Text.Json.Serialization;

namespace RSS_II_RGB.Core.Ipc;

/// <summary>
/// What a sensor sample measures. The number goes over the pipe: a value keeps its number, and a change of meaning
/// raises <see cref="CoreConstants.SensorProtocolVersion"/>.
/// </summary>
public enum SensorKind
{
    GpuTemp = 1,
    AudioBands = 2,
    CpuUtil = 3,
    MemUtil = 4,
    GpuUtil = 5,
}

/// <summary>
/// One reading streamed from the SensorsHost helper to the main app. <see cref="Values"/> holds the FFT band
/// magnitudes for <see cref="SensorKind.AudioBands"/> and a single value otherwise. Empty means there is no data.
/// </summary>
public readonly record struct SensorSample(SensorKind Kind, double[] Values, long TimestampMs)
{
    /// <summary>Whether the app can use it: the serializer leaves missing values null and checks no range.</summary>
    public bool IsValid()
    {
        (int count, double min, double max) = Kind switch
        {
            SensorKind.GpuTemp => (1, -100.0, 250.0),
            SensorKind.CpuUtil or SensorKind.MemUtil or SensorKind.GpuUtil => (1, 0.0, 100.0),
            SensorKind.AudioBands => (CoreConstants.MaxAudioBands, 0.0, 1.0),
            _ => (-1, 0.0, 0.0),
        };
        if (Values is null || Values.Length > count)
        {
            return false;
        }
        foreach (double value in Values)
        {
            if (!(value >= min && value <= max)) // false for NaN as well
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>The stream of sensor samples; it ends when no more can come.</summary>
public interface ISensorFeed
{
    IAsyncEnumerable<SensorSample> ReadAsync(CancellationToken ct = default);
}

/// <summary>Source-generated JSON context for IPC (AOT-safe, no reflection — rule 5).</summary>
[JsonSerializable(typeof(SensorSample))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public partial class SensorJsonContext : JsonSerializerContext
{
}
