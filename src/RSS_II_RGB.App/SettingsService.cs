using System.Text.Json;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.App;

/// <summary>
/// Loads the settings file and saves it in the background. The settings object belongs to the UI thread; a save
/// snapshots it there, and the newest snapshot is written after <see cref="AppConstants.SettingsSaveDelay"/>, so a
/// slider drag costs one write. Dispose writes what is still pending.
/// </summary>
internal sealed class SettingsService : IAsyncDisposable
{
    private const int WriteAttempts = 3;

    private readonly ILogSink _log;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _flush = new();
    private string? _pending; // guarded by _gate
    private bool _writing;    // guarded by _gate
    private Task _writer = Task.CompletedTask;
    private bool _canSave = true;

    public AppSettings Settings { get; }

    public SettingsService(ILogSink log) : this(log, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        CoreConstants.AppFolderName, AppConstants.SettingsFileName))
    {
    }

    internal SettingsService(ILogSink log, string path)
    {
        _log = log;
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Settings = Load();
        if (Settings.Normalize())
        {
            _log.Log(LogLevel.Warning, "The settings file held invalid values; they were replaced.");
        }
    }

    public void Save()
    {
        if (!_canSave)
        {
            return;
        }
        string json = JsonSerializer.Serialize(Settings, AppSettingsJsonContext.Default.AppSettings);
        lock (_gate)
        {
            _pending = json;
            if (!_writing)
            {
                _writing = true;
                _writer = Task.Run(WritePendingAsync);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _flush.Cancel();
        Task writer;
        lock (_gate)
        {
            writer = _writer;
        }
        await writer.ConfigureAwait(false);
    }

    private async Task WritePendingAsync()
    {
        while (true)
        {
            try
            {
                await Task.Delay(AppConstants.SettingsSaveDelay, _flush.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Flushing: write now.
            }

            string? json;
            lock (_gate)
            {
                json = _pending;
                _pending = null;
                if (json is null)
                {
                    _writing = false;
                    return;
                }
            }
            await WriteAsync(json).ConfigureAwait(false);
        }
    }

    // Written beside the file and moved over it, so a crash leaves the old file or the new one, never a part.
    private async Task WriteAsync(string json)
    {
        string temp = _path + AppConstants.TempFileSuffix;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                                                       4096, FileOptions.Asynchronous))
                {
                    await file.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temp, _path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == WriteAttempts)
                {
                    _log.Log(LogLevel.Warning, "Could not save the settings.", ex);
                    return;
                }
                await Task.Delay(AppConstants.SettingsRetryDelay).ConfigureAwait(false);
            }
        }
    }

    private AppSettings Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize(File.ReadAllText(_path), AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException ex)
        {
            _log.Log(LogLevel.Warning, "The settings file is not readable; starting from defaults.", ex);
            SetAside();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file may be intact, so defaults must not replace it.
            _canSave = false;
            _log.Log(LogLevel.Error, "Could not open the settings file; changes are not saved in this session.", ex);
        }
        return new AppSettings();
    }

    // Keep the unreadable file for the user: the first save would replace it.
    private void SetAside()
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            File.Move(_path, $"{_path}{AppConstants.CorruptFileInfix}{stamp}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _canSave = false;
            _log.Log(LogLevel.Error, "Could not set the settings file aside; changes are not saved in this session.", ex);
        }
    }
}
