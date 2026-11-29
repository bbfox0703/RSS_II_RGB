using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Windows.Interop;

namespace RSS_II_RGB.Windows;

/// <summary>
/// Finds a supported Strix Scope II keyboard's vendor control interface (usage
/// page 0xFF00, interface 1) by walking the HID device interfaces with SetupAPI,
/// and opens it. See <see cref="WindowsConstants.ProductIdTokens"/> for the PIDs.
/// </summary>
public sealed class Win32KeyboardDeviceFactory : IKeyboardDeviceFactory
{
    private static readonly string VendorToken = $"vid_{WindowsConstants.AsusVendorId:x4}";
    private static readonly string[] ProductTokens =
        Array.ConvertAll(WindowsConstants.ProductIds.ToArray(), static id => $"pid_{id:x4}");

    public async Task<IKeyboardDevice?> FindAsync(CancellationToken ct = default)
    {
        // The enumeration and the open have no asynchronous form.
        SafeFileHandle? handle = await Task.Run(Open, ct).ConfigureAwait(false);
        return handle is null ? null : await Win32KeyboardDevice.CreateAsync(handle, ct).ConfigureAwait(false);
    }

    private static SafeFileHandle? Open()
    {
        string? path = FindControlInterfacePath();
        if (path is null)
        {
            return null;
        }

        SafeFileHandle handle = NativeMethods.CreateFileW(
            path,
            NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            0, NativeMethods.OPEN_EXISTING, NativeMethods.FILE_FLAG_OVERLAPPED, 0);

        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (IsInUse(error))
            {
                throw new KeyboardInUseException(error);
            }
            throw new Win32Exception(error, "Opening the keyboard failed.");
        }
        return handle;
    }

    private static bool IsInUse(int error)
        => error is WindowsConstants.ERROR_SHARING_VIOLATION or WindowsConstants.ERROR_ACCESS_DENIED;

    // Throws when the interface may be there: an exclusive holder refuses even the open that asks for no access, so
    // the usage that would identify the interface cannot be read.
    private static string? FindControlInterfacePath()
    {
        int inUseError = 0;
        NativeMethods.HidD_GetHidGuid(out Guid hidGuid);

        nint set = NativeMethods.SetupDiGetClassDevsW(in hidGuid, 0, 0,
            NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_DEVICEINTERFACE);
        if (set == NativeMethods.INVALID_HANDLE_VALUE)
        {
            return null;
        }

        try
        {
            var ifData = new NativeMethods.SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Unsafe.SizeOf<NativeMethods.SP_DEVICE_INTERFACE_DATA>(),
            };

            for (uint index = 0;
                 NativeMethods.SetupDiEnumDeviceInterfaces(set, 0, in hidGuid, index, ref ifData);
                 index++)
            {
                string? path = GetDetailPath(set, ref ifData);
                if (path is null)
                {
                    continue;
                }

                // Cheap path-token filter before opening anything.
                if (!ContainsToken(path, VendorToken) ||
                    !MatchesAnyProductId(path) ||
                    !ContainsToken(path, WindowsConstants.ControlInterfaceToken))
                {
                    continue;
                }

                // The same interface exposes several collections; confirm the
                // vendor control one via its HID usage page.
                if (MatchesControlUsage(path, ref inUseError))
                {
                    return path;
                }
            }
        }
        finally
        {
            NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }

        if (inUseError != 0)
        {
            throw new KeyboardInUseException(inUseError);
        }
        return null;
    }

    private static string? GetDetailPath(nint set, ref NativeMethods.SP_DEVICE_INTERFACE_DATA ifData)
    {
        // First call: discover the required buffer size.
        NativeMethods.SetupDiGetDeviceInterfaceDetailW(set, ref ifData, 0, 0, out uint required, 0);
        if (required == 0)
        {
            return null;
        }

        nint buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 8 on x64, 6 on x86. The
            // UTF-16 DevicePath follows the DWORD at byte offset 4.
            Marshal.WriteInt32(buffer, 0, nint.Size == 8 ? 8 : 6);
            if (!NativeMethods.SetupDiGetDeviceInterfaceDetailW(set, ref ifData, buffer, required, out _, 0))
            {
                return null;
            }
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool MatchesControlUsage(string path, ref int inUseError)
    {
        using SafeFileHandle h = NativeMethods.CreateFileW(
            path, 0,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            0, NativeMethods.OPEN_EXISTING, 0, 0);
        if (h.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            if (IsInUse(error))
            {
                inUseError = error;
            }
            return false;
        }

        if (!NativeMethods.HidD_GetPreparsedData(h, out nint preparsed) || preparsed == 0)
        {
            return false;
        }

        try
        {
            var caps = default(NativeMethods.HIDP_CAPS);
            if (NativeMethods.HidP_GetCaps(preparsed, ref caps) != NativeMethods.HIDP_STATUS_SUCCESS)
            {
                return false;
            }
            return caps.UsagePage == WindowsConstants.ControlUsagePage
                && caps.Usage == WindowsConstants.ControlUsage
                && caps.InputReportByteLength == CoreConstants.ReportLength
                && caps.OutputReportByteLength == CoreConstants.ReportLength;
        }
        finally
        {
            NativeMethods.HidD_FreePreparsedData(preparsed);
        }
    }

    private static bool ContainsToken(string path, string token)
        => path.Contains(token, StringComparison.OrdinalIgnoreCase);

    // True when the path names any supported keyboard PID.
    private static bool MatchesAnyProductId(string path)
    {
        foreach (string token in ProductTokens)
        {
            if (ContainsToken(path, token))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// An open keyboard. All I/O is overlapped and has a time limit, so a device that is there but does not answer cannot
/// hold the caller. Unlike the vendor code, the acknowledgement of a Direct packet is not read: the USB back-pressure
/// paces the writes, and the driver drops what piles up. A query therefore flushes the queue first.
/// </summary>
public sealed class Win32KeyboardDevice : IKeyboardDevice
{
    private readonly FileStream _stream;
    private readonly byte[] _frameBuffer;
    private readonly SemaphoreSlim _gate = new(1, 1); // a command must not land between the packets of a frame
    private CancellationTokenSource _timeout = new();

    private Win32KeyboardDevice(FileStream stream, DeviceInfo info)
    {
        _stream = stream;
        Info = info;
        Profile = ScopeIILayout.ProfileFor(info.LayoutId);
        _frameBuffer = new byte[Profile.FrameBufferSize];
    }

    public KeyboardProfile Profile { get; }

    public DeviceInfo Info { get; }

    /// <summary>Takes over the handle, and reads what the keyboard is.</summary>
    internal static async Task<Win32KeyboardDevice> CreateAsync(SafeFileHandle handle, CancellationToken ct)
    {
        var stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        try
        {
            byte[]? version = await QueryAsync(stream, CoreConstants.QueryVersion, ct).ConfigureAwait(false);
            byte[]? layout = await QueryAsync(stream, CoreConstants.QueryLayout, ct).ConfigureAwait(false);
            return new Win32KeyboardDevice(stream, new DeviceInfo(
                version is null ? "unknown" : DeviceQuery.FirmwareVersion(version),
                layout is null ? -1 : DeviceQuery.LayoutId(layout)));
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Null when the keyboard does not answer in time.
    private static async Task<byte[]?> QueryAsync(FileStream stream, byte query, CancellationToken ct)
    {
        var report = new byte[CoreConstants.ReportLength];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(WindowsConstants.QueryTimeout);
        try
        {
            NativeMethods.HidD_FlushQueue(stream.SafeFileHandle);
            DeviceQuery.Build(query, report);
            await stream.WriteAsync(report, timeout.Token).ConfigureAwait(false);
            while (true)
            {
                int read = await stream.ReadAsync(report, timeout.Token).ConfigureAwait(false);
                if (DeviceQuery.IsReply(query, report.AsSpan(0, read)))
                {
                    return report;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task WriteFrameAsync(LedFrame frame, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DirectProtocol.BuildFrame(Profile, frame.Pixels, _frameBuffer);
            await WriteAsync(_frameBuffer).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ApplyHardwareEffectAsync(HardwareEffect effect, CancellationToken ct = default)
    {
        var report = new byte[CoreConstants.ReportLength];
        report[1] = CoreConstants.CmdEffect;
        report[2] = CoreConstants.EffectArg;
        report[3] = (byte)effect.Kind;
        report[4] = 0x00;
        report[5] = effect.Speed;
        report[6] = effect.Brightness;
        report[7] = effect.Kind == HardwareEffectKind.Breathing ? CoreConstants.EffectColorModeSpecific : (byte)0x00;
        report[8] = 0x00; // direction
        report[9] = CoreConstants.EffectPerLedFlag;
        if (effect.Kind != HardwareEffectKind.ColorCycle)
        {
            report[10] = effect.Color.R;
            report[11] = effect.Color.G;
            report[12] = effect.Color.B;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteAsync(report).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Whole reports, under the gate.
    private async Task WriteAsync(ReadOnlyMemory<byte> reports)
    {
        if (!_timeout.TryReset())
        {
            _timeout.Dispose();
            _timeout = new CancellationTokenSource();
        }
        _timeout.CancelAfter(WindowsConstants.WriteTimeout);
        try
        {
            for (; !reports.IsEmpty; reports = reports[CoreConstants.ReportLength..])
            {
                await _stream.WriteAsync(reports[..CoreConstants.ReportLength], _timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException("The keyboard takes no data.", ex);
        }
        _timeout.CancelAfter(Timeout.InfiniteTimeSpan);
    }

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
        _timeout.Dispose();
    }
}
