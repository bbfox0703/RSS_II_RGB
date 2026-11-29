using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App.Tests;

// A pipe stands in for the keyboard: it is a handle with the same overlapped reads and writes.
public class KeyboardDeviceTests
{
    private static readonly byte[] Version = Convert.FromHexString("00120000001300010006040600000000");
    private static readonly byte[] Layout = Convert.FromHexString("00121200000110000000000000000000");

    private static (NamedPipeServerStream Keyboard, SafeFileHandle Handle) Connect()
    {
        string name = "rss_test_" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                                               PipeOptions.Asynchronous, inBufferSize: 65, outBufferSize: 4096);
        Task connected = server.WaitForConnectionAsync();
        SafeFileHandle handle = File.OpenHandle(@"\\.\pipe\" + name, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous);
        connected.Wait();
        return (server, handle);
    }

    private static byte[] Report(byte[] start)
    {
        var report = new byte[CoreConstants.ReportLength];
        start.CopyTo(report, 0);
        return report;
    }

    // Answers the two queries, each after a report that is no answer.
    private static async Task AnswerAsync(NamedPipeServerStream keyboard, CancellationToken ct)
    {
        var query = new byte[CoreConstants.ReportLength];
        for (int i = 0; i < 2; i++)
        {
            await keyboard.ReadExactlyAsync(query, ct);
            await keyboard.WriteAsync(Report(new byte[] { 0, 0xC0, 0x81 }), ct);
            await keyboard.WriteAsync(Report(query[2] == 0 ? Version : Layout), ct);
        }
    }

    private static async Task<Win32KeyboardDevice> OpenAsync(NamedPipeServerStream keyboard, SafeFileHandle handle, CancellationToken ct)
    {
        Task answers = AnswerAsync(keyboard, ct);
        Win32KeyboardDevice device = await Win32KeyboardDevice.CreateAsync(handle, "test", ct);
        await answers;
        return device;
    }

    [Fact]
    public async Task Opening_ReadsTheRepliesAmongOtherReports()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (NamedPipeServerStream keyboard, SafeFileHandle handle) = Connect();
        using (keyboard)
        {
            await using Win32KeyboardDevice device = await OpenAsync(keyboard, handle, ct);

            Assert.Equal(new DeviceInfo("test", "01.00.13", 116), device.Info);
            Assert.Same(ScopeIILayout.Profile, device.Profile);
        }
    }

    [Fact]
    public async Task AKeyboardThatDoesNotAnswer_IsOpenedWithoutItsInfo()
    {
        (NamedPipeServerStream keyboard, SafeFileHandle handle) = Connect();
        using (keyboard)
        {
            var drain = new byte[4096];
            _ = keyboard.ReadAsync(drain, TestContext.Current.CancellationToken).AsTask();
            var watch = Stopwatch.StartNew();
            await using Win32KeyboardDevice device = await Win32KeyboardDevice.CreateAsync(handle, "test", TestContext.Current.CancellationToken);

            Assert.Equal(new DeviceInfo("test", "unknown", -1), device.Info);
            Assert.Same(ScopeIILayout.Profile, device.Profile);
            Assert.InRange(watch.ElapsedMilliseconds, 300, 3000);
        }
    }

    [Fact]
    public async Task AKeyboardThatTakesNoData_IsGivenUp()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (NamedPipeServerStream keyboard, SafeFileHandle handle) = Connect();
        using (keyboard)
        {
            await using Win32KeyboardDevice device = await OpenAsync(keyboard, handle, ct);
            var watch = Stopwatch.StartNew();

            await Assert.ThrowsAsync<TimeoutException>(async () =>
            {
                for (int i = 0; i < 200; i++)
                {
                    await device.WriteFrameAsync(new LedFrame(), ct);
                }
            });
            Assert.InRange(watch.ElapsedMilliseconds, 900, 5000);
        }
    }

    [Fact]
    public async Task ADeviceThatWentAway_Throws()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (NamedPipeServerStream keyboard, SafeFileHandle handle) = Connect();
        await using Win32KeyboardDevice device = await OpenAsync(keyboard, handle, ct);
        keyboard.Dispose();

        await Assert.ThrowsAsync<IOException>(() => device.WriteFrameAsync(new LedFrame(), ct));
    }

    [Fact]
    public async Task ACommand_IsNotMixedIntoAFrame()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (NamedPipeServerStream keyboard, SafeFileHandle handle) = Connect();
        using (keyboard)
        {
            await using Win32KeyboardDevice device = await OpenAsync(keyboard, handle, ct);
            Task writes = Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await Task.WhenAll(device.WriteFrameAsync(new LedFrame(), ct),
                                       device.ApplyHardwareEffectAsync(new HardwareEffect(HardwareEffectKind.ColorCycle, Rgb.Black), ct));
                }
            }, ct);

            var kinds = new List<byte>();
            var report = new byte[CoreConstants.ReportLength];
            for (int i = 0; i < 20 * (device.Profile.PacketsPerFrame + 1); i++)
            {
                await keyboard.ReadExactlyAsync(report, ct);
                kinds.Add(report[1]);
            }
            await writes;

            int run = 0;
            foreach (byte kind in kinds)
            {
                if (kind == CoreConstants.CmdEffect)
                {
                    Assert.Equal(0, run % device.Profile.PacketsPerFrame);
                }
                else
                {
                    run++;
                }
            }
            Assert.Equal(20, kinds.Count(k => k == CoreConstants.CmdEffect));
        }
    }
}
