using System.Globalization;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.App;

/// <summary>How an Audio zone renders.</summary>
internal enum AudioZoneMode
{
    Spectrum,     // per-column frequency spectrum
    SolidColor,   // whole zone brightness = volume, fixed colour
    SolidRainbow, // whole zone brightness = volume, cycling rainbow
}

/// <summary>
/// A user-defined group of keys with its own effect — the Synapse-style override
/// layered on top of the global effect. Keys are named by device key id, which is the same on every profile.
/// </summary>
internal sealed record Zone(
    IReadOnlyList<byte> KeyIds,
    EffectChoice Effect,
    Rgb Color,
    AudioZoneMode AudioMode = AudioZoneMode.Spectrum);

/// <summary>Conversions between the live <see cref="Zone"/> and its persisted form.</summary>
internal static class ZoneMapping
{
    public static Zone ToZone(ZoneSetting setting)
        => new(Array.ConvertAll(setting.KeyIds ?? Array.Empty<int>(), static id => (byte)id), setting.Effect, ParseRgb(setting.ColorHex), setting.AudioMode);

    public static ZoneSetting ToSetting(Zone zone) => new()
    {
        KeyIds = zone.KeyIds.Select(static id => (int)id).ToArray(),
        Effect = zone.Effect,
        ColorHex = $"{zone.Color.R:X2}{zone.Color.G:X2}{zone.Color.B:X2}",
        AudioMode = zone.AudioMode,
    };

    public static Rgb ParseRgb(string? hex)
    {
        hex = (hex ?? "").Trim().TrimStart('#');
        if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            return new Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        return Rgb.White;
    }
}
