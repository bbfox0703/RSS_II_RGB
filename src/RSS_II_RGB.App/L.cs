using RSS_II_RGB.Core.Localization;

namespace RSS_II_RGB.App;

/// <summary>
/// UI string table. The language is chosen once at startup from the OS and never
/// changes during a session, so each string is just a language switch — no
/// ResourceManager, satellite assemblies, or reflection (AOT-safe). Brand names
/// (e.g. "Strix Scope II RGB") are intentionally not translated.
/// </summary>
internal static class L
{
    /// <summary>Set once at startup (see <see cref="Program"/>).</summary>
    public static AppLanguage Language { get; set; } = AppLanguage.English;

    private static bool Zh => Language == AppLanguage.TraditionalChinese;

    private static string S(string en, string zh) => Zh ? zh : en;

    // ----- Main window -----
    public static string EffectLabel => S("Effect", "效果");
    public static string OverlaysLabel => S("Overlays", "疊加層");
    public static string ReactiveOverlay => S("Reactive — keypress flare + ripple", "反應 — 按鍵閃光 + 漣漪");
    public static string StarlightOverlay => S("Starlight — twinkling stars over your effect", "星光 — 在效果之上閃爍的星星");
    public static string AudioOverlay => S("Audio reactive", "音訊反應");
    public static string AudioLayoutLabel => S("Audio layout", "音訊佈局");
    public static string AudioBarsBassFormat => S("Bass multiplier: {0:0.0}×", "低音倍率：{0:0.0}×");
    public static string AudioBarsMidFormat => S("Mid multiplier: {0:0.0}×", "中音倍率：{0:0.0}×");
    public static string AudioBarsTrebleFormat => S("Treble multiplier: {0:0.0}×", "高音倍率：{0:0.0}×");
    public static string PriorityHint =>
        S("Starlight layers just above the base; reactive above audio; system metrics on top.",
          "星光位於基礎效果之上；反應位於音訊之上；系統指標位於最上層。");
    public static string BrightnessFormat => S("Base effect brightness: {0:0}%", "基礎效果亮度：{0:0}%");
    public static string AudioSensitivityFormat => S("Audio sensitivity: {0:0.0}×", "音訊靈敏度：{0:0.0}×");
    public static string ColourLabel => S("Colour", "顏色");
    public static string ColorRed => S("Red", "紅");
    public static string ColorGreen => S("Green", "綠");
    public static string ColorBlue => S("Blue", "藍");
    public static string ColorCyan => S("Cyan", "青");
    public static string ColorMagenta => S("Magenta", "洋紅");
    public static string ColorWhite => S("White", "白");
    public static string MoreBelow => S("▼  More settings", "▼  還有更多設定");
    public static string ZoneEditorButton => S("Zone editor…", "區域編輯器…");

    // ----- GIF animation -----
    public static string GifLabel => S("GIF animation", "GIF 動畫");
    public static string GifImportButton => S("Import GIF…", "匯入 GIF…");
    public static string GifNone => S("No GIF imported.", "尚未匯入 GIF。");
    public static string GifImportedFormat => S("GIF: {0} ({1} frames)", "GIF：{0}（{1} 幀）");
    public static string GifProcessing => S("Processing GIF… please wait.", "正在處理 GIF…請稍候。");
    public static string GifReadyNote =>
        S(" — baked to the keyboard; the original GIF is no longer needed.",
          "（已烘焙到鍵盤；原始 GIF 已不再需要）");
    public static string GifImportFailedFormat => S("GIF import failed: {0}", "GIF 匯入失敗：{0}");
    public static string GifCancelButton => S("Cancel import", "取消匯入");
    public static string GifCancelled => S("GIF import cancelled.", "已取消匯入 GIF。");
    public static string GifUnreadable =>
        S("The imported GIF can no longer be read. Please import it again.", "先前匯入的 GIF 已無法讀取，請重新匯入。");

    public static string GifFailureText(GifFailure failure) => failure switch
    {
        GifFailure.NoLocalPath => S("the file is not on this computer.", "檔案不在這台電腦上。"),
        GifFailure.NotAGif => S("the file is not a GIF.", "這個檔案不是 GIF。"),
        GifFailure.TooLarge => S("the GIF is too large.", "GIF 太大。"),
        GifFailure.Damaged => S("the GIF is damaged.", "GIF 已損毀。"),
        GifFailure.TimedOut => S("it took too long.", "處理時間過長。"),
        GifFailure.HelperMissing => S("GifBakeHost is missing.", "找不到 GifBakeHost。"),
        GifFailure.RuntimeMissing => S("the .NET 10 Runtime is not installed.", "尚未安裝 .NET 10 Runtime。"),
        _ => S("see the log.", "請查看記錄檔。"),
    };

    public static string GifPickTitle => S("Choose a GIF", "選擇 GIF");
    public static string GifCropTitle => S("Select GIF region (4:1)", "選取 GIF 區域（4:1）");
    public static string GifCropHint =>
        S("Drag a box over the area to show on the keyboard. The box is locked to the keyboard's 4:1 shape.",
          "在要顯示到鍵盤的區域上拖曳方框。方框長寬比鎖定為鍵盤的 4:1。");
    public static string GifCropOk => S("Use this region", "使用此區域");
    public static string GifCropCancel => S("Cancel", "取消");
    public static string StartWithWindows =>
        S("Start with Windows (minimised to tray)", "開機自動啟動（最小化到系統匣）");
    public static string SystemMetricsHeader => S("System metrics (overlay)", "系統指標（疊加）");
    public static string ShowMetricBars => S("Show metric bars on the keyboard", "在鍵盤上顯示指標列");
    public static string LayoutLabel => S("Layout", "版面");
    public static string UtilisationThresholds =>
        S("Utilisation % thresholds (→ 1 / 2 / 3 / 4 cells)", "使用率 % 門檻（→ 1 / 2 / 3 / 4 格）");
    public static string GpuTempThresholds => S("GPU temperature °C thresholds", "GPU 溫度 °C 門檻");
    public static string MetricMappingHint =>
        S("CPU%→first group, Mem%→second, GPU%→third, GPU temp→last.",
          "CPU%→第一組，記憶體%→第二組，GPU%→第三組，GPU 溫度→最後。");
    public static string MainTip =>
        S("Tip: tick 'Reactive' and type — each key flares and ripples on top of your effect.",
          "提示：勾選「反應」並打字 — 每個按鍵會在你的效果之上閃光並擴散漣漪。");

    // ----- Zone editor -----
    public static string ZoneEditorTitle => S("Zone Editor", "區域編輯器");
    public static string ZoneEffectLabel => S("Zone effect", "區域效果");
    public static string AudioZoneModeTooltip => S("Audio zone mode", "音訊區域模式");
    public static string AssignToSelection => S("Assign to selection", "套用到選取");
    public static string SelectAll => S("Select all", "全選");
    public static string ClearSelection => S("Clear selection", "清除選取");
    public static string RemoveAllZones => S("Remove all zones", "移除所有區域");
    public static string ZoneEditorHint =>
        S("Click keys to toggle, or drag a box to select a range. Then pick an effect + colour and Assign.",
          "點擊按鍵切換，或拖曳方框選取範圍。接著選擇效果 + 顏色並套用。");
    public static string ZonesHeader => S("Zones", "區域");

    // ----- Status (main view model) -----
    public static string StatusConnecting => S("Connecting…", "連線中…");
    public static string StatusConnectedFormat =>
        S("Connected — {0}, firmware {1}", "已連線 — {0}，韌體 {1}");
    public static string StatusInUse =>
        S("Keyboard found, but another program is using it (close Armoury Crate / OpenRGB)",
          "找到鍵盤，但正被其他程式使用（請關閉 Armoury Crate / OpenRGB）");
    public static string StatusOtherSession =>
        S("Paused — this session is not the one at the computer", "已暫停 — 目前在電腦前的是另一個工作階段");
    public static string StatusSearching =>
        S("Searching for keyboard… (close Armoury Crate / OpenRGB)",
          "搜尋鍵盤中…（請關閉 Armoury Crate / OpenRGB）");

    // ----- Tray menu -----
    public static string TrayShow => S("Show", "顯示");
    public static string TrayExit => S("Exit", "結束");

    // ----- Zone row summary -----
    public static string ZoneSummary(string label, int count) =>
        Zh ? $"{label}（{count} 鍵）" : $"{label} on {count} key(s)";

    // ----- Enum display names -----
    public static string EffectName(EffectChoice e) => e switch
    {
        EffectChoice.Off => S("Off", "關閉"),
        EffectChoice.Solid => S("Solid", "純色"),
        EffectChoice.Breathing => S("Breathing", "呼吸"),
        EffectChoice.Rainbow => S("Rainbow", "彩虹"),
        EffectChoice.Wave => S("Wave", "波浪"),
        EffectChoice.Reactive => S("Reactive", "反應"),
        EffectChoice.CpuTemp => S("CPU temp", "CPU 溫度"),
        EffectChoice.GpuTemp => S("GPU temp", "GPU 溫度"),
        EffectChoice.Audio => S("Audio", "音訊"),
        EffectChoice.Gif => S("GIF", "GIF 動畫"),
        EffectChoice.Starlight => S("Starlight", "星光"),
        _ => e.ToString(),
    };

    public static string MetricLayoutName(MetricLayoutChoice m) => m switch
    {
        MetricLayoutChoice.FunctionRow => S("Function row", "功能列"),
        MetricLayoutChoice.Numpad => S("Numpad", "數字鍵盤"),
        MetricLayoutChoice.Diagonal => S("Diagonal", "對角線"),
        _ => m.ToString(),
    };

    public static string AudioModeName(AudioZoneMode a) => a switch
    {
        AudioZoneMode.Spectrum => S("Spectrum", "頻譜"),
        AudioZoneMode.SolidColor => S("Solid colour", "單色"),
        AudioZoneMode.SolidRainbow => S("Solid rainbow", "整區彩虹"),
        _ => a.ToString(),
    };

    public static string AudioLayoutName(AudioLayoutChoice a) => a switch
    {
        AudioLayoutChoice.Spectrum => S("Spectrum", "頻譜"),
        AudioLayoutChoice.Bars => S("Three-region bars", "三區長條"),
        _ => a.ToString(),
    };
}
