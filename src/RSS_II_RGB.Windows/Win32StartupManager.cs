using Microsoft.Win32;
using RSS_II_RGB.Core.Startup;

namespace RSS_II_RGB.Windows;

/// <summary>
/// Auto-start via the per-user "Run" registry key. No admin rights needed. The registered command includes the
/// start-minimised argument so the app comes up hidden in the tray. AOT-safe (no reflection).
/// </summary>
public sealed class Win32StartupManager : IStartupManager
{
    private readonly string _valueName;
    private readonly string _startupArg;
    private readonly string _root; // a path below HKCU, for the tests
    private readonly string? _exe;

    public Win32StartupManager(string valueName, string startupArg) : this(valueName, startupArg, "", Environment.ProcessPath)
    {
    }

    internal Win32StartupManager(string valueName, string startupArg, string root, string? exe)
    {
        _valueName = valueName;
        _startupArg = startupArg;
        _root = root;
        _exe = exe;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    private string Command => $"\"{_exe}\" {_startupArg}";

    public bool IsEnabled()
    {
        try
        {
            return string.Equals(Registered(), Command, StringComparison.OrdinalIgnoreCase) && !IsTurnedOff();
        }
        catch
        {
            return false;
        }
    }

    // A registration whose program exists belongs to another copy, which stays.
    public void Repair()
    {
        try
        {
            if (Registered() is { } command && ProgramOf(command) is { } program && !File.Exists(program))
            {
                Register();
            }
        }
        catch
        {
            // Best effort — a registry failure must never crash the app.
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Register();
                using RegistryKey? approval = Open(WindowsConstants.RunApprovalKey, writable: true);
                approval?.DeleteValue(_valueName, throwOnMissingValue: false);
            }
            else
            {
                using RegistryKey? run = Open(WindowsConstants.RunKey, writable: true);
                run?.DeleteValue(_valueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Best effort — a registry failure must never crash the app.
        }
    }

    private void Register()
    {
        if (!string.IsNullOrEmpty(_exe))
        {
            using RegistryKey? run = Open(WindowsConstants.RunKey, writable: true);
            run?.SetValue(_valueName, Command);
        }
    }

    private string? Registered()
    {
        using RegistryKey? run = Open(WindowsConstants.RunKey, writable: false);
        return run?.GetValue(_valueName) as string;
    }

    // By the user, in the Task Manager or the Settings app.
    private bool IsTurnedOff()
    {
        using RegistryKey? approval = Open(WindowsConstants.RunApprovalKey, writable: false);
        return approval?.GetValue(_valueName) is byte[] { Length: > 0 } state && (state[0] & 1) != 0;
    }

    // Null for a command not written by this class.
    private static string? ProgramOf(string command)
    {
        int end = command.StartsWith('"') ? command.IndexOf('"', 1) : -1;
        return end > 1 ? command[1..end] : null;
    }

    private RegistryKey? Open(string key, bool writable) => Registry.CurrentUser.OpenSubKey(_root + key, writable);
}
