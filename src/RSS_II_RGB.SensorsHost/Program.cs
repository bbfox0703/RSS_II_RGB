using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.SensorsHost;

// Non-AOT helper: streams SensorSample JSON lines to the main app over the named pipe the app made for it.
// Arguments: the app's process id, the pipe's name, the protocol version. It ends when the pipe or the app is gone;
// the app starts a new one.
internal static class Program
{
    private static readonly ILogSink Log = new RotatingFileLogSink(CoreConstants.LogComponentSensorsHost);
    private static readonly FailureLog Failures = new(Log);

    private static async Task<int> Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Log(LogLevel.Error, "Unhandled exception.", e.ExceptionObject as Exception);

        if (args.Length != 3 || !int.TryParse(args[0], out int parentPid))
        {
            return SensorsHostConstants.ExitUsage;
        }
        if (args[2] != CoreConstants.SensorProtocolVersion.ToString())
        {
            Log.Log(LogLevel.Error, $"The app speaks protocol {args[2]}, this helper {CoreConstants.SensorProtocolVersion}.");
            return SensorsHostConstants.ExitProtocol;
        }
        if (!WatchParent(parentPid))
        {
            return SensorsHostConstants.ExitNoParent;
        }
        Log.Log(LogLevel.Info, $"Started, process {Environment.ProcessId}.");

        // Identification: the app may learn who we are and not act as us.
        using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.Out,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(SensorsHostConstants.ConnectTimeout, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Log(LogLevel.Warning, "Could not connect to the app.", ex);
            return SensorsHostConstants.ExitNotConnected;
        }

        ISensorProvider[] providers = { new SystemMetricsProvider(Log), new AudioProvider(Log) };
        try
        {
            foreach (ISensorProvider provider in providers)
            {
                Try(provider.Start, "A provider could not start.");
            }
            await StreamAsync(pipe, providers);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            Log.Log(LogLevel.Info, $"The app closed the pipe: {ex.Message}");
        }
        finally
        {
            // Bounded: releasing an audio device can hang, and the system reclaims it with the process.
            Task.Run(() => Array.ForEach(providers, p => Try(p.Dispose, "A provider could not be released.")))
                .Wait(SensorsHostConstants.DisposeTimeout);
        }
        return 0;
    }

    private static void Try(Action action, string failure)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Failures.Report(LogLevel.Warning, failure, ex);
        }
    }

    // One write per tick. The next tick is counted from the last one's due time, so that the coarse system timer
    // delays single ticks and not the rate.
    private static async Task StreamAsync(Stream pipe, ISensorProvider[] providers)
    {
        var batch = new MemoryStream();
        var clock = Stopwatch.StartNew();
        TimeSpan due = TimeSpan.Zero;

        while (true)
        {
            batch.SetLength(0);
            foreach (ISensorProvider provider in providers)
            {
                Try(() => Collect(provider, batch), "A provider's samples are left out.");
            }
            if (batch.Length > 0)
            {
                using var timeout = new CancellationTokenSource(SensorsHostConstants.WriteTimeout);
                await pipe.WriteAsync(batch.GetBuffer().AsMemory(0, (int)batch.Length), timeout.Token);
            }

            due += SensorsHostConstants.StreamPeriod;
            TimeSpan wait = due - clock.Elapsed;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait);
            }
            else
            {
                due = clock.Elapsed; // behind: skip the missed ticks
            }
        }
    }

    // A sample that cannot be written leaves nothing of itself in the batch.
    private static void Collect(ISensorProvider provider, MemoryStream batch)
    {
        foreach (SensorSample sample in provider.Poll())
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(sample, SensorJsonContext.Default.SensorSample);
            batch.Write(json);
            batch.WriteByte((byte)'\n');
        }
    }

    // The app also ends us through a job object; this covers a job that could not be made. False: there is no app.
    private static bool WatchParent(int parentPid)
    {
        try
        {
            Process parent = Process.GetProcessById(parentPid);
            _ = ExitWithAsync(parent);
            return true;
        }
        catch (Exception ex)
        {
            Log.Log(LogLevel.Warning, "The app is not running.", ex);
            return false;
        }
    }

    private static async Task ExitWithAsync(Process parent)
    {
        await parent.WaitForExitAsync();
        Environment.Exit(0);
    }
}
