namespace RSS_II_RGB.Windows;

/// <summary>
/// Centralised magic values for the Windows platform project (CLAUDE.md rule 7).
/// Native DLL names, device identifiers, and Win32 flags — the only place these live.
/// </summary>
internal static class WindowsConstants
{
    // ----- Native libraries -----
    public const string Hid = "hid.dll";
    public const string SetupApi = "setupapi.dll";
    public const string User32 = "user32.dll";
    public const string Kernel32 = "kernel32.dll";

    // ----- Target devices -----
    // Scope II RX is hardware-verified. Scope II (NX switches) shares the layouts and the Direct protocol
    // (vendor/openrgb routes both through one code path), so it is supported but untested on hardware.
    public const ushort AsusVendorId = 0x0B05;
    public static IReadOnlyList<(ushort Id, string Model)> Products { get; } = [(0x1AB5, "Scope II RX"), (0x1AB3, "Scope II")];
    public const ushort ControlUsagePage = 0xFF00;
    public const ushort ControlUsage = 0x0001;

    // The vendor control collection appears as interface 1 in the device path, e.g.
    // \\?\hid#vid_0b05&pid_1ab5&mi_01&col02#...
    public const string ControlInterfaceToken = "mi_01";

    // A device that does not answer or take data in this time is given up.
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(1);

    // CreateProcess errors that mean there is no such program.
    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_PATH_NOT_FOUND = 3;

    // What is kept of a one-shot helper's output, characters.
    public const int HelperOutputLimit = 64 * 1024;

    // Exit codes of the .NET host when the runtime an app needs is not installed.
    public const int HOST_LIBRARY_MISSING = unchecked((int)0x80008083);
    public const int HOST_FRAMEWORK_MISSING = unchecked((int)0x80008096);

    // CreateFile errors that mean the keyboard is there and somebody else has it.
    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_SHARING_VIOLATION = 32;

    // Logs: %LOCALAPPDATA%\RSS_II_RGB\Logs\<component>\rss[.N].log
    public const string LogFolder = "Logs";
    public const string LogBaseName = "rss";
    public const string LogExtension = ".log";
    public const long LogMaxBytes = 8 * 1024 * 1024;
    public const int LogRotateRetryFraction = 128; // a failed rotation is tried again after this part of the size

    // Auto-start. Explorer keeps beside it which entries the user turned off: the lowest bit of the first byte.
    public const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    public const string RunApprovalKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    // What WTSGetActiveConsoleSessionId answers while the console changes hands.
    public const uint NoConsoleSession = 0xFFFFFFFF;

    // How often the hook thread looks whether its hook still lives, and how much newer than the hook's last event the
    // last input has to be for doubt.
    public const uint HookCheckMs = 5000;
    public const long HookDoubtMs = 500;

    // How long a stop waits for the keyboard hook thread to end.
    public static readonly TimeSpan HookStopTimeout = TimeSpan.FromSeconds(2);
}
