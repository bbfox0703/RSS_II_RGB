namespace RSS_II_RGB.Core;

/// <summary>
/// Centralised magic values for the Core project (CLAUDE.md rule 7).
/// Protocol bytes, frame geometry, and timing. Nothing platform-specific lives here.
/// </summary>
public static class CoreConstants
{
    // ----- Grid of the keyboard family -----
    public const int MatrixRows = 6;
    public const int MatrixCols = 24;

    // A key id is one byte, so no keyboard has more LEDs than this.
    public const int MaxLedCount = 256;

    // ----- Direct HID protocol -----
    // Ported from vendor/openrgb AsusAuraTUFKeyboardController.cpp (UpdateLeds).
    public const int ReportLength = 65;     // 1 report-id byte + 64 payload
    public const int LedsPerPacket = 15;    // 5-byte header, then 4 bytes/LED
    public const byte DirectHeaderHi = 0xC0;
    public const byte DirectHeaderLo = 0x81;

    // Other commands (vendor/openrgb AsusAuraTUFKeyboardController.cpp):
    public const byte CmdQuery = 0x12;  // 12 00 -> firmware version, 12 12 -> layout id
    public const byte QueryVersion = 0x00;
    public const byte QueryLayout = 0x12;
    public const byte CmdEffect = 0x51;  // 51 2C ... -> hardware effect
    public const byte EffectArg = 0x2C;
    public const byte EffectColorModeSpecific = 0x10; // breathing with a fixed colour
    public const byte EffectPerLedFlag = 0x02;

    // ----- Audio analysis (shared by SensorsHost AudioProvider and the audio layers) -----
    public const int AudioBandCount = 24;    // logarithmic FFT bands (one per keyboard column)
    public const double AudioMinHz = 30;     // low edge — sub-bass below this is ignored
    public const double AudioMaxHz = 16000;  // high edge — treble cap
    // Three-region split for the "bars" audio layout.
    public const double AudioBassMaxHz = 250;  // bass:   AudioMinHz..250 Hz
    public const double AudioMidMaxHz = 2000;  // mid:    250..2000 Hz   (treble: 2000..AudioMaxHz)

    // ----- Render loop -----
    public const int DefaultTargetFps = 40; // device sustains ~42 FPS

    // Windows repeats a held key after 1 s at the latest, and then at least every 400 ms. A longer gap between two
    // key-downs means the key-up between them was lost.
    public const long MaxKeyRepeatGapMs = 1100;

    // ----- GIF import -----
    public const int MaxGifSide = 4096;                 // of the canvas, pixels
    public const int GifPreviewSide = 1024;             // of the preview handed to the app
    public const long MaxAnimBytes = 64 * 1024 * 1024;  // of a .kbanim the app loads

    // ----- Files -----
    public const string AppFolderName = "RSS_II_RGB"; // below the user's local application data

    // ----- Logging -----
    // One folder under Logs\ per process.
    public const string LogComponentApp = "App";
    public const string LogComponentSensorsHost = "SensorsHost";

    // ----- IPC -----
    // The app makes a named pipe with this prefix and a random rest, and passes its name to the SensorsHost helper.
    public const string SensorPipePrefix = "RSS_II_RGB.sensors.";
    public const int SensorProtocolVersion = 1;
    public const int MaxSensorLineBytes = 8192;
    public const int MaxAudioBands = 256;

    // How long a sensor value is shown without being renewed. Metrics come once a second, audio about 30 times.
    public const long MetricLifetimeMs = 3000;
    public const long AudioLifetimeMs = 500;
}
