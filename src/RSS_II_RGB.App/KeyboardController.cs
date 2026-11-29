using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Effects.Layers;
using RSS_II_RGB.Core.Engine;
using RSS_II_RGB.Core.Input;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Core.Sensors;

namespace RSS_II_RGB.App;

/// <summary>
/// Owns the device, render engine, and keyboard hook. Composes the active layer
/// stack from a global effect plus zero or more per-zone overrides and streams it
/// to the engine.
/// </summary>
internal sealed class KeyboardController : IAsyncDisposable
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);
    // Left running when the app ends, so the keys do not stay at the last frame.
    private static readonly HardwareEffect ExitEffect = new(HardwareEffectKind.ColorCycle, Rgb.Black);
    private static readonly TimeSpan MaxRetryInterval = TimeSpan.FromSeconds(30);

    // A connection that lasted this long was a working one, so its loss is an unplug and not a failed connect.
    private static readonly TimeSpan StableConnection = TimeSpan.FromSeconds(10);

    private readonly ILogSink _log;
    private readonly FailureLog _failures;
    private readonly RetryBackoff _retry;
    private readonly SensorState _sensors;
    private readonly IKeyboardDeviceFactory _factory;
    private readonly Func<KeyboardProfile, IKeyboardHook> _createHook;
    private readonly IConsoleSession _session;
    private readonly TimeSpan _pollInterval;
    private IKeyboardDevice? _device;
    private IKeyboardHook? _hook; // under _hookGate
    private readonly SemaphoreSlim _hookGate = new(1, 1);
    private volatile RenderEngine? _engine;
    private CancellationTokenSource? _engineCts;
    private Task? _engineTask;
    private int _disposed;

    // The detect/reconnect lifecycle loop. Its task owns the device and engine fields above:
    // everything else asks it to stop through this token.
    private CancellationTokenSource? _lifecycleCts;
    private Task? _lifecycleTask;
    private volatile bool _connected;
    private volatile bool _inUse;
    private volatile bool _otherSession;

    // What the layers are built from. Changed and turned into layers under one lock, so a rebuild never sees half
    // of a change and never replaces the layers of a newer one.
    private readonly object _configGate = new();
    private ControllerConfig _config = new();
    private IReadOnlyList<Zone> _zones = Array.Empty<Zone>();
    private KeyboardProfile _profile = ScopeIILayout.Profile;
    private KbAnim? _gifAnim; // the imported GIF animation played by EffectChoice.Gif

    public KeyboardController(ILogSink log, SensorState sensors, IKeyboardDeviceFactory factory,
                              Func<KeyboardProfile, IKeyboardHook> createHook, IConsoleSession session,
                              TimeSpan? pollInterval = null)
    {
        _factory = factory;
        _createHook = createHook;
        _session = session;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _retry = new RetryBackoff(_pollInterval, MaxRetryInterval);
        _log = log;
        _failures = new FailureLog(log);
        _sensors = sensors;
    }

    public bool IsRunning { get; private set; }
    public string Model { get; private set; } = "";
    public string Firmware { get; private set; } = "";
    public int LayoutId { get; private set; } = -1;
    public IReadOnlyList<Zone> Zones => _zones;

    /// <summary>True while a keyboard is open and being driven.</summary>
    public bool IsConnected => _connected;

    /// <summary>True while a keyboard is there but another program holds it.</summary>
    public bool IsInUse => _inUse;

    /// <summary>True while another logon session is at the computer, whose app drives the keyboard.</summary>
    public bool IsOtherSession => _otherSession;

    /// <summary>Raised (on a background thread) whenever the connection state changes.</summary>
    public event Action? StateChanged;

    /// <summary>Raised by <see cref="SetZones"/>, on its thread.</summary>
    public event Action? ZonesChanged;

    /// <summary>The connected keyboard's layout profile (geometry + key map).</summary>
    public KeyboardProfile Profile => _profile;

    /// <summary>
    /// Begin the connection lifecycle: poll for the keyboard, drive it while present,
    /// and automatically reconnect after an unplug. Non-blocking; subscribe to
    /// <see cref="StateChanged"/> for connect/disconnect notifications.
    /// </summary>
    public void Start()
    {
        if (_lifecycleTask is not null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        IsRunning = true;
        _lifecycleCts = new CancellationTokenSource();
        CancellationToken ct = _lifecycleCts.Token;
        _lifecycleTask = Task.Run(() => SuperviseLifecycleAsync(ct));
    }

    // Nobody awaits the lifecycle task while the app runs, so a fault has to be logged and retried here.
    private async Task SuperviseLifecycleAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Exception? failure = null;
            try
            {
                await RunLifecycleAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            await TeardownConnectionAsync(leaving: ct.IsCancellationRequested).ConfigureAwait(false);
            _connected = false;
            if (failure is not null)
            {
                _log.Log(LogLevel.Error, "Keyboard lifecycle failed; restarting it.", failure);
                StateChanged?.Invoke();
                await DelaySafe(_pollInterval, ct).ConfigureAwait(false);
            }
        }
    }

    // Detect → drive → (on loss) tear down → wait → retry, until disposed.
    private async Task RunLifecycleAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool otherSession = !_session.IsActive;
            if (otherSession != _otherSession)
            {
                _otherSession = otherSession;
                _log.Log(LogLevel.Info, otherSession ? "Another session is at the computer; leaving the keyboard to it." : "This session is at the computer again.");
                StateChanged?.Invoke();
            }
            if (otherSession)
            {
                _retry.Reset();
                await DelaySafe(_pollInterval, ct).ConfigureAwait(false);
                continue;
            }

            IKeyboardDevice? device = null;
            bool inUse = false;
            try
            {
                device = await _factory.FindAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (KeyboardInUseException ex)
            {
                inUse = true;
                _failures.Report(LogLevel.Warning, "Another program holds the keyboard.", ex);
            }
            catch (Exception ex)
            {
                _failures.Report(LogLevel.Error, "Keyboard detection failed.", ex);
            }

            if (inUse != _inUse)
            {
                _inUse = inUse;
                StateChanged?.Invoke();
            }

            if (device is null)
            {
                _retry.Reset(); // the next keyboard to appear is a new one
                await DelaySafe(_pollInterval, ct).ConfigureAwait(false); // sleep, then re-detect
                continue;
            }

            long connectedAt = 0;
            try
            {
                _device = device;
                _profile = device.Profile;

                Model = device.Info.Model;
                Firmware = device.Info.FirmwareVersion;
                LayoutId = device.Info.LayoutId;

                // Linked, and made before the engine, so a stop at any point of the connect reaches the engine.
                _engineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                CancellationToken engineCt = _engineCts.Token;
                var engine = new RenderEngine(device, new Compositor(_profile.LedCount), _log, _profile);
                _engine = engine;
                // Before the run, so that its first frame is not the empty stack.
                lock (_configGate)
                {
                    Rebuild();
                }
                _engineTask = Task.Run(() => engine.RunAsync(engineCt));
                _ = LeaveWithSessionAsync(_engineCts);
                await UpdateHookAsync().ConfigureAwait(false);

                _connected = true;
                connectedAt = Environment.TickCount64;
                _log.Log(LogLevel.Info, $"Connected. {Model}, firmware {Firmware}, layout {LayoutId} ({_profile.Name}).");
                StateChanged?.Invoke();

                // The engine task completes when the device is lost (write failed) or
                // when we shut down — either way, fall through to tear down.
                await _engineTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _failures.Report(LogLevel.Error, "Keyboard connection failed.", ex);
            }

            await TeardownConnectionAsync(leaving: ct.IsCancellationRequested || !_session.IsActive).ConfigureAwait(false);

            if (ct.IsCancellationRequested)
            {
                break;
            }

            bool wasConnected = _connected;
            _connected = false;
            Model = "";
            Firmware = "";
            LayoutId = -1;
            if (wasConnected)
            {
                if (_session.IsActive)
                {
                    _log.Log(LogLevel.Warning, "Keyboard disconnected — searching…");
                }
                StateChanged?.Invoke();
                if (Environment.TickCount64 - connectedAt >= StableConnection.TotalMilliseconds)
                {
                    _failures.Reset();
                    _retry.Reset();
                }
            }

            await DelaySafe(_retry.Next(), ct).ConfigureAwait(false);
        }
    }

    // Ends the connection when another session comes to the computer.
    private async Task LeaveWithSessionAsync(CancellationTokenSource connection)
    {
        try
        {
            CancellationToken ct = connection.Token;
            while (_session.IsActive)
            {
                await Task.Delay(_pollInterval, ct).ConfigureAwait(false);
            }
            connection.Cancel();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The connection has ended.
        }
    }

    // Stop and release the current engine/hook/device (safe to call repeatedly; lifecycle task only).
    private async Task TeardownConnectionAsync(bool leaving)
    {
        _engineCts?.Cancel();
        if (_engineTask is not null)
        {
            try { await _engineTask.ConfigureAwait(false); } catch { /* stopping */ }
            _engineTask = null;
        }
        _engineCts?.Dispose();
        _engineCts = null;
        _engine = null;

        await UpdateHookAsync().ConfigureAwait(false);

        if (_device is not null)
        {
            if (leaving)
            {
                try { await _device.ApplyHardwareEffectAsync(ExitEffect).ConfigureAwait(false); }
                catch (Exception ex) { _log.Log(LogLevel.Warning, "Could not leave a firmware effect on the keyboard.", ex); }
            }
            try { await _device.DisposeAsync().ConfigureAwait(false); } catch { /* stopping */ }
            _device = null;
        }
    }

    // Brings the hook in line with what is wanted: it listens while a keyboard is driven and something reacts to keys,
    // and at no other time. Call after any change of that; never throws.
    private async Task UpdateHookAsync()
    {
        await _hookGate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool wanted;
            lock (_configGate)
            {
                wanted = _engine is not null && _config.EnableReactive;
            }

            if (wanted && _hook is null)
            {
                IKeyboardHook hook = _createHook(_profile);
                hook.KeyChanged += OnKey;
                try
                {
                    await hook.StartAsync().ConfigureAwait(false);
                    _hook = hook;
                    _log.Log(LogLevel.Info, "Keyboard hook installed.");
                }
                catch (Exception ex)
                {
                    // The keyboard stays lit; keys do not react.
                    hook.KeyChanged -= OnKey;
                    _failures.Report(LogLevel.Warning, "The keyboard hook could not be installed; key effects do not react.", ex);
                    await hook.DisposeAsync().ConfigureAwait(false);
                }
            }
            else if (!wanted && _hook is not null)
            {
                IKeyboardHook hook = _hook;
                _hook = null;
                hook.KeyChanged -= OnKey;
                await hook.DisposeAsync().ConfigureAwait(false);
                _log.Log(LogLevel.Info, "Keyboard hook removed.");
            }
        }
        catch (Exception ex)
        {
            _log.Log(LogLevel.Warning, "Keyboard hook did not stop cleanly.", ex);
        }
        finally
        {
            _hookGate.Release();
        }
    }

    private static async Task DelaySafe(TimeSpan delay, CancellationToken ct)
    {
        try { await Task.Delay(delay, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>Set the base effect and the overlays.</summary>
    public void Apply(ControllerConfig config)
    {
        lock (_configGate)
        {
            if (config == _config)
            {
                return;
            }
            _config = config;
            Rebuild();
        }
        _ = UpdateHookAsync();
    }

    /// <summary>Replace the per-zone overrides layered on top of the global effect.</summary>
    public void SetZones(IReadOnlyList<Zone> zones)
    {
        lock (_configGate)
        {
            _zones = zones;
            Rebuild();
        }
        ZonesChanged?.Invoke();
    }

    /// <summary>Set (or clear) the baked GIF animation played by <see cref="EffectChoice.Gif"/>.</summary>
    public void SetGifAnimation(KbAnim? anim)
    {
        lock (_configGate)
        {
            _gifAnim = anim;
            Rebuild();
        }
    }

    // Fixed z-order bands for the display priority stack (higher = more on top).
    // The zone bands are far enough apart for AppConstants.MaxZones zones.
    private const int ZBase = 0;           // Layer 0: main-UI base effect (every key)
    private const int ZBrightness = 250;   // Layer 0.5: base brightness (Multiply) — dims the base only
    private const int ZStarlight = 500;    // Layer 0.7: Starlight overlay — above base, below other overlays
    private const int ZAudio = 1_000;      // Layer 1: global Audio overlay
    private const int ZZoneOther = 10_000; // Layer 2: non-audio zones
    private const int ZZoneAudio = 20_000; // Layer 3: audio zones
    private const int ZReactive = 30_000;  // Layer 4: global Reactive overlay
    private const int ZMetrics = 500_000;  // Layer 5: system-metric bars (top)

    // Call under _configGate.
    private void Rebuild()
    {
        // Snapshot the engine: the lifecycle thread may swap or clear it on reconnect.
        RenderEngine? engine = _engine;
        if (engine is null)
        {
            return;
        }

        try
        {
            engine.SetEffectLayers(BuildLayers());
        }
        catch (Exception ex)
        {
            // The engine keeps its current layers: a bad layer must not end the connection or the UI callback.
            _log.Log(LogLevel.Error, "Could not build the effect layers.", ex);
        }
    }

    private List<IEffectLayer> BuildLayers()
    {
        ControllerConfig config = _config;
        var layers = new List<IEffectLayer>();

        // Layer 0 — base effect from the main UI, covering every key.
        AddEffectLayers(layers, "global", config.GlobalEffect, config.GlobalColor, KeyMask.All, baseZ: ZBase);

        // Layer 0.5 — base brightness: a Multiply layer that dims the base effect only.
        // It sits below the Starlight overlay and every other overlay, so dimming the
        // base never dims the stars/audio/metrics layered on top.
        if (config.Brightness < 0.999)
        {
            byte b = (byte)Math.Clamp(config.Brightness * 255.0, 0, 255);
            layers.Add(new SolidLayer("base-brightness", new Rgb(b, b, b), KeyMask.All,
                                      zOrder: ZBrightness, blend: BlendMode.Multiply));
        }

        // Layer 0.7 — Starlight overlay. Alpha-blended, so each star fades in from the
        // (possibly dimmed) base and back into it — the "dim base + twinkling stars"
        // look for a dark room.
        if (config.EnableStarlight)
        {
            layers.Add(new StarlightLayer("starlight-overlay", KeyMask.All,
                                          zOrder: ZStarlight, blend: BlendMode.Alpha));
        }

        // Layer 1 — global Audio overlay. Over-blended, so silent frames are transparent
        // and the base effect shows through. Spectrum and bars are mutually exclusive.
        if (config.EnableAudio)
        {
            if (config.AudioLayout == AudioLayoutChoice.Bars)
            {
                layers.Add(new AudioBarsLayer("audio", _sensors,
                                              AudioBarRows.BassRow(_profile),
                                              AudioBarRows.MidRow(_profile),
                                              AudioBarRows.TrebleRow(_profile),
                                              bassMultiplier: config.AudioBarsBassMultiplier,
                                              midMultiplier: config.AudioBarsMidMultiplier,
                                              trebleMultiplier: config.AudioBarsTrebleMultiplier,
                                              zOrder: ZAudio, blend: BlendMode.Over));
            }
            else
            {
                layers.Add(new AudioReactiveLayer("audio", _sensors, KeyMask.All,
                                                  sensitivity: _config.AudioSensitivity, zOrder: ZAudio,
                                                  blend: BlendMode.Over));
            }
        }

        // Layers 2 & 3 — zone overrides. Non-audio zones sit below all audio zones,
        // so a zone spectrum always wins over a static zone on overlapping keys.
        int zOther = ZZoneOther;
        int zAudio = ZZoneAudio;
        foreach (Zone zone in _zones)
        {
            int[] indices = zone.KeyIds.Select(id => _profile.IndexForKeyId(id)).Where(i => i >= 0).ToArray();
            if (indices.Length == 0)
            {
                continue;
            }
            KeyMask mask = KeyMask.FromIndices(indices);
            bool isAudioZone = zone.Effect == EffectChoice.Audio;
            int baseZ = isAudioZone ? zAudio : zOther;
            AddEffectLayers(layers, $"zone-{baseZ}", zone.Effect, zone.Color, mask, baseZ, zone.AudioMode);
            if (isAudioZone) { zAudio += 10; } else { zOther += 10; }
        }

        // Layer 4 — global Reactive overlay (keypress flare + ripple). Additive
        // overlays only touch pressed keys, so everything below shows through when idle.
        if (config.EnableReactive)
        {
            layers.Add(new KeypressFadeLayer("reactive-fade", Rgb.White, fadeSeconds: 0.6, zOrder: ZReactive));
            layers.Add(new RippleLayer("reactive-ripple", new Rgb(0, 180, 255), speedGridPerSec: 14,
                                       width: 0.65, fadeSeconds: 0.8, zOrder: ZReactive + 10));
        }

        // Layer 5 — system-metric bars on top of every effect and zone.
        if (config.ShowMetrics)
        {
            layers.Add(new MetricOverlayLayer("metrics", _sensors, MetricLayouts.Build(config.MetricLayout, _profile),
                                              config.PercentThresholds.ToArray(), config.TempThresholds.ToArray(), zOrder: ZMetrics));
        }

        return layers;
    }

    // Maps a base/zone effect choice to its layer(s), masked to the given keys.
    // Reactive and the global Audio overlay are composed directly in Rebuild, not here.
    private void AddEffectLayers(List<IEffectLayer> layers, string id, EffectChoice effect,
                                 Rgb color, KeyMask mask, int baseZ,
                                 AudioZoneMode audioMode = AudioZoneMode.Spectrum)
    {
        switch (effect)
        {
            case EffectChoice.Off:
                layers.Add(new SolidLayer(id, Rgb.Black, mask, baseZ));
                break;
            case EffectChoice.Solid:
                layers.Add(new SolidLayer(id, color, mask, baseZ));
                break;
            case EffectChoice.Breathing:
                layers.Add(new BreathingLayer(id, color, mask, zOrder: baseZ));
                break;
            case EffectChoice.Rainbow:
                layers.Add(new RainbowLayer(id, mask, zOrder: baseZ));
                break;
            case EffectChoice.Wave:
                layers.Add(new WaveLayer(id, mask, zOrder: baseZ));
                break;
            case EffectChoice.Starlight:
                layers.Add(new StarlightLayer(id, mask, zOrder: baseZ));
                break;
            case EffectChoice.GpuTemp:
                layers.Add(new TempIndicatorLayer(id, _sensors, mask, zOrder: baseZ));
                break;
            case EffectChoice.Gif:
                // Play the imported animation; show nothing until one is imported.
                if (_gifAnim is not null)
                {
                    layers.Add(new GifLayer(id, _gifAnim, mask, baseZ));
                }
                else
                {
                    layers.Add(new SolidLayer(id, Rgb.Black, mask, baseZ));
                }
                break;
            case EffectChoice.Audio:
                switch (audioMode)
                {
                    case AudioZoneMode.SolidColor:
                        layers.Add(new AudioVolumeLayer(id, _sensors, mask, color, rainbow: false,
                                                        sensitivity: _config.AudioSensitivity, zOrder: baseZ));
                        break;
                    case AudioZoneMode.SolidRainbow:
                        layers.Add(new AudioVolumeLayer(id, _sensors, mask, Rgb.White, rainbow: true,
                                                        sensitivity: _config.AudioSensitivity, zOrder: baseZ));
                        break;
                    default:
                        layers.Add(new AudioReactiveLayer(id, _sensors, mask, sensitivity: _config.AudioSensitivity, zOrder: baseZ));
                        break;
                }
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        IsRunning = false;

        _lifecycleCts?.Cancel();
        if (_lifecycleTask is not null)
        {
            try { await _lifecycleTask.ConfigureAwait(false); }
            catch (Exception ex) { _log.Log(LogLevel.Error, "Keyboard lifecycle ended with an error.", ex); }
        }
        _lifecycleCts?.Dispose();
    }

    private void OnKey(KeyEvent keyEvent) => _engine?.EnqueueKeyEvent(keyEvent);
}
