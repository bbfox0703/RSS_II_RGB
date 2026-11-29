using System.Text.Json;
using RSS_II_RGB.Core;
using RSS_II_RGB.Core.Logging;

namespace RSS_II_RGB.App.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rss_settings_" + Guid.NewGuid().ToString("N"));
    private readonly ListLog _log = new();

    private string FilePath => Path.Combine(_dir, AppConstants.SettingsFileName);

    public SettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static AppSettings Parse(string json)
        => JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings)!;

    private string[] SetAsideFiles() => Directory.GetFiles(_dir, "*" + AppConstants.CorruptFileInfix + "*");

    [Fact]
    public void Defaults_AreValid() => Assert.False(new AppSettings().Normalize());

    [Theory]
    [InlineData("""{"GlobalColorHex": null}""")]
    [InlineData("""{"GlobalColorHex": "red"}""")]
    [InlineData("""{"PercentThresholds": null}""")]
    [InlineData("""{"PercentThresholds": [1e30, 60, 90]}""")]
    [InlineData("""{"TempThresholds": [1]}""")]
    [InlineData("""{"BrightnessPercent": 1e999}""")]
    [InlineData("""{"AudioSensitivity": -1}""")]
    [InlineData("""{"GifCrop": [1, 2]}""")]
    [InlineData("""{"GifCrop": null}""")]
    [InlineData("""{"Zones": null}""")]
    [InlineData("""{"Zones": [null]}""")]
    [InlineData("""{"Zones": [{"KeyIndices": null}]}""")]
    [InlineData("""{"Zones": [{"KeyIndices": [2147483647, -1]}]}""")]
    [InlineData("""{"Zones": [{"KeyIndices": [1], "ColorHex": null}]}""")]
    public void Normalize_ReplacesWhatTheAppCannotUse(string json)
    {
        AppSettings s = Parse(json);

        Assert.True(s.Normalize());
        Assert.False(s.Normalize());
        Assert.Equal(3, s.PercentThresholds.Select(v => (decimal)v).Count());
        Assert.Equal(3, s.TempThresholds.Select(v => (decimal)v).Count());
        Assert.InRange(s.BrightnessPercent, 0, 100);
        Assert.All(s.Zones.Select(ZoneMapping.ToZone), z => Assert.NotEmpty(z.KeyIds));
    }

    [Fact]
    public void Normalize_KeepsTheUsableKeysOfAZone_AndBoundsTheZones()
    {
        AppSettings s = Parse("""{"Zones": [{"KeyIds": [5, -1, 5, 2147483647, 255, 256]}]}""");
        s.Normalize();
        Assert.Equal(new[] { 5, 255 }, Assert.Single(s.Zones).KeyIds);

        s.Zones = Enumerable.Range(0, AppConstants.MaxZones + 5).Select(_ => new ZoneSetting { KeyIds = new[] { 1 } }).ToList();
        Assert.True(s.Normalize());
        Assert.Equal(AppConstants.MaxZones, s.Zones.Count);
    }

    [Theory]
    [InlineData("\"Plasma\"", "Rainbow", "Solid")]
    [InlineData("99", "Rainbow", "Solid")]
    [InlineData("\"99\"", "Rainbow", "Solid")]
    [InlineData("null", "Rainbow", "Solid")]
    [InlineData("{\"a\": [1]}", "Rainbow", "Solid")]
    [InlineData("\"Wave\"", "Wave", "Wave")]
    public void AnUnknownEffect_FallsBack_AndTheRestOfTheFileIsKept(string value, string global, string zone)
    {
        AppSettings s = Parse("{\"GlobalEffect\": " + value + ", \"BrightnessPercent\": 42, "
                              + "\"Zones\": [{\"KeyIndices\": [1], \"Effect\": " + value + "}]}");

        Assert.Equal(global, s.GlobalEffect.ToString());
        Assert.Equal(42, s.BrightnessPercent);
        Assert.Equal(zone, Assert.Single(s.Zones).Effect.ToString());
    }

    [Fact]
    public async Task ZonesByLedIndex_BecomeZonesByKeyId_AndAreWrittenThatWay()
    {
        File.WriteAllText(FilePath, """{"Zones": [{"KeyIndices": [0, 1, 106], "Effect": "Wave"}]}""");
        await using (var service = new SettingsService(_log, FilePath))
        {
            Assert.Equal(new[] { 0x00, 0x01, 0xB4 }, Assert.Single(service.Settings.Zones).KeyIds);
            service.Save();
        }

        Assert.DoesNotContain("KeyIndices", File.ReadAllText(FilePath));
        Assert.Empty(_log.Lines);
        Zone zone = ZoneMapping.ToZone(Assert.Single(new SettingsService(_log, FilePath).Settings.Zones));
        Assert.Equal(new byte[] { 0x00, 0x01, 0xB4 }, zone.KeyIds);
        Assert.Equal(EffectChoice.Wave, zone.Effect);
    }

    [Fact]
    public async Task EverySetting_SurvivesASaveAndALoad()
    {
        await using (var service = new SettingsService(_log, FilePath))
        {
            service.Settings.GlobalEffect = EffectChoice.Gif;
            service.Settings.AudioLayout = AudioLayoutChoice.Bars;
            service.Settings.MetricLayout = MetricLayoutChoice.Diagonal;
            service.Settings.Zones.Add(new ZoneSetting
            {
                KeyIds = new[] { 3 }, Effect = EffectChoice.Audio, AudioMode = AudioZoneMode.SolidRainbow,
            });
            service.Save();
        }

        AppSettings s = new SettingsService(_log, FilePath).Settings;
        Assert.Equal((EffectChoice.Gif, AudioLayoutChoice.Bars, MetricLayoutChoice.Diagonal),
                     (s.GlobalEffect, s.AudioLayout, s.MetricLayout));
        Assert.Equal((EffectChoice.Audio, AudioZoneMode.SolidRainbow), (s.Zones[0].Effect, s.Zones[0].AudioMode));
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task ABurstOfSaves_WritesTheLastState_AndLeavesNoTempFile()
    {
        var service = new SettingsService(_log, FilePath);
        for (int i = 0; i <= 100; i++)
        {
            service.Settings.BrightnessPercent = i;
            service.Save();
        }
        Assert.False(File.Exists(FilePath)); // the first write waits for the delay

        await service.DisposeAsync();
        Assert.Equal(100, Parse(File.ReadAllText(FilePath)).BrightnessPercent);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task ASaveAfterTheWriterWentIdle_IsWritten()
    {
        await using var service = new SettingsService(_log, FilePath);
        service.Save();
        await Task.Delay(AppConstants.SettingsSaveDelay * 4, TestContext.Current.CancellationToken);
        service.Settings.BrightnessPercent = 7;
        service.Save();
        await Task.Delay(AppConstants.SettingsSaveDelay * 4, TestContext.Current.CancellationToken);

        Assert.Equal(7, Parse(File.ReadAllText(FilePath)).BrightnessPercent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"GlobalEffect": "Wave", "Zones": [{"KeyInd""")]
    [InlineData("""{"BrightnessPercent": "bright"}""")]
    public async Task AnUnreadableFile_IsSetAside_NotOverwritten(string content)
    {
        File.WriteAllText(FilePath, content);
        await using (var service = new SettingsService(_log, FilePath))
        {
            service.Save();
        }

        Assert.Equal(content, File.ReadAllText(Assert.Single(SetAsideFiles())));
        Assert.False(Parse(File.ReadAllText(FilePath)).Normalize());
        Assert.Single(_log.Lines);
    }

    [Fact]
    public async Task AFileThatCannotBeOpened_IsNeverReplaced()
    {
        const string Content = """{"BrightnessPercent": 11}""";
        File.WriteAllText(FilePath, Content);
        using (File.Open(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await using var service = new SettingsService(_log, FilePath);
            service.Save();
        }

        Assert.Equal(Content, File.ReadAllText(FilePath));
        Assert.Contains(_log.Lines, l => l.StartsWith("Error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedWrite_IsLogged_AndTheOldFileStays()
    {
        const string Content = """{"BrightnessPercent": 11}""";
        File.WriteAllText(FilePath, Content);
        var service = new SettingsService(_log, FilePath);
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            service.Settings.BrightnessPercent = 99;
            service.Save();
            await service.DisposeAsync();
        }

        Assert.Equal(Content, File.ReadAllText(FilePath));
        Assert.Single(_log.Lines);
    }

    private sealed class ListLog : ILogSink
    {
        public List<string> Lines { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            lock (Lines)
            {
                Lines.Add($"{level}: {message}");
            }
        }
    }
}
