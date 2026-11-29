using System.Text.Json.Serialization;
using RSS_II_RGB.Core.Layout;

namespace RSS_II_RGB.App;

/// <summary>Persisted app state — restored on launch so a setup survives restarts.</summary>
internal sealed class AppSettings
{
    [JsonConverter(typeof(BaseEffectConverter))]
    public EffectChoice GlobalEffect { get; set; } = EffectChoice.Rainbow;

    public string GlobalColorHex { get; set; } = "00FF66";

    public double BrightnessPercent { get; set; } = 100;

    // Independent display overlays, layered on top of the base effect.
    public bool EnableReactive { get; set; }

    public bool EnableAudio { get; set; }

    // Starlight overlay (twinkling stars above the base effect, below other overlays).
    public bool EnableStarlight { get; set; }

    public double AudioSensitivity { get; set; } = 0.9;

    // Global audio overlay: spectrum vs three-region bars, and the per-region bars multipliers.
    [JsonConverter(typeof(TolerantEnumConverter<AudioLayoutChoice>))]
    public AudioLayoutChoice AudioLayout { get; set; } = AudioLayoutChoice.Spectrum;

    public double AudioBarsBassMultiplier { get; set; } = 0.9;

    public double AudioBarsMidMultiplier { get; set; } = 1.0;

    public double AudioBarsTrebleMultiplier { get; set; } = 2.0;

    // System-metric overlay.
    public bool ShowMetrics { get; set; }

    [JsonConverter(typeof(TolerantEnumConverter<MetricLayoutChoice>))]
    public MetricLayoutChoice MetricLayout { get; set; } = MetricLayoutChoice.FunctionRow;

    public double[] PercentThresholds { get; set; } = { 30, 60, 90 };

    public double[] TempThresholds { get; set; } = { 55, 65, 75 };

    // GIF animation effect: the baked .kbanim plus the source GIF + crop rectangle
    // (source pixels: [x, y, width, height]) so the import can be re-opened/re-edited.
    public string? GifAnimPath { get; set; }

    public string? GifSourcePath { get; set; }

    public int[] GifCrop { get; set; } = Array.Empty<int>();

    public List<ZoneSetting> Zones { get; set; } = new();

    /// <summary>
    /// Replace every value the app cannot use: the file is user-writable, and the serializer assigns null to
    /// non-nullable properties. The ranges are those of the controls in the main window. True when anything changed.
    /// </summary>
    public bool Normalize()
    {
        var defaults = new AppSettings();
        bool changed = false;

        GlobalColorHex = Fix(GlobalColorHex, IsColor(GlobalColorHex), defaults.GlobalColorHex, ref changed);
        BrightnessPercent = Clamp(BrightnessPercent, 0, 100, defaults.BrightnessPercent, ref changed);
        AudioSensitivity = Clamp(AudioSensitivity, 0.5, 4, defaults.AudioSensitivity, ref changed);
        AudioBarsBassMultiplier = Clamp(AudioBarsBassMultiplier, 0.3, 3, defaults.AudioBarsBassMultiplier, ref changed);
        AudioBarsMidMultiplier = Clamp(AudioBarsMidMultiplier, 0.3, 3, defaults.AudioBarsMidMultiplier, ref changed);
        AudioBarsTrebleMultiplier = Clamp(AudioBarsTrebleMultiplier, 0.3, 3, defaults.AudioBarsTrebleMultiplier, ref changed);
        PercentThresholds = Thresholds(PercentThresholds, 100, defaults.PercentThresholds, ref changed);
        TempThresholds = Thresholds(TempThresholds, 120, defaults.TempThresholds, ref changed);
        GifCrop = Fix(GifCrop, GifCrop is { Length: 0 or 4 }, defaults.GifCrop, ref changed);

        var zones = new List<ZoneSetting>();
        foreach (ZoneSetting? zone in Zones ?? new List<ZoneSetting>())
        {
            if (zone is null || zones.Count == AppConstants.MaxZones)
            {
                continue;
            }
            int[] given = zone.KeyIds ?? zone.KeyIndices ?? Array.Empty<int>();
            int[] keys = (zone.KeyIds is null ? given.Select(AnsiKeyId) : given)
                .Where(static id => id is >= 0 and <= byte.MaxValue).Distinct().ToArray();
            zone.KeyIndices = null;
            if (keys.Length == 0)
            {
                continue;
            }
            changed |= keys.Length != given.Length;
            if (zone.Effect == EffectChoice.CpuTemp) // nothing measures it
            {
                zone.Effect = EffectChoice.Rainbow;
                changed = true;
            }
            zone.KeyIds = keys;
            zone.ColorHex = Fix(zone.ColorHex, IsColor(zone.ColorHex), "FFFFFF", ref changed);
            zones.Add(zone);
        }
        changed |= Zones is null || zones.Count != Zones.Count;
        Zones = zones;
        return changed;
    }

    private static int AnsiKeyId(int index)
        => (uint)index < (uint)ScopeIILayout.Profile.LedCount ? ScopeIILayout.ByIndex(index).KeyId : -1;

    private static T Fix<T>(T value, bool valid, T fallback, ref bool changed)
    {
        changed |= !valid;
        return valid ? value : fallback;
    }

    private static double Clamp(double value, double min, double max, double fallback, ref bool changed)
    {
        double result = double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        changed |= !result.Equals(value);
        return result;
    }

    private static double[] Thresholds(double[]? values, double max, double[] fallback, ref bool changed)
    {
        if (values is not { Length: 3 })
        {
            changed = true;
            return fallback;
        }
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = Clamp(values[i], 0, max, fallback[i], ref changed);
        }
        return values;
    }

    private static bool IsColor(string? hex)
        => hex?.Trim().TrimStart('#') is { Length: 6 } digits && digits.All(char.IsAsciiHexDigit);
}

/// <summary>Serializable form of a <see cref="Zone"/>.</summary>
internal sealed class ZoneSetting
{
    /// <summary>Device key ids.</summary>
    public int[]? KeyIds { get; set; }

    /// <summary>The older form, by LED index of the ANSI profile: read, never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? KeyIndices { get; set; }

    [JsonConverter(typeof(ZoneEffectConverter))]
    public EffectChoice Effect { get; set; } = EffectChoice.Solid;

    public string ColorHex { get; set; } = "FFFFFF";

    [JsonConverter(typeof(TolerantEnumConverter<AudioZoneMode>))]
    public AudioZoneMode AudioMode { get; set; } = AudioZoneMode.Spectrum;
}

// Source-generated, reflection-free JSON (CLAUDE.md rule 5).
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJsonContext : JsonSerializerContext
{
}
