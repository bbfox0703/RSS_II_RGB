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
    private KeyboardController? _controller;
    private SensorService? _sensorService;
    private SettingsService? _settings;
    private TrayIconManager? _tray;

    /// <summary>For the visual designer, which starts no services.</summary>
    public App()
    {
    }

    internal App(ILogSink log) => _log = log;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _log is { } log)
        {
            UnhandledExceptionLog.AttachToUiThread(log);
            var sensors = new SensorState();
            _sensorService = new SensorService(new SensorHelperFeed(SensorService.HelperStartInfo, log), sensors, log);
            _controller = new KeyboardController(log, sensors);
            _settings = new SettingsService(log);
            var startup = new Win32StartupManager(AppConstants.StartupRegistryValueName, AppConstants.StartMinimizedArg);
            var viewModel = new MainViewModel(_controller, _settings, startup, new GifImporter(new Win32HelperRunner(log), log), log);

            var mainWindow = new MainWindow { DataContext = viewModel };
            desktop.MainWindow = mainWindow;
            desktop.Exit += OnExit;

            // Launched by auto-start? Come up hidden in the tray.
            bool startHidden = desktop.Args is { } args && args.Contains(AppConstants.StartMinimizedArg);

            // Keep running in the tray when the window is closed/minimised.
            _tray = new TrayIconManager(desktop, mainWindow);
            _tray.Initialize(startHidden);

            _ = viewModel.InitializeAsync();
            _sensorService.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }

    // Exit, not ShutdownRequested: a requested shutdown can still be cancelled, and a forced one never raises it.
    // The wait is synchronous because the dispatcher stops when this returns and the process ends soon after; the
    // cleanup runs on the thread pool, so it does not need the thread that waits.
    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        _tray?.Dispose();

        Task cleanup = Task.Run(() => Task.WhenAll(
            _settings?.DisposeAsync().AsTask() ?? Task.CompletedTask,
            _sensorService?.DisposeAsync().AsTask() ?? Task.CompletedTask,
            _controller?.DisposeAsync().AsTask() ?? Task.CompletedTask));
        try
        {
            if (!cleanup.Wait(AppConstants.ShutdownTimeout))
            {
                _log?.Log(LogLevel.Warning, "Shutdown cleanup timed out.");
            }
        }
        catch (AggregateException ex)
        {
            _log?.Log(LogLevel.Error, "Shutdown cleanup failed.", ex);
        }
    }
}
