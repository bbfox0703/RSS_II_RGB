namespace RSS_II_RGB.Core.Ipc;

/// <summary>How a one-shot helper ended.</summary>
public sealed record HelperOutcome
{
    /// <summary>There is no such program.</summary>
    public bool Missing { get; init; }

    /// <summary>The .NET runtime it needs is not installed.</summary>
    public bool RuntimeMissing { get; init; }

    public bool TimedOut { get; init; }
    public int ExitCode { get; init; }
    public string Output { get; init; } = "";

    /// <summary>What it wrote to its standard error, for the log.</summary>
    public string Errors { get; init; } = "";
}

/// <summary>Runs a one-shot helper program (the platform seam, CLAUDE.md rule 4).</summary>
public interface IHelperRunner
{
    /// <summary>
    /// Start the program, give it the input, and collect what it writes. It ends with this process at the latest; on a
    /// timeout or a cancellation it is ended, and a cancellation throws.
    /// </summary>
    Task<HelperOutcome> RunAsync(string program, string input, TimeSpan timeout, CancellationToken ct = default);
}
