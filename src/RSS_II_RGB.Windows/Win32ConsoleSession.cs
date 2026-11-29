using System.Diagnostics;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Windows.Interop;

namespace RSS_II_RGB.Windows;

/// <summary>
/// Compares this process's session with the one at the console. A remote connection moves its session away from the
/// console, and a locked session stays there.
/// </summary>
public sealed class Win32ConsoleSession : IConsoleSession
{
    private readonly uint _own = OwnSession();

    public bool IsActive
    {
        get
        {
            uint active = NativeMethods.WTSGetActiveConsoleSessionId();
            return active == WindowsConstants.NoConsoleSession || active == _own;
        }
    }

    private static uint OwnSession()
    {
        using Process process = Process.GetCurrentProcess();
        return (uint)process.SessionId;
    }
}
