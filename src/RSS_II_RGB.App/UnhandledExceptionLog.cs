using Avalonia.Threading;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.App;

/// <summary>
/// Writes otherwise unhandled exceptions to the log. It observes and never marks one as handled, so whether the
/// process survives is unchanged.
/// </summary>
internal static class UnhandledExceptionLog
{
    public static void Attach(ILogSink log)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Log(LogLevel.Error, "Unhandled exception.", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            log.Log(LogLevel.Error, "Unobserved task exception.", e.Exception);
    }

    /// <summary>Call once the UI platform is set up: touching the dispatcher earlier would create the wrong one.</summary>
    public static void AttachToUiThread(ILogSink log)
        => Dispatcher.UIThread.UnhandledException += (_, e) =>
            log.Log(LogLevel.Error, "Unhandled exception on the UI thread.", e.Exception);
}
