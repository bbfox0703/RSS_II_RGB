using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Core.Rendering;
using RSS_II_RGB.Core.Sensors;
using RSS_II_RGB.Core.Startup;

namespace RSS_II_RGB.App.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rss_vm_" + Guid.NewGuid().ToString("N"));
    private readonly KeyboardController _controller; // not started, so it looks for no keyboard
    private readonly MainViewModel _vm;

    public MainViewModelTests()
    {
        var log = new NullLog();
        _controller = new KeyboardController(log, new SensorState(), new NoKeyboard(), _ => throw new NotSupportedException(), new Console());
        _vm = new MainViewModel(_controller, new SettingsService(log, Path.Combine(_dir, "settings.json")), new NoStartup(),
                                new GifImporter(new NoHelper(), log, _dir), log);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private (bool Colour, bool Gif, bool Sensitivity, bool Bars) Shown
        => (_vm.ShowColour, _vm.ShowGif, _vm.ShowAudioSensitivity, _vm.ShowAudioBars);

    private static Zone ZoneOf(EffectChoice effect) => new(new byte[] { 1 }, effect, Rgb.White);

    [Theory]
    [InlineData("Off", false, false)]
    [InlineData("Solid", true, false)]
    [InlineData("Breathing", true, false)]
    [InlineData("Rainbow", false, false)]
    [InlineData("Wave", false, false)]
    [InlineData("Gif", false, true)]
    public void TheEffect_DecidesWhatIsShown(string effect, bool colour, bool gif)
    {
        _vm.SelectedEffect = Enum.Parse<EffectChoice>(effect);

        Assert.Equal((colour, gif, false, false), Shown);
    }

    [Fact]
    public void TheAudioOverlay_BringsItsSettings()
    {
        _vm.AudioLayout = AudioLayoutChoice.Bars;
        Assert.Equal((false, false, false, false), Shown);
        _vm.EnableAudio = true;
        Assert.Equal((false, false, true, true), Shown);
        _vm.AudioLayout = AudioLayoutChoice.Spectrum;
        Assert.Equal((false, false, true, false), Shown);
    }

    [Fact]
    public void AZone_NeedsTheSettingsOfItsEffect_WithoutTheOverlay()
    {
        _controller.SetZones(new[] { ZoneOf(EffectChoice.Audio) });
        Assert.Equal((false, false, true, false), Shown);
        _controller.SetZones(new[] { ZoneOf(EffectChoice.Gif) });
        Assert.Equal((false, true, false, false), Shown);
        _controller.SetZones(Array.Empty<Zone>());
        Assert.Equal((false, false, false, false), Shown);
    }

    [Fact]
    public void AChange_IsAnnounced()
    {
        var names = new HashSet<string?>();
        _vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        void Expect(string name, Action change)
        {
            names.Clear();
            change();
            Assert.Contains(name, names);
        }

        Expect(nameof(MainViewModel.ShowColour), () => _vm.SelectedEffect = EffectChoice.Solid);
        Expect(nameof(MainViewModel.ShowGif), () => _vm.SelectedEffect = EffectChoice.Gif);
        Expect(nameof(MainViewModel.ShowAudioSensitivity), () => _vm.EnableAudio = true);
        Expect(nameof(MainViewModel.ShowAudioBars), () => _vm.AudioLayout = AudioLayoutChoice.Bars);
        Expect(nameof(MainViewModel.ShowAudioSensitivity), () => _controller.SetZones(new[] { ZoneOf(EffectChoice.Audio) }));
        Expect(nameof(MainViewModel.ShowGif), () => _vm.IsImportingGif = true);
    }

    private sealed class NullLog : ILogSink
    {
        public void Log(LogLevel level, string message, Exception? exception = null)
        {
        }
    }

    private sealed class NoStartup : IStartupManager
    {
        public bool IsSupported => false;

        public bool IsEnabled() => false;

        public void Repair()
        {
        }

        public void SetEnabled(bool enabled)
        {
        }
    }

    private sealed class NoKeyboard : IKeyboardDeviceFactory
    {
        public Task<IKeyboardDevice?> FindAsync(CancellationToken ct = default) => Task.FromResult<IKeyboardDevice?>(null);
    }

    private sealed class Console : IConsoleSession
    {
        public bool IsActive => true;
    }

    private sealed class NoHelper : IHelperRunner
    {
        public Task<HelperOutcome> RunAsync(string program, string input, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new HelperOutcome { Missing = true });
    }
}
