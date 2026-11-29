using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Audio;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.SensorsHost;

/// <summary>
/// Captures system output (WASAPI loopback — no admin needed) and turns it into frequency-band levels with an
/// <see cref="AudioAnalyzer"/>. The levels fade when nothing is playing, whether the source sends silence or nothing.
///
/// The capture self-heals across idle/sleep, default-device changes, and USB sound cards whose power is toggled. No
/// single signal of that is reliable, so any of these asks for a rebuild: the capture stops; Windows reports a change
/// of the default device or of the bound one (a USB DAC that was powered down and up leaves a capture that neither
/// errors nor receives data); a periodic check finds another default device, or a device that plays while no data
/// comes.
///
/// One worker thread owns every COM object. A driver can hang a call for good; <see cref="Poll"/> then ends the
/// process, and the app starts a new helper.
/// </summary>
internal sealed class AudioProvider : ISensorProvider
{
    private readonly FailureLog _failures;
    private readonly Thread _worker;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _gate = new(); // guards _analyzer, _lastDataTick
    private AudioAnalyzer? _analyzer;
    private float[] _mono = Array.Empty<float>(); // capture thread only
    private long _lastDataTick;
    private long _realDataTick; // when the capture last delivered anything, or was made
    private long _heartbeat = Environment.TickCount64;
    private int _overduePolls;
    private volatile bool _disposed;

    // Raised by any thread that wants a rebuild. A capture is good while this still is what it was when the capture
    // was made, so a request that comes during a rebuild is not lost.
    private int _restartRequests;

    // Worker thread only.
    private readonly RetryBackoff _retry = new(SensorsHostConstants.AudioMinRetry, SensorsHostConstants.AudioMaxRetry);
    private MMDeviceEnumerator? _enumerator;
    private DeviceNotificationClient? _notifications;
    private WasapiLoopbackCapture? _capture;
    private MMDevice? _device;
    private SampleFormat _format;
    private int _captureRequest;
    private long _captureStarted;
    private long _nextAttempt;
    private long _nextCheck;
    private int _soundWithoutData; // checks in a row
    private volatile string? _boundDeviceId;

    public AudioProvider(ILogSink log)
    {
        _failures = new FailureLog(log);
        _worker = new Thread(Work) { IsBackground = true, Name = "rss-audio" };
    }

    public void Start() => _worker.Start();

    public IEnumerable<SensorSample> Poll()
    {
        long now = Environment.TickCount64;
        bool overdue = now - Volatile.Read(ref _heartbeat) > SensorsHostConstants.AudioHangMs;
        _overduePolls = overdue ? _overduePolls + 1 : 0;
        if (_overduePolls >= SensorsHostConstants.AudioHangPolls)
        {
            _failures.Report(LogLevel.Error, "The audio system does not answer; the helper ends to be started again.");
            Environment.Exit(SensorsHostConstants.ExitAudioHang);
        }

        double[] levels;
        lock (_gate)
        {
            levels = _analyzer is null ? Array.Empty<double>() : _analyzer.Levels.ToArray();
        }
        yield return new SensorSample(SensorKind.AudioBands, levels, now);
    }

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        if (_worker.IsAlive)
        {
            _worker.Join();
        }
    }

    // Safe from any thread: no COM and no wait, so a COM callback cannot deadlock.
    private void RequestRestart()
    {
        Interlocked.Increment(ref _restartRequests);
        _wake.Set();
    }

    private void Work()
    {
        while (!_disposed)
        {
            Volatile.Write(ref _heartbeat, Environment.TickCount64);
            try
            {
                Tend();
            }
            catch (Exception ex)
            {
                _failures.Report(LogLevel.Warning, "Tending the audio capture failed.", ex);
                RequestRestart();
            }
            _wake.WaitOne(SensorsHostConstants.AudioTick);
        }

        Release();
        if (_enumerator is not null && _notifications is not null)
        {
            Ignore(() => _enumerator.UnregisterEndpointNotificationCallback(_notifications));
        }
        Ignore(() => _enumerator?.Dispose());
    }

    private void Tend()
    {
        long now = Environment.TickCount64;
        if (_capture is null || _captureRequest != Volatile.Read(ref _restartRequests))
        {
            if (now >= _nextAttempt)
            {
                Rebuild(now);
            }
            FadeWithoutData(now);
            return;
        }

        if (now - _captureStarted >= SensorsHostConstants.AudioStableMs)
        {
            _retry.Reset();
            _nextAttempt = 0;
        }
        FadeWithoutData(now);
        if (now >= _nextCheck)
        {
            _nextCheck = now + SensorsHostConstants.AudioCheckMs;
            Check(now);
        }
    }

    // Every attempt, successful or not, delays the next one; only a capture that lasts ends that. So neither a burst
    // of notifications nor a device that fails at once makes this spin.
    private void Rebuild(long now)
    {
        _captureRequest = Volatile.Read(ref _restartRequests);
        _nextAttempt = now + (long)_retry.Next().TotalMilliseconds;
        Release();

        MMDevice? device = null;
        WasapiLoopbackCapture? capture = null;
        try
        {
            ListenForChanges();
            device = _enumerator!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            capture = new WasapiLoopbackCapture(device);
            _format = FormatOf(capture.WaveFormat);
            lock (_gate)
            {
                _analyzer = new AudioAnalyzer(capture.WaveFormat.SampleRate);
                _lastDataTick = now;
            }
            Interlocked.Exchange(ref _realDataTick, now);
            _boundDeviceId = device.ID;
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();

            _capture = capture;
            _device = device;
            _captureStarted = now;
            _nextCheck = now + SensorsHostConstants.AudioCheckMs;
            _soundWithoutData = 0;
            _failures.Report(LogLevel.Info, $"Audio capture started: {capture.WaveFormat}.");
        }
        catch (Exception ex)
        {
            // No render device right now, or one that another program holds exclusively.
            _failures.Report(LogLevel.Warning, "Audio capture could not start.", ex);
            _boundDeviceId = null;
            Release(capture, device);
        }
    }

    private void ListenForChanges()
    {
        _enumerator ??= new MMDeviceEnumerator();
        if (_notifications is not null)
        {
            return;
        }
        try
        {
            var client = new DeviceNotificationClient(this);
            _enumerator.RegisterEndpointNotificationCallback(client);
            _notifications = client;
        }
        catch (Exception ex)
        {
            _failures.Report(LogLevel.Warning, "No audio device notifications.", ex);
        }
    }

    private static SampleFormat FormatOf(WaveFormat format) => (format.Encoding, format.BitsPerSample) switch
    {
        (WaveFormatEncoding.IeeeFloat, 32) => SampleFormat.Float32,
        (WaveFormatEncoding.Pcm, 16) => SampleFormat.Pcm16,
        (WaveFormatEncoding.Pcm, 24) => SampleFormat.Pcm24,
        (WaveFormatEncoding.Pcm, 32) => SampleFormat.Pcm32,
        _ => throw new NotSupportedException($"Audio format {format} is not supported."),
    };

    // Loopback delivers no packet while no stream is open, so the fade has to be fed from here.
    private void FadeWithoutData(long now)
    {
        lock (_gate)
        {
            long gap = now - _lastDataTick;
            if (_analyzer is not null && gap > SensorsHostConstants.AudioSilenceAfterMs)
            {
                _analyzer.AddSilence(TimeSpan.FromMilliseconds(gap - SensorsHostConstants.AudioSilenceAfterMs));
                _lastDataTick = now - SensorsHostConstants.AudioSilenceAfterMs;
            }
        }
    }

    private void Check(long now)
    {
        using (MMDevice current = _enumerator!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console))
        {
            if (!string.Equals(current.ID, _boundDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                RequestRestart();
                return;
            }
        }

        // Twice in a row: a sound that has just begun shows on the meter before its first packet comes.
        bool data = now - Interlocked.Read(ref _realDataTick) < SensorsHostConstants.AudioNoDataMs;
        bool sound = !data && _device!.AudioMeterInformation.MasterPeakValue > SensorsHostConstants.AudioMeterFloor;
        _soundWithoutData = sound ? _soundWithoutData + 1 : 0;
        if (_soundWithoutData >= 2)
        {
            _failures.Report(LogLevel.Warning, "The device plays but the capture gets no data; it is rebuilt.");
            RequestRestart();
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (sender is not WasapiLoopbackCapture capture || e.BytesRecorded == 0)
        {
            return;
        }
        int channels = capture.WaveFormat.Channels;
        int frames = e.BytesRecorded / (SampleConverter.BytesPerSample(_format) * Math.Max(1, channels));
        if (_mono.Length < frames)
        {
            _mono = new float[frames];
        }
        frames = SampleConverter.ToMono(e.Buffer.AsSpan(0, e.BytesRecorded), _format, channels, _mono);

        long now = Environment.TickCount64;
        Interlocked.Exchange(ref _realDataTick, now);
        lock (_gate)
        {
            _analyzer?.Add(_mono.AsSpan(0, frames));
            _lastDataTick = now;
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            _failures.Report(LogLevel.Warning, "Audio capture stopped.", e.Exception);
        }
        RequestRestart();
    }

    private void Release()
    {
        Release(_capture, _device);
        _capture = null;
        _device = null;
    }

    // The events go first, so that our own stop does not ask for a rebuild.
    private void Release(WasapiLoopbackCapture? capture, MMDevice? device)
    {
        if (capture is not null)
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            Ignore(capture.StopRecording);
            Ignore(capture.Dispose);
        }
        Ignore(() => device?.Dispose());
    }

    // For releases: the device may already be gone.
    private static void Ignore(Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            // Nothing is left to release.
        }
    }

    // Callbacks arrive on a COM thread.
    private sealed class DeviceNotificationClient : IMMNotificationClient
    {
        private readonly AudioProvider _owner;

        public DeviceNotificationClient(AudioProvider owner) => _owner = owner;

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Console)
            {
                _owner.RequestRestart();
            }
        }

        // Without a bound device, any device that (re)appears may be the one to capture.
        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            string? bound = _owner._boundDeviceId;
            if (bound is null || string.Equals(deviceId, bound, StringComparison.OrdinalIgnoreCase))
            {
                _owner.RequestRestart();
            }
        }

        public void OnDeviceRemoved(string deviceId) => OnDeviceStateChanged(deviceId, DeviceState.NotPresent);

        public void OnDeviceAdded(string pwstrDeviceId)
        {
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
        }
    }
}
