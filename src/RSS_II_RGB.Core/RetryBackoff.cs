namespace RSS_II_RGB.Core;

/// <summary>Exponential retry delay: the minimum for the first failure, doubling up to the maximum.</summary>
public sealed class RetryBackoff
{
    private readonly TimeSpan _min;
    private readonly TimeSpan _max;
    private TimeSpan _next;

    public RetryBackoff(TimeSpan min, TimeSpan max)
    {
        _min = min;
        _max = max;
        _next = min;
    }

    /// <summary>The delay before the next attempt.</summary>
    public TimeSpan Next()
    {
        TimeSpan current = _next;
        _next = current * 2 < _max ? current * 2 : _max;
        return current;
    }

    public void Reset() => _next = _min;
}
