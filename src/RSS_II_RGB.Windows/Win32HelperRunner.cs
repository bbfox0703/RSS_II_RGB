using System.ComponentModel;
using System.Diagnostics;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.Windows;

/// <summary><see cref="IHelperRunner"/> with redirected standard streams, in a job that ends with this process.</summary>
public sealed class Win32HelperRunner : IHelperRunner
{
    private readonly FailureLog _log;

    public Win32HelperRunner(ILogSink log) => _log = new FailureLog(log);

    public async Task<HelperOutcome> RunAsync(string program, string input, TimeSpan timeout, CancellationToken ct = default)
    {
        using var job = KillOnCloseJob.Create(_log);
        Process? process;
        try
        {
            process = await Task.Run(() => Process.Start(new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }), ct).ConfigureAwait(false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is WindowsConstants.ERROR_FILE_NOT_FOUND or WindowsConstants.ERROR_PATH_NOT_FOUND)
        {
            return new HelperOutcome { Missing = true };
        }
        if (process is null)
        {
            return new HelperOutcome { Missing = true };
        }

        using (process)
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            job.Add(process);
            limit.CancelAfter(timeout);
            Task<string> output = ReadAsync(process.StandardOutput, limit.Token);
            Task<string> errors = ReadAsync(process.StandardError, limit.Token);
            try
            {
                try
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // It ended without reading; its exit code says why.
                }
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                return new HelperOutcome
                {
                    ExitCode = process.ExitCode,
                    RuntimeMissing = process.ExitCode is WindowsConstants.HOST_LIBRARY_MISSING or WindowsConstants.HOST_FRAMEWORK_MISSING,
                    Output = await output.ConfigureAwait(false),
                    Errors = await errors.ConfigureAwait(false),
                };
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // It has just ended.
                }
                ct.ThrowIfCancellationRequested();
                return new HelperOutcome { TimedOut = true };
            }
        }
    }

    // All of it is read, so that the helper never waits on a full pipe; the head of it is kept.
    private static async Task<string> ReadAsync(StreamReader reader, CancellationToken ct)
    {
        var kept = new System.Text.StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            kept.Append(buffer, 0, Math.Min(read, WindowsConstants.HelperOutputLimit - kept.Length));
        }
        return kept.ToString();
    }
}
