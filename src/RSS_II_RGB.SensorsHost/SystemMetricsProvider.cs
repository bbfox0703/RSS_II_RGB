using System.Runtime.InteropServices;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.SensorsHost;

/// <summary>
/// CPU / memory / GPU utilisation and GPU temperature, all without admin:
/// CPU% via GetSystemTimes, memory via GlobalMemoryStatusEx, GPU% + temperature
/// via NVML (NVIDIA), from the GPU that drives a display. A value that is not available is sent as no data.
/// </summary>
internal sealed class SystemMetricsProvider : ISensorProvider
{
    private readonly object _gate = new();
    private double _cpu = double.NaN;
    private double _mem = double.NaN;
    private double _gpuUtil = double.NaN;
    private double _gpuTemp = double.NaN;

    private bool _fresh; // values not polled yet; guarded by _gate

    private long _prevIdle;
    private long _prevTotal;
    private bool _haveCpuBaseline;

    private readonly ILogSink _log;
    private readonly FailureLog _failures;
    private nint _nvmlDevice;
    private bool _nvmlReady;
    private bool _nvmlMissing;
    private int _nvmlFailures;
    private long _nvmlRetryAt;

    private CancellationTokenSource? _cts;
    private Task? _loop;

    public SystemMetricsProvider(ILogSink log)
    {
        _log = log;
        _failures = new FailureLog(log);
    }

    public void Start()
    {
        TryInitNvml();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public IEnumerable<SensorSample> Poll()
    {
        long now = Environment.TickCount64;
        double cpu, mem, gpuUtil, gpuTemp;
        lock (_gate)
        {
            cpu = _cpu;
            mem = _mem;
            gpuUtil = _gpuUtil;
            gpuTemp = _gpuTemp;
            if (!_fresh)
            {
                yield break;
            }
            _fresh = false;
        }

        yield return Sample(SensorKind.CpuUtil, cpu, now);
        yield return Sample(SensorKind.MemUtil, mem, now);
        yield return Sample(SensorKind.GpuUtil, gpuUtil, now);
        yield return Sample(SensorKind.GpuTemp, gpuTemp, now);
    }

    private static SensorSample Sample(SensorKind kind, double value, long now)
        => new(kind, double.IsNaN(value) ? Array.Empty<double>() : new[] { value }, now);

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            double cpu = ReadCpu();
            double mem = ReadMem();
            (double gpuUtil, double gpuTemp) = ReadGpu();
            lock (_gate)
            {
                if (!double.IsNaN(cpu)) _cpu = cpu;
                _mem = mem;
                _gpuUtil = gpuUtil;
                _gpuTemp = gpuTemp;
                _fresh = true;
            }

            try
            {
                await Task.Delay(SensorsHostConstants.MetricsPeriod, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private double ReadCpu()
    {
        if (!GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
        {
            return double.NaN;
        }

        long idleT = ToLong(idle);
        long total = ToLong(kernel) + ToLong(user); // kernel time includes idle
        if (!_haveCpuBaseline)
        {
            _prevIdle = idleT;
            _prevTotal = total;
            _haveCpuBaseline = true;
            return double.NaN; // need a delta
        }

        long dIdle = idleT - _prevIdle;
        long dTotal = total - _prevTotal;
        _prevIdle = idleT;
        _prevTotal = total;
        if (dTotal <= 0)
        {
            return double.NaN;
        }
        // The three times are not sampled together, so the difference can be slightly negative.
        return Math.Clamp((double)(dTotal - dIdle) / dTotal * 100.0, 0, 100);
    }

    private static double ReadMem()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? status.dwMemoryLoad : double.NaN;
    }

    private (double Util, double Temp) ReadGpu()
    {
        if (!_nvmlReady && !_nvmlMissing && Environment.TickCount64 >= _nvmlRetryAt)
        {
            TryInitNvml();
        }
        if (!_nvmlReady)
        {
            return (double.NaN, double.NaN);
        }

        double util = double.NaN;
        double temp = double.NaN;
        try
        {
            if (nvmlDeviceGetUtilizationRates(_nvmlDevice, out NvmlUtilization rates) == 0)
            {
                util = rates.Gpu;
            }
            if (nvmlDeviceGetTemperature(_nvmlDevice, 0, out uint t) == 0)
            {
                temp = t;
            }
        }
        catch (Exception ex)
        {
            // Driver/NVML hiccup — report no data this tick.
            _failures.Report(LogLevel.Warning, "Reading the GPU failed.", ex);
        }

        // A driver update or reset invalidates the handle for good, so a lasting failure starts NVML anew.
        _nvmlFailures = double.IsNaN(util) && double.IsNaN(temp) ? _nvmlFailures + 1 : 0;
        if (_nvmlFailures >= SensorsHostConstants.NvmlFailuresBeforeReinit)
        {
            _failures.Report(LogLevel.Warning, "The GPU does not answer; NVML is started again.");
            ShutdownNvml();
        }
        return (util, temp);
    }

    private void TryInitNvml()
    {
        _nvmlFailures = 0;
        _nvmlRetryAt = Environment.TickCount64 + (long)SensorsHostConstants.NvmlReinitInterval.TotalMilliseconds;
        try
        {
            if (nvmlInit_v2() != 0)
            {
                return;
            }
            if (FindDevice() is nint device)
            {
                _nvmlDevice = device;
                _nvmlReady = true;
            }
            else
            {
                nvmlShutdown();
            }
        }
        catch (Exception ex)
        {
            _nvmlMissing = true; // no NVIDIA GPU / nvml.dll
            _log.Log(LogLevel.Info, $"NVML is not available; no GPU metrics. {ex.Message}");
        }
    }

    // The first GPU that drives a display, else the first one.
    private static nint? FindDevice()
    {
        nint? first = null;
        for (uint i = 0; nvmlDeviceGetHandleByIndex_v2(i, out nint device) == 0; i++)
        {
            first ??= device;
            if (nvmlDeviceGetDisplayActive(device, out int active) == 0 && active != 0)
            {
                return device;
            }
        }
        return first;
    }

    private void ShutdownNvml()
    {
        _nvmlReady = false;
        _nvmlFailures = 0;
        _nvmlRetryAt = Environment.TickCount64 + (long)SensorsHostConstants.NvmlReinitInterval.TotalMilliseconds;
        try { nvmlShutdown(); } catch { /* the driver may be gone */ }
    }

    static SystemMetricsProvider() => NativeLibrary.SetDllImportResolver(typeof(SystemMetricsProvider).Assembly, static (name, _, _) =>
        name == SensorsHostConstants.Nvml ? LoadNvml() : 0);

    private static nint LoadNvml()
    {
        string[] folders =
        {
            Environment.SystemDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), SensorsHostConstants.NvmlOldDriverFolder),
        };
        foreach (string folder in folders)
        {
            if (NativeLibrary.TryLoad(Path.Combine(folder, SensorsHostConstants.Nvml), out nint handle))
            {
                return handle;
            }
        }
        throw new DllNotFoundException($"{SensorsHostConstants.Nvml} is not installed.");
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _loop?.Wait();
        if (_nvmlReady)
        {
            ShutdownNvml();
        }
        _cts?.Dispose();
    }

    private static long ToLong(FILETIME ft) => ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public int dwLowDateTime;
        public int dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [DllImport(SensorsHostConstants.Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport(SensorsHostConstants.Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport(SensorsHostConstants.Nvml, EntryPoint = "nvmlInit_v2")]
    private static extern int nvmlInit_v2();

    [DllImport(SensorsHostConstants.Nvml, EntryPoint = "nvmlShutdown")]
    private static extern int nvmlShutdown();

    [DllImport(SensorsHostConstants.Nvml, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);

    [DllImport(SensorsHostConstants.Nvml, EntryPoint = "nvmlDeviceGetDisplayActive")]
    private static extern int nvmlDeviceGetDisplayActive(nint device, out int isActive);

    [DllImport(SensorsHostConstants.Nvml, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    private static extern int nvmlDeviceGetUtilizationRates(nint device, out NvmlUtilization util);

    [DllImport(SensorsHostConstants.Nvml, EntryPoint = "nvmlDeviceGetTemperature")]
    private static extern int nvmlDeviceGetTemperature(nint device, int sensorType, out uint temp);
}
