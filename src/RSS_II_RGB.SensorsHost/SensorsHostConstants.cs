namespace RSS_II_RGB.SensorsHost;

/// <summary>Centralised magic values of the helper (CLAUDE.md rule 7).</summary>
internal static class SensorsHostConstants
{
    // Exit codes; the app logs them.
    public const int ExitUsage = 2;
    public const int ExitNotConnected = 3;
    public const int ExitProtocol = 4;
    public const int ExitNoParent = 5;
    public const int ExitAudioHang = 6;

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DisposeTimeout = TimeSpan.FromMilliseconds(500);

    // About 30 a second, and the rate at which the system metrics change.
    public static readonly TimeSpan StreamPeriod = TimeSpan.FromMilliseconds(33);
    public static readonly TimeSpan MetricsPeriod = TimeSpan.FromSeconds(1);

    // Audio capture.
    public static readonly TimeSpan AudioTick = TimeSpan.FromMilliseconds(40);
    public static readonly TimeSpan AudioMinRetry = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan AudioMaxRetry = TimeSpan.FromSeconds(30);
    public const long AudioStableMs = 5000;       // a capture that lasts this long is not failing
    public const long AudioCheckMs = 1000;
    public const long AudioSilenceAfterMs = 150;  // no data for this long is silence
    public const long AudioNoDataMs = 3000;       // and for this long is suspicious, if the device plays
    public const float AudioMeterFloor = 0.0001f;
    public const long AudioHangMs = 20000;
    public const int AudioHangPolls = 90;         // that many polls in a row: the clock also runs while the PC sleeps

    // NVML. The library is loaded by full path, so one planted elsewhere is never found.
    public const string Nvml = "nvml.dll";
    public const string NvmlOldDriverFolder = @"NVIDIA Corporation\NVSMI"; // below Program Files
    public const int NvmlFailuresBeforeReinit = 5;
    public static readonly TimeSpan NvmlReinitInterval = TimeSpan.FromSeconds(30);

    public const string Kernel32 = "kernel32.dll";
}
