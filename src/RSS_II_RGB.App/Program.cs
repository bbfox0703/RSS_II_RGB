using Avalonia;
using RSS_II_RGB.Core;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App;

internal static class Program
{
    // Single instance via Mutex (CLAUDE.md rule 2): only one process may own the
    // keyboard at a time.
    [STAThread]
    public static int Main(string[] args)
    {
        // Pick the UI language from the OS before any window loads (Traditional
        // Chinese OS → Traditional Chinese UI, otherwise English).
        L.Language = new Win32UiLanguageProvider().Detect();

        using var mutex = new Mutex(initiallyOwned: true, AppConstants.SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            // Already running (possibly hidden in the tray): ask it to surface.
            try
            {
                using EventWaitHandle ev = EventWaitHandle.OpenExisting(AppConstants.ShowWindowEventName);
                ev.Set();
            }
            catch
            {
                // No listener yet — nothing to surface.
            }
            return 0;
        }

        // Outlives every component that logs, so it is disposed here and not by one of them.
        using var log = new RotatingFileLogSink(CoreConstants.LogComponentApp);
        UnhandledExceptionLog.Attach(log);

        Configure(AppBuilder.Configure(() => new App(log))).StartWithClassicDesktopLifetime(args);
        return 0;
    }

    // The visual designer finds this by name.
    public static AppBuilder BuildAvaloniaApp() => Configure(AppBuilder.Configure<App>());

    private static AppBuilder Configure(AppBuilder builder)
        => builder
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
