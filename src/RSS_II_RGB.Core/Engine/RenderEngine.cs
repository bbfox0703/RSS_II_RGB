using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Effects;
using RSS_II_RGB.Core.Input;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Engine;

/// <summary>
/// The software render loop. On a background task it drains key events, composites
/// the layer stack into a frame, and streams it to the device — paced to a target
/// FPS (the device write is the real throttle). Key events arrive lock-free from
/// the hook thread. The device belongs to the caller, who disposes it after the run has ended.
/// </summary>
public sealed class RenderEngine
{
    private readonly IKeyboardDevice _device;
    private readonly Compositor _compositor;
    private readonly ILogSink _log;
    private readonly KeyboardProfile _profile;
    private readonly int _targetFps;

    private readonly LedFrame _frame;
    private readonly ConcurrentQueue<KeyEvent> _keyQueue = new();
    private readonly List<KeyHit> _hits = new();
    private readonly FailureLog _failures;

    // Per LED, when the last key-down of a held key came (ms); NotHeld when it is up. Drops OS auto-repeat.
    private readonly long[] _lastDownMs;
    private const long NotHeld = long.MinValue;

    // Set from any thread; taken by the engine thread.
    private IReadOnlyList<IEffectLayer>? _pendingLayers;

    public RenderEngine(IKeyboardDevice device, Compositor compositor, ILogSink log,
                        KeyboardProfile profile, int targetFps = CoreConstants.DefaultTargetFps)
    {
        if (compositor.LedCount != profile.LedCount)
        {
            throw new ArgumentException(
                $"The compositor has {compositor.LedCount} LEDs, the profile {profile.LedCount}.", nameof(compositor));
        }

        _device = device;
        _compositor = compositor;
        _log = log;
        _profile = profile;
        _frame = new LedFrame(profile.LedCount);
        _lastDownMs = new long[profile.LedCount];
        Array.Fill(_lastDownMs, NotHeld);
        _failures = new FailureLog(log);
        _compositor.LayerFaulted = (layer, ex) =>
            _failures.Report(LogLevel.Error, $"Layer '{layer.Id}' failed and is left out of the frame.", ex);
        _targetFps = Math.Clamp(targetFps, 1, 240);
    }

    public Compositor Compositor => _compositor;

    /// <summary>Frames streamed so far (diagnostics / FPS checks).</summary>
    public long FramesRendered { get; private set; }

    /// <summary>Thread-safe; called from the hook thread.</summary>
    public void EnqueueKeyEvent(in KeyEvent keyEvent) => _keyQueue.Enqueue(keyEvent);

    /// <summary>
    /// Atomically swap the active effect stack. Thread-safe: the UI thread sets
    /// the pending list; the engine thread installs it at the next tick, so the
    /// compositor is only ever mutated on the engine thread.
    /// </summary>
    public void SetEffectLayers(IReadOnlyList<IEffectLayer> layers) => Volatile.Write(ref _pendingLayers, layers);

    public async Task RunAsync(CancellationToken ct)
    {
        var period = TimeSpan.FromSeconds(1.0 / _targetFps);
        var clock = Stopwatch.StartNew();
        TimeSpan previous = TimeSpan.Zero;

        _log.Log(LogLevel.Info, $"Render loop started ({_targetFps} FPS target).");

        while (!ct.IsCancellationRequested)
        {
            TimeSpan now = clock.Elapsed;
            TimeSpan delta = now - previous;
            previous = now;

            try
            {
                ApplyPendingLayers();
                DrainKeyEvents(now);

                var ctx = new EffectContext(now, delta, CollectionsMarshal.AsSpan(_hits), _profile);
                _compositor.Compose(_frame, ctx);
            }
            catch (Exception ex)
            {
                // The end of this loop means a lost device, and a drawing error is not one: show the last frame.
                _failures.Report(LogLevel.Error, "Composing a frame failed.", ex);
            }

            try
            {
                await _device.WriteFrameAsync(_frame, ct).ConfigureAwait(false);
                FramesRendered++;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // A failed write means the device is gone (unplugged). Log once and
                // stop the loop; the controller treats the engine exit as a lost
                // device and re-enters its detect/reconnect poll.
                _log.Log(LogLevel.Warning, "Keyboard write failed — device likely disconnected.", ex);
                break;
            }

            TimeSpan spent = clock.Elapsed - now;
            if (spent < period)
            {
                try
                {
                    await Task.Delay(period - spent, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _log.Log(LogLevel.Info, $"Render loop stopped after {FramesRendered} frames.");
    }

    private void ApplyPendingLayers()
    {
        // One exchange: a stack set between a read and a separate clear would be lost.
        IReadOnlyList<IEffectLayer>? pending = Interlocked.Exchange(ref _pendingLayers, null);
        if (pending is null)
        {
            return;
        }

        foreach (IEffectLayer layer in pending)
        {
            if (layer is IStatefulLayer stateful)
            {
                AdoptState(stateful);
            }
        }

        _compositor.Clear();
        foreach (IEffectLayer layer in pending)
        {
            _compositor.Add(layer);
        }
    }

    private void AdoptState(IStatefulLayer layer)
    {
        foreach (IEffectLayer previous in _compositor.Layers)
        {
            if (previous.Id == layer.Id && previous.GetType() == layer.GetType() && !ReferenceEquals(previous, layer))
            {
                layer.AdoptState(previous);
                return;
            }
        }
    }

    private void DrainKeyEvents(TimeSpan now)
    {
        _hits.Clear();
        while (_keyQueue.TryDequeue(out KeyEvent ke))
        {
            if ((uint)ke.KeyIndex >= (uint)_lastDownMs.Length)
            {
                continue; // no LED for this key
            }

            if (ke.IsDown)
            {
                // The first press becomes a reactive hit; the OS sends repeated
                // key-downs while a key is held (auto-repeat / continuous input),
                // which we drop so a held key doesn't keep re-triggering the effect.
                long last = _lastDownMs[ke.KeyIndex];
                _lastDownMs[ke.KeyIndex] = ke.TimestampMs;
                if (last == NotHeld || ke.TimestampMs - last > CoreConstants.MaxKeyRepeatGapMs)
                {
                    _hits.Add(new KeyHit(ke.KeyIndex, now));
                }
            }
            else
            {
                _lastDownMs[ke.KeyIndex] = NotHeld; // released — the next press hits again
            }
        }
    }
}
