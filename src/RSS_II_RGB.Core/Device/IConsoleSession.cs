namespace RSS_II_RGB.Core.Device;

/// <summary>
/// Whether this logon session is the one at the computer itself (CLAUDE.md rule 4). Several users can be logged on, each
/// with a running app, and one keyboard can follow one of them.
/// </summary>
public interface IConsoleSession
{
    bool IsActive { get; }
}
