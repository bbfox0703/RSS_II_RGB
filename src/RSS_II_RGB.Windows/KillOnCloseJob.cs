using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows.Interop;

namespace RSS_II_RGB.Windows;

/// <summary>
/// A job object that ends its processes when it is closed. The system closes it when this process ends in any way, so
/// a helper in it cannot be orphaned. Without a job the helper's own watch on this process remains.
/// </summary>
internal sealed class KillOnCloseJob : IDisposable
{
    private readonly SafeFileHandle? _handle;
    private readonly FailureLog _log;

    private KillOnCloseJob(SafeFileHandle? handle, FailureLog log)
    {
        _handle = handle;
        _log = log;
    }

    public static KillOnCloseJob Create(FailureLog log)
    {
        SafeFileHandle handle = NativeMethods.CreateJobObjectW(0, null);
        var limits = default(NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION);
        limits.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (handle.IsInvalid || !NativeMethods.SetInformationJobObject(
                handle, NativeMethods.JobObjectExtendedLimitInformation, ref limits,
                (uint)Unsafe.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            log.Report(LogLevel.Warning, "No job object for the helper.", new Win32Exception(Marshal.GetLastPInvokeError()));
            handle.Dispose();
            return new KillOnCloseJob(null, log);
        }
        return new KillOnCloseJob(handle, log);
    }

    public void Add(Process process)
    {
        if (_handle is not null && !NativeMethods.AssignProcessToJobObject(_handle, process.SafeHandle))
        {
            _log.Report(LogLevel.Warning, "The helper could not join its job.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    public void Dispose() => _handle?.Dispose();
}
