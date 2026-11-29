namespace RSS_II_RGB.Core.Startup;

/// <summary>
/// Manages whether the app launches automatically when the user logs in
/// (CLAUDE.md rule 4 — the registry/OS call lives behind this interface, the
/// Windows project implements it). When enabled, the app is registered to start
/// minimised to the tray.
/// </summary>
public interface IStartupManager
{
    /// <summary>True on platforms where auto-start is available.</summary>
    bool IsSupported { get; }

    /// <summary>True if this copy of the app starts with the OS.</summary>
    bool IsEnabled();

    /// <summary>Point a registration whose program is gone at this copy: the app's folder was moved.</summary>
    void Repair();

    /// <summary>Register or unregister auto-start. Best effort; re-query with <see cref="IsEnabled"/>.</summary>
    void SetEnabled(bool enabled);
}
