namespace RSS_II_RGB.Core.Logging;

/// <summary>
/// Logs failures that a retry loop can repeat: each distinct one in full the first time, then one line when its
/// count reaches a power of two. <see cref="Reset"/> after a success, so a new outage is logged in full again.
/// </summary>
public sealed class FailureLog
{
    private const int MaxDistinct = 64;

    private readonly ILogSink _log;
    private readonly Dictionary<(string Message, Type? Type, string? Detail), int> _counts = new();

    public FailureLog(ILogSink log) => _log = log;

    public void Report(LogLevel level, string message, Exception? exception = null)
    {
        int count;
        lock (_counts)
        {
            var key = (message, exception?.GetType(), exception?.Message);
            count = _counts.GetValueOrDefault(key) + 1;
            if (count == 1 && _counts.Count >= MaxDistinct)
            {
                _counts.Clear(); // messages that never repeat exactly must not pile up
            }
            _counts[key] = count;
        }

        if (count == 1)
        {
            _log.Log(level, message, exception);
        }
        else if (int.IsPow2(count))
        {
            _log.Log(level, $"{message} (x{count}) {exception?.Message}");
        }
    }

    public void Reset()
    {
        lock (_counts)
        {
            _counts.Clear();
        }
    }
}
