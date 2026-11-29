using System.Text;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.Windows;

/// <summary>
/// Writes a component's log to its own folder under %LOCALAPPDATA%\RSS_II_RGB\Logs\, with 4-file rotation, 8 MB
/// each (CLAUDE.md rule 6). Thread-safe; writes are low-volume, so a lock is sufficient.
/// Logging never throws, and a failure is retried on a later line: a full disk or a locked file must not reach the
/// code that logs.
/// </summary>
public sealed class RotatingFileLogSink : ILogSink, IDisposable
{
    private const int FileCount = 4;

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _activePath;
    private readonly long _maxBytes;
    private StreamWriter? _writer;
    private long _rotateAt;
    private bool _disposed;

    public RotatingFileLogSink(string component) : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        CoreConstants.AppFolderName, WindowsConstants.LogFolder, component), WindowsConstants.LogMaxBytes)
    {
    }

    internal RotatingFileLogSink(string directory, long maxBytes)
    {
        _directory = directory;
        _activePath = Path.Combine(directory, WindowsConstants.LogBaseName + WindowsConstants.LogExtension);
        _maxBytes = maxBytes;
        _rotateAt = maxBytes;
    }

    public void Log(LogLevel level, string message, Exception? exception = null)
    {
        string line = exception is null
            ? $"{Timestamp()} [{level}] {message}"
            : $"{Timestamp()} [{level}] {message} :: {exception}";

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                if (_writer is not null && _writer.BaseStream.Length >= _rotateAt)
                {
                    Rotate();
                }
                _writer ??= OpenWriter(FileMode.Append);
                _writer.WriteLine(line);
            }
            catch
            {
                // Nowhere to report it: this is the log. The next line opens the file again.
                CloseWriter();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CloseWriter();
        }
    }

    private static string Timestamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");

    private StreamWriter OpenWriter(FileMode mode)
    {
        Directory.CreateDirectory(_directory);
        var stream = new FileStream(_activePath, mode, FileAccess.Write, FileShare.Read | FileShare.Delete);
        return new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
    }

    private void CloseWriter()
    {
        try { _writer?.Dispose(); } catch { /* the stream is already broken */ }
        _writer = null;
    }

    // Another program can hold an archive open. The active file then keeps growing to twice its size while the
    // move is retried, and starts over after that, so the disk use stays bounded.
    private void Rotate()
    {
        long length = _writer!.BaseStream.Length;
        CloseWriter();
        try
        {
            for (int i = FileCount - 2; i >= 1; i--)
            {
                MoveIfExists(ArchivePath(i), ArchivePath(i + 1));
            }
            MoveIfExists(_activePath, ArchivePath(1));
            _rotateAt = _maxBytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (length >= 2 * _maxBytes)
            {
                _writer = OpenWriter(FileMode.Create);
                _rotateAt = _maxBytes;
            }
            else
            {
                _rotateAt = length + _maxBytes / WindowsConstants.LogRotateRetryFraction;
            }
        }
    }

    private string ArchivePath(int index) => Path.Combine(
        _directory, $"{WindowsConstants.LogBaseName}.{index}{WindowsConstants.LogExtension}");

    private static void MoveIfExists(string from, string to)
    {
        if (File.Exists(from))
        {
            File.Move(from, to, overwrite: true);
        }
    }
}
