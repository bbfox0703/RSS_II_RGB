using System.Diagnostics;
using System.IO.Pipes;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App.Tests;

// The helper is stood in for by a command line, so the real pipe, process and job are exercised.
public class SensorHelperFeedTests
{
    private static readonly SensorHelperTimings Fast = new()
    {
        Connect = TimeSpan.FromSeconds(20),
        Silence = TimeSpan.FromSeconds(1),
        MinRetry = TimeSpan.FromMilliseconds(50),
        MaxRetry = TimeSpan.FromMilliseconds(200),
        Exit = TimeSpan.FromMilliseconds(500),
    };

    private readonly ListLog _log = new();

    private static ProcessStartInfo Command(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        return info;
    }

    // Connects to the pipe, writes the lines, and stays for the given seconds.
    private static ProcessStartInfo Writer(string pipe, string lines, double stay)
        => Command("powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
            $"$c = New-Object IO.Pipes.NamedPipeClientStream('.', '{pipe}', 'Out'); $c.Connect(10000); " +
            $"$b = [Text.Encoding]::UTF8.GetBytes(({lines})); $c.Write($b, 0, $b.Length); $c.Flush(); Start-Sleep -Milliseconds {(int)(stay * 1000)}");

    private async Task<List<SensorSample>> TakeAsync(Func<string, ProcessStartInfo> start, int count, double seconds = 25,
                                                     SensorHelperTimings? timings = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        var samples = new List<SensorSample>();
        try
        {
            await foreach (SensorSample sample in new SensorHelperFeed(start, _log, timings ?? Fast).ReadAsync(cts.Token))
            {
                samples.Add(sample);
                if (samples.Count == count)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        return samples;
    }

    [Fact]
    public async Task ValidLinesAreDelivered_AndTheRestIsSkipped()
    {
        const string Lines = "'{\"kind\":3,\"values\":[10]}','{\"kind\":3}','{\"kind\":2,\"values\":null}','{\"kind\":3,\"values\":[1e400]}',"
                           + "'{\"kind\":3,\"values\":[101]}','{\"kind\":0,\"values\":[5]}','not json','{\"kind\":5,\"values\":[]}','' -join \"`n\"";
        List<SensorSample> samples = await TakeAsync(p => Writer(p, Lines, 5), 2);

        Assert.Equal(new[] { SensorKind.CpuUtil, SensorKind.GpuUtil }, samples.Select(s => s.Kind));
        Assert.Equal(new[] { 10.0 }, samples[0].Values);
        Assert.Empty(samples[1].Values);
    }

    [Fact]
    public async Task AHelperThatEnds_IsStartedAgain_WithAnotherPipe()
    {
        var pipes = new List<string>();
        List<SensorSample> samples = await TakeAsync(p =>
        {
            pipes.Add(p);
            return Writer(p, "\"{`\"kind`\":3,`\"values`\":[1]}`n\"", 0);
        }, 3);

        Assert.Equal(3, samples.Count);
        Assert.Equal(pipes.Count, pipes.Distinct().Count());
        Assert.True(pipes.Count >= 3);
    }

    [Fact]
    public async Task AHelperThatFailsAtOnce_IsRetriedWithABackoff_AndItsExitCodeIsLogged()
    {
        int starts = 0;
        await TakeAsync(_ => { starts++; return Command("cmd.exe", "/c", "exit 7"); }, 1, seconds: 3);

        Assert.InRange(starts, 3, 40);
        Assert.Contains(_log.Lines, l => l.Contains("exit code 7"));
        Assert.True(_log.Lines.Count < 12);
    }

    [Theory]
    [InlineData(unchecked((int)0x80008096))]
    [InlineData(unchecked((int)0x80008083))]
    public async Task AMissingRuntime_IsNamed_AndNotRetried(int code)
    {
        int starts = 0;
        var watch = Stopwatch.StartNew();
        await TakeAsync(_ => { starts++; return Command("cmd.exe", "/c", $"exit {code}"); }, 1);

        Assert.Equal(1, starts);
        Assert.Contains(_log.Lines, l => l.Contains(".NET Runtime"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AMissingHelper_IsNotRetried()
    {
        int starts = 0;
        await TakeAsync(_ => { starts++; return Command(@"C:\no\such\helper.exe"); }, 1);

        Assert.Equal(1, starts);
        Assert.Contains(_log.Lines, l => l.Contains("not installed"));
    }

    [Fact]
    public async Task AHelperThatFallsSilent_IsReplaced()
    {
        int starts = 0;
        await TakeAsync(p => { starts++; return Writer(p, "\"{`\"kind`\":3,`\"values`\":[1]}`n\"", 60); }, 2);

        Assert.True(starts >= 2);
        Assert.Contains(_log.Lines, l => l.Contains("stopped answering"));
    }

    [Fact]
    public async Task AnEndlessLine_DropsTheConnection()
    {
        await TakeAsync(p => Writer(p, "'x' * 100000", 5), 1, seconds: 6);

        Assert.Contains(_log.Lines, l => l.Contains("endless line"));
    }

    [Fact]
    public async Task AnotherProcess_IsRefused()
    {
        // This test process connects first; the started one is the helper and connects later.
        List<SensorSample> samples = await TakeAsync(p =>
        {
            _ = Task.Run(async () =>
            {
                using var intruder = new NamedPipeClientStream(".", p, PipeDirection.Out, PipeOptions.Asynchronous);
                await intruder.ConnectAsync(5000);
                await intruder.WriteAsync("{\"kind\":3,\"values\":[99]}\n"u8.ToArray());
                await Task.Delay(1000);
            });
            return Command("powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                $"Start-Sleep -Seconds 2; $c = New-Object IO.Pipes.NamedPipeClientStream('.', '{p}', 'Out'); $c.Connect(10000); "
                + "$b = [Text.Encoding]::UTF8.GetBytes(\"{`\"kind`\":3,`\"values`\":[1]}`n\"); $c.Write($b, 0, $b.Length); Start-Sleep 5");
        }, 1);

        Assert.Equal(1.0, Assert.Single(samples).Values[0]);
        Assert.Contains(_log.Lines, l => l.Contains("refused"));
    }

    [Fact]
    public async Task Cancelling_EndsTheHelper()
    {
        int pid = 0;
        ProcessStartInfo info = Command("cmd.exe", "/c", "ping -n 60 127.0.0.1 > nul");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var known = Process.GetProcessesByName("cmd").Select(p => p.Id).ToHashSet();
        Task run = Task.Run(async () =>
        {
            await foreach (SensorSample _ in new SensorHelperFeed(_ => info, _log, Fast).ReadAsync(cts.Token))
            {
            }
        }, TestContext.Current.CancellationToken);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        pid = Process.GetProcessesByName("cmd").Select(p => p.Id).FirstOrDefault(id => !known.Contains(id));
        Assert.NotEqual(0, pid);

        await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(pid, Process.GetProcessesByName("cmd").Select(p => p.Id));
    }

    private sealed class ListLog : ILogSink
    {
        public List<string> Lines { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            lock (Lines)
            {
                Lines.Add($"{level}: {message}");
            }
        }
    }
}
