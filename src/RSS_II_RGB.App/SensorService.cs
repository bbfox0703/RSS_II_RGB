using System.Diagnostics;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Sensors;

namespace RSS_II_RGB.App;

/// <summary>
/// Pumps the samples of a sensor feed into the shared <see cref="SensorState"/>. Without a feed that works, sensor
/// effects simply show no data — the app keeps working.
/// </summary>
internal sealed class SensorService : IAsyncDisposable
{
    private readonly ISensorFeed _feed;
    private readonly SensorState _state;
    private readonly ILogSink _log;
    private readonly CancellationTokenSource _cts = new();
    private Task? _pump;
    private int _disposed;

    public SensorService(ISensorFeed feed, SensorState state, ILogSink log)
    {
        _feed = feed;
        _state = state;
        _log = log;
    }

    /// <summary>The start info of the SensorsHost helper, which is deployed in a folder beside the app.</summary>
    public static ProcessStartInfo HelperStartInfo(string pipeName)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, AppConstants.SensorsHostPath))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(pipeName);
        info.ArgumentList.Add(CoreConstants.SensorProtocolVersion.ToString());
        return info;
    }

    public void Start()
    {
        if (_pump is null && Volatile.Read(ref _disposed) == 0)
        {
            _pump = Task.Run(PumpAsync);
        }
    }

    private async Task PumpAsync()
    {
        var seenKinds = new HashSet<SensorKind>();
        try
        {
            await foreach (SensorSample sample in _feed.ReadAsync(_cts.Token).ConfigureAwait(false))
            {
                _state.Apply(sample);
                if (sample.Kind != SensorKind.AudioBands && sample.Values.Length > 0 && seenKinds.Add(sample.Kind))
                {
                    _log.Log(LogLevel.Info, $"{sample.Kind} = {sample.Values[0]:F1}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            _log.Log(LogLevel.Error, "Sensor pump stopped.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        _cts.Cancel();
        if (_pump is not null)
        {
            await _pump.ConfigureAwait(false);
        }
        _cts.Dispose();
    }
}
