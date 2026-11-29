using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Sensors;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App;

public partial class App : Application
{
    private readonly ILogSink? _log;
    private readonly EventWaitHandle? _showWindow;
    private KeyboardController? _controller;
    private SensorService? _sensorService;
    private SettingsService? _settings;
    private TrayIconManager? _tray;

    /// <summary>For the visual designer, which starts no services.</summary>
    public App()
    {
    }

    internal App(ILogSink log, EventWaitHandle showWindow)
    {
        _log = log;
        _showWindow = showWindow;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _log is { } log && _showWindow is { } showWindow)
        {
            UnhandledExceptionLog.AttachToUiThread(log);
            var sensors = new SensorState();
            _sensorService = new SensorService(new SensorHelperFeed(SensorService.HelperStartInfo, log), sensors, log);
            _controller = new KeyboardController(log, sensors, new Win32KeyboardDeviceFactory(),
                profile => new Win32KeyboardHook(profile, log), new Win32ConsoleSession());
            _settings = new SettingsService(log);
            var startup = new Win32StartupManager(AppConstants.StartupRegistryValueName, AppConstants.StartMinimizedArg);
            startup.Repair();
            var viewModel = new MainViewModel(_controller, _settings, startup, new GifImporter(new Win32HelperRunner(log), log), log);

            var mainWindow = new MainWindow { DataContext = viewModel };
            desktop.Exit += OnExit;

            // Launched by auto-start? Come up hidden in the tray: the lifetime shows the main window it has.
            bool startHidden = desktop.Args is { } args && args.Contains(AppConstants.StartMinimizedArg);
            if (!startHidden)
            {
                desktop.MainWindow = mainWindow;
            }

            // Keep running in the tray when the window is closed/minimised.
            _tray = new TrayIconManager(desktop, mainWindow, showWindow);
            _tray.Initialize();

            _ = viewModel.InitializeAsync();
            _sensorService.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }

    // Exit, not ShutdownRequested: a requested shutdown can still be cancelled, and a forced one never raises it.
    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        _tray?.Dispose();

        Cleanup(_log!, AppConstants.ShutdownTimeout, _settings, _sensorService, _controller);
    }

    // The wait is synchronous because the dispatcher stops when the exit handler returns and the process ends soon
    // after; the cleanup runs on the thread pool, so it does not need the thread that waits. One part that fails or
    // hangs takes nothing from the others.
    internal static void Cleanup(ILogSink log, TimeSpan timeout, params IAsyncDisposable?[] parts)
    {
        Task cleanup = Task.WhenAll(parts.OfType<IAsyncDisposable>().Select(p => Task.Run(() => p.DisposeAsync().AsTask())));
        try
        {
            if (!cleanup.Wait(timeout))
            {
                log.Log(LogLevel.Warning, "Shutdown cleanup timed out.");
            }
        }
        catch (AggregateException ex)
        {
            log.Log(LogLevel.Error, "Shutdown cleanup failed.", ex);
        }
    }
}
