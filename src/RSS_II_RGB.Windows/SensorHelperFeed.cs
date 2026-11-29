using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows.Interop;

namespace RSS_II_RGB.Windows;

/// <summary>The waits of a <see cref="SensorHelperFeed"/>.</summary>
public sealed record SensorHelperTimings
{
    public TimeSpan Connect { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The helper sends many times a second, so a silence this long means it hangs.</summary>
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan MinRetry { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetry { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A helper that ran this long worked, so its end is not a failed start.</summary>
    public TimeSpan Stable { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan Exit { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Runs the SensorsHost helper and reads its <see cref="SensorSample"/> JSON lines. This side is the pipe server: the
/// pipe has a fresh name each time, admits the current user, and takes data from the started process alone. A helper
/// that ends, hangs or never connects is started again; the process ends with this one.
/// </summary>
public sealed class SensorHelperFeed : ISensorFeed
{
    private readonly Func<string, ProcessStartInfo> _startInfo;
    private readonly SensorHelperTimings _timings;

    // Never reset: a helper that keeps failing must not log each round.
    private readonly FailureLog _events;

    /// <param name="startInfo">Makes the helper's start info for a pipe name.</param>
    public SensorHelperFeed(Func<string, ProcessStartInfo> startInfo, ILogSink log, SensorHelperTimings? timings = null)
    {
        _startInfo = startInfo;
        _timings = timings ?? new SensorHelperTimings();
        _events = new FailureLog(log);
    }

    public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        using var job = KillOnCloseJob.Create(_events);
        var retry = new RetryBackoff(_timings.MinRetry, _timings.MaxRetry);

        while (!ct.IsCancellationRequested)
        {
            long startedAt = Environment.TickCount64;
            (Session? session, bool giveUp) = Start(job);
            if (session is not null)
            {
                await using (session)
                {
                    if (await session.ConnectAsync(ct).ConfigureAwait(false))
                    {
                        _events.Report(LogLevel.Info, "Sensor helper connected.");
                        while (await session.ReadAsync(ct).ConfigureAwait(false) is SensorSample sample)
                        {
                            yield return sample;
                        }
                    }
                    if (!ct.IsCancellationRequested)
                    {
                        giveUp = await session.ReportEndAsync().ConfigureAwait(false);
                    }
                }
            }

            if (giveUp || ct.IsCancellationRequested)
            {
                yield break;
            }
            if (Environment.TickCount64 - startedAt >= _timings.Stable.TotalMilliseconds)
            {
                retry.Reset();
            }
            try
            {
                await Task.Delay(retry.Next(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private (Session? Session, bool GiveUp) Start(KillOnCloseJob job)
    {
        string name = CoreConstants.SensorPipePrefix + Guid.NewGuid().ToString("N");
        NamedPipeServerStream? pipe = null;
        try
        {
            pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                                             PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Process process = Process.Start(_startInfo(name)) ?? throw new InvalidOperationException("No process was started.");
            job.Add(process);
            return (new Session(pipe, process, _timings, _events), false);
        }
        catch (Exception ex)
        {
            pipe?.Dispose();
            bool missing = ex is Win32Exception { NativeErrorCode: WindowsConstants.ERROR_FILE_NOT_FOUND or WindowsConstants.ERROR_PATH_NOT_FOUND };
            _events.Report(LogLevel.Warning,
                missing ? "The sensor helper is not installed; sensor and audio effects show no data."
                        : "Could not start the sensor helper.", ex);
            return (null, missing);
        }
    }

    // One helper process and its connection.
    private sealed class Session : IAsyncDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly Process _process;
        private readonly SensorHelperTimings _timings;
        private readonly FailureLog _events;
        private readonly byte[] _buffer = new byte[CoreConstants.MaxSensorLineBytes];
        private int _start;
        private int _end;

        public Session(NamedPipeServerStream pipe, Process process, SensorHelperTimings timings, FailureLog events)
        {
            _pipe = pipe;
            _process = process;
            _timings = timings;
            _events = events;
        }

        /// <summary>False when the helper ended or did not connect in time.</summary>
        public async Task<bool> ConnectAsync(CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timings.Connect);
            Task exited = _process.WaitForExitAsync(timeout.Token);
            try
            {
                while (true)
                {
                    Task connected = _pipe.WaitForConnectionAsync(timeout.Token);
                    if (await Task.WhenAny(connected, exited).ConfigureAwait(false) == exited)
                    {
                        timeout.Cancel();
                        await connected.ConfigureAwait(false);
                    }
                    await connected.ConfigureAwait(false);
                    if (NativeMethods.GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out uint pid) && pid == (uint)_process.Id)
                    {
                        return true;
                    }
                    _events.Report(LogLevel.Warning, "Another process connected to the sensor pipe; it was refused.");
                    _pipe.Disconnect();
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (IOException ex)
            {
                _events.Report(LogLevel.Warning, "The sensor pipe failed.", ex);
                return false;
            }
            finally
            {
                timeout.Cancel();
                try { await exited.ConfigureAwait(false); } catch (OperationCanceledException) { /* still running */ }
            }
        }

        /// <summary>The next valid sample; null when the connection is over.</summary>
        public async ValueTask<SensorSample?> ReadAsync(CancellationToken ct)
        {
            int silences = 0;
            while (true)
            {
                while (TakeLine(out ReadOnlySpan<byte> line))
                {
                    if (Parse(line) is SensorSample sample)
                    {
                        return sample;
                    }
                }
                if (_end - _start == _buffer.Length)
                {
                    _events.Report(LogLevel.Warning, "The sensor helper sent an endless line; the connection is dropped.");
                    return null;
                }
                _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
                _end -= _start;
                _start = 0;

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(_timings.Silence / 2); // two in a row: a timer also elapses while the PC sleeps
                int read;
                try
                {
                    read = await _pipe.ReadAsync(_buffer.AsMemory(_end), timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested)
                    {
                        return null;
                    }
                    if (++silences < 2)
                    {
                        continue;
                    }
                    _events.Report(LogLevel.Warning, "The sensor helper stopped answering.");
                    return null;
                }
                catch (IOException ex)
                {
                    _events.Report(LogLevel.Warning, "Reading from the sensor helper failed.", ex);
                    return null;
                }
                if (read == 0)
                {
                    return null;
                }
                _end += read;
                silences = 0;
            }
        }

        private bool TakeLine(out ReadOnlySpan<byte> line)
        {
            ReadOnlySpan<byte> rest = _buffer.AsSpan(_start, _end - _start);
            int length = rest.IndexOf((byte)'\n');
            line = length < 0 ? default : rest[..length];
            _start += length + 1;
            return length >= 0;
        }

        private SensorSample? Parse(ReadOnlySpan<byte> line)
        {
            try
            {
                SensorSample sample = JsonSerializer.Deserialize(line, SensorJsonContext.Default.SensorSample);
                if (sample.IsValid())
                {
                    return sample;
                }
                _events.Report(LogLevel.Warning, $"Skipped a sensor sample with invalid values ({sample.Kind}).");
            }
            catch (JsonException ex)
            {
                _events.Report(LogLevel.Warning, "Skipped a sensor line that could not be read.", ex);
            }
            return null;
        }

        /// <summary>Log how the helper ended; true when starting it again cannot help.</summary>
        public async Task<bool> ReportEndAsync()
        {
            if (!await WaitForExitAsync().ConfigureAwait(false))
            {
                _events.Report(LogLevel.Warning, "The sensor helper is stopped to start a new one.");
                return false;
            }
            int code = _process.ExitCode;
            if (code is WindowsConstants.HOST_LIBRARY_MISSING or WindowsConstants.HOST_FRAMEWORK_MISSING)
            {
                _events.Report(LogLevel.Warning, $"The sensor helper needs the .NET Runtime, which is not installed (0x{code:X8}); sensor and audio effects show no data.");
                return true;
            }
            _events.Report(LogLevel.Warning, $"The sensor helper ended (exit code {code}).");
            return false;
        }

        private async Task<bool> WaitForExitAsync()
        {
            using var timeout = new CancellationTokenSource(_timings.Exit);
            try
            {
                await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        // The helper ends by itself when its pipe is gone; one that does not is killed.
        public async ValueTask DisposeAsync()
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
            if (!await WaitForExitAsync().ConfigureAwait(false))
            {
                try { _process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { /* just ended */ }
            }
            _process.Dispose();
        }
    }
}
