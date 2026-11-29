using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Device;

/// <summary>Firmware identity read back from the keyboard.</summary>
public readonly record struct DeviceInfo(string FirmwareVersion, int LayoutId);

/// <summary>A firmware (hardware) lighting mode — runs on after the app closes.</summary>
public enum HardwareEffectKind : byte
{
    Static = 0x00,
    Breathing = 0x01,
    ColorCycle = 0x02,
}

/// <summary>Parameters for a firmware effect. Speed: 255 (slow)..0 (fast). Brightness: 0..100.</summary>
public readonly record struct HardwareEffect(HardwareEffectKind Kind, Rgb Color, byte Speed = 30, byte Brightness = 100);

/// <summary>
/// A connected keyboard we can drive. The single platform seam for LED output
/// (CLAUDE.md rule 4) — the only implementation lives in the Windows project.
/// </summary>
public interface IKeyboardDevice : IAsyncDisposable
{
    /// <summary>The connected keyboard's layout profile (geometry + key map).</summary>
    KeyboardProfile Profile { get; }

    /// <summary>What the keyboard reported when it was opened.</summary>
    DeviceInfo Info { get; }

    /// <summary>
    /// Stream one software-rendered frame. Throws when the device is gone or takes no data in time.
    /// </summary>
    Task WriteFrameAsync(LedFrame frame, CancellationToken ct = default);

    /// <summary>Switch the keyboard to a self-running firmware effect; not written to its flash.</summary>
    Task ApplyHardwareEffectAsync(HardwareEffect effect, CancellationToken ct = default);
}

/// <summary>Finds and opens the target keyboard.</summary>
public interface IKeyboardDeviceFactory
{
    /// <summary>
    /// Locate the Scope II control interface and open it, or null if there is none. Throws
    /// <see cref="KeyboardInUseException"/> when it is there but taken.
    /// </summary>
    Task<IKeyboardDevice?> FindAsync(CancellationToken ct = default);
}
