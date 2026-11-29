using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.App;

/// <summary>Three ascending levels; a value type, so that configurations compare by value.</summary>
internal readonly record struct Thresholds(double T1, double T2, double T3)
{
    public double[] ToArray() => new[] { T1, T2, T3 };
}

/// <summary>Everything the main window sets on the controller, as one immutable value.</summary>
internal sealed record ControllerConfig
{
    public EffectChoice GlobalEffect { get; init; } = EffectChoice.Rainbow;
    public Rgb GlobalColor { get; init; } = new(0x00, 0xFF, 0x66);

    /// <summary>0..1; dims the base effect and nothing above it.</summary>
    public double Brightness { get; init; } = 1.0;

    public bool EnableReactive { get; init; }
    public bool EnableAudio { get; init; }
    public bool EnableStarlight { get; init; }

    public double AudioSensitivity { get; init; } = 0.9;
    public AudioLayoutChoice AudioLayout { get; init; } = AudioLayoutChoice.Spectrum;

    // Treble needs the most boost, bass the least.
    public double AudioBarsBassMultiplier { get; init; } = 0.9;
    public double AudioBarsMidMultiplier { get; init; } = 1.0;
    public double AudioBarsTrebleMultiplier { get; init; } = 2.0;

    public bool ShowMetrics { get; init; }
    public MetricLayoutChoice MetricLayout { get; init; } = MetricLayoutChoice.FunctionRow;
    public Thresholds PercentThresholds { get; init; } = new(30, 60, 90);
    public Thresholds TempThresholds { get; init; } = new(55, 65, 75);
}
