namespace RSS_II_RGB.App;

/// <summary>Centralised magic values for the App project (CLAUDE.md rule 8).</summary>
internal static class AppConstants
{
    public const string AppFolderName = "RSS_II_RGB";                          // %LOCALAPPDATA%\RSS_II_RGB
    // Per-user single instance (no "Global\\" — one instance per logon session).
    public const string SingleInstanceMutexName = "RSS_II_RGB_SingleInstance_5b6c1f2a";
    // A second launch signals this event so the running instance surfaces from the tray.
    public const string ShowWindowEventName = "RSS_II_RGB_ShowWindow_5b6c1f2a";
    public const string AppTitle = "Strix Scope II RGB";

    // %LOCALAPPDATA%\RSS_II_RGB\settings.json; an unreadable one is kept as <name><infix><timestamp>.
    public const string SettingsFileName = "settings.json";
    public const string TempFileSuffix = ".tmp";
    public const string CorruptFileInfix = ".corrupt-";
    public static readonly TimeSpan SettingsSaveDelay = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan SettingsRetryDelay = TimeSpan.FromMilliseconds(200);

    // The helper's program, relative to the app's folder (the csproj copies it there).
    public const string SensorsHostPath = @"sensorshost\RSS_II_RGB.SensorsHost.exe";

    // GIF import: the helper, the folder and file below %LOCALAPPDATA%\RSS_II_RGB, and the helper's time limit.
    public const string GifBakeHostPath = @"gifbakehost\RSS_II_RGB.GifBakeHost.exe";
    public const string AnimsFolder = "anims";
    public const string AnimFileName = "current.kbanim";
    public static readonly TimeSpan GifTimeout = TimeSpan.FromSeconds(60);

    // Every zone takes a z-order slot, and the zone bands in KeyboardController hold a bounded number of them.
    public const int MaxZones = 256;

    // Auto-start: the HKCU\...\Run value name, and the argument that makes a
    // launch come up hidden in the tray (used by the auto-start registration).
    public const string StartupRegistryValueName = "RSS_II_RGB";
    public const string StartMinimizedArg = "--minimized";

    // How long exit waits for cleanup. Windows ends a process that takes about 5 s to answer a session end.
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);
}
