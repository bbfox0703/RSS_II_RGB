using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.Core.Tests;

public class FailureLogTests
{
    private readonly ListLog _log = new();

    [Fact]
    public void ARepeatedFailure_IsLoggedInFullOnce_ThenAtPowersOfTwo()
    {
        var failures = new FailureLog(_log);
        for (int i = 0; i < 1000; i++)
        {
            failures.Report(LogLevel.Error, "open", new IOException("busy"));
        }

        Assert.Equal(1 + 9, _log.Lines.Count); // 1, then 2, 4 .. 512
        Assert.NotNull(_log.Lines[0].Exception);
        Assert.Null(_log.Lines[1].Exception);
        Assert.Equal("open (x512) busy", _log.Lines[^1].Message);
    }

    [Fact]
    public void DistinctFailures_AreCountedApart_EvenWhenTheyAlternate()
    {
        var failures = new FailureLog(_log);
        for (int i = 0; i < 3; i++)
        {
            failures.Report(LogLevel.Error, "open", new IOException("a"));
            failures.Report(LogLevel.Error, "open", new IOException("b"));
        }

        Assert.Equal(2, _log.Lines.Count(l => l.Exception is not null));
        Assert.Equal(4, _log.Lines.Count);
    }

    [Fact]
    public void Reset_LogsTheNextOneInFull()
    {
        var failures = new FailureLog(_log);
        failures.Report(LogLevel.Error, "open", new IOException("a"));
        failures.Reset();
        failures.Report(LogLevel.Error, "open", new IOException("a"));

        Assert.All(_log.Lines, l => Assert.NotNull(l.Exception));
    }

    [Fact]
    public void Backoff_Doubles_ToItsMaximum_AndStartsOver()
    {
        var retry = new RetryBackoff(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30));

        Assert.Equal(new double[] { 2, 4, 8, 16, 30, 30 }, Enumerable.Range(0, 6).Select(_ => retry.Next().TotalSeconds));
        retry.Reset();
        Assert.Equal(2, retry.Next().TotalSeconds);
    }

    private sealed class ListLog : ILogSink
    {
        public List<(string Message, Exception? Exception)> Lines { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null) => Lines.Add((message, exception));
    }
}
