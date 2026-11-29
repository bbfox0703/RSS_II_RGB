using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App.Tests;

public sealed class LogSinkTests : IDisposable
{
    private const int MaxBytes = 4096;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rss_log_" + Guid.NewGuid().ToString("N"));

    private string Active => Path.Combine(_dir, "rss.log");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static void Write(ILogSink log, int lines, string tag = "line")
    {
        for (int i = 0; i < lines; i++)
        {
            log.Log(LogLevel.Info, $"{tag} {i} " + new string('x', 80));
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(stream).ReadToEnd();
    }

    [Fact]
    public void Rotation_KeepsFourBoundedFiles_AndTheNewestLine()
    {
        using (var log = new RotatingFileLogSink(_dir, MaxBytes))
        {
            Write(log, 1000);
        }

        Assert.Equal(new[] { "rss.1.log", "rss.2.log", "rss.3.log", "rss.log" },
                     Directory.GetFiles(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.All(Directory.GetFiles(_dir), f => Assert.InRange(new FileInfo(f).Length, 1, MaxBytes + 200));
        Assert.Contains("line 999 ", File.ReadAllText(Active));
    }

    [Theory]
    [InlineData("rss.1.log")]
    [InlineData("rss.3.log")]
    public void ALockedArchive_DoesNotThrow_NorStopTheLog_NorGrowItWithoutBound(string locked)
    {
        using var log = new RotatingFileLogSink(_dir, MaxBytes);
        Write(log, 1000);

        using (File.Open(Path.Combine(_dir, locked), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Write(log, 1000, "locked");
            Assert.Contains("locked 999 ", ReadShared(Active));
            Assert.InRange(new FileInfo(Active).Length, 1, 2 * MaxBytes + 400);
        }

        Write(log, 200, "after");
        Assert.Contains("after 199 ", ReadShared(Active));
        Assert.InRange(new FileInfo(Active).Length, 1, MaxBytes + 200);
    }

    [Fact]
    public void AnActiveFileHeldByAnother_DoesNotThrow_AndTheLogRecovers()
    {
        Directory.CreateDirectory(_dir);
        using var log = new RotatingFileLogSink(_dir, MaxBytes);
        using (File.Open(Active, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Write(log, 5, "lost");
        }

        Write(log, 1, "kept");
        Assert.Contains("kept 0 ", ReadShared(Active));
    }

    [Fact]
    public void ADirectoryThatCannotBeMade_DoesNotThrow()
    {
        File.WriteAllText(_dir, "a file where the folder should be");
        try
        {
            using var log = new RotatingFileLogSink(_dir, MaxBytes);
            Write(log, 3);
        }
        finally
        {
            File.Delete(_dir);
        }
    }

    [Fact]
    public void ALineAfterDispose_IsDropped()
    {
        var log = new RotatingFileLogSink(_dir, MaxBytes);
        Write(log, 1);
        log.Dispose();
        Write(log, 1, "late");

        Assert.DoesNotContain("late", File.ReadAllText(Active));
    }
}
