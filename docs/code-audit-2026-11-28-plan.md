# Code Audit 計畫 — 2026-11-28

> 範圍：`dev` 分支（HEAD `a838070`），排除唯讀的 `vendor/`。
> 本文件只做**模組拆分與審查規劃**，未修改任何程式碼。
> 「初步線索」一欄是掃描時注意到、**尚未查證**的疑點，審查時需逐一確認或排除，不能直接當成 finding。

## 0. 專案概觀

| 項目 | 內容 |
| --- | --- |
| 產品 | ASUS ROG Strix Scope II (RX/NX) 鍵盤 RGB 控制器，系統匣常駐 |
| 核心概念 | 鍵盤當作 107‑pixel 顯示器：軟體 render loop → layered compositor → HID Direct 封包串流 |
| 技術棧 | .NET 10、Avalonia 11.3（CLAUDE.md 寫 12，實際 11.3.17）、CommunityToolkit.Mvvm、Native AOT trimmed |
| 程序拓樸 | 1 個 AOT 主程式 + 2 個 non‑AOT helper（`SensorsHost` 串流、`GifBakeHost` one‑shot） |
| 規模 | `src/` + `tests/` + `tools/` 約 8.7k 行（85 個 `.cs`/`.axaml`/`.csproj`） |
| 測試 | 僅 `RSS_II_RGB.Core.Tests`（8 個檔案，約 800 行）；App / Windows / helpers 無測試 |

### 專案依賴圖

```
                 ┌──────────────────────────── RSS_II_RGB.App (AOT, WinExe) ───────────────────────────┐
                 │  ProjectReference: Core, Windows    MSBuild target: build+copy SensorsHost/GifBakeHost │
                 └───────────────┬───────────────────────────────┬──────────────────────────────────────┘
                                 │                               │ Process.Start
        ┌────────────────────────▼──────┐        ┌───────────────▼───────────────┐
        │ RSS_II_RGB.Windows (Win32 P/I) │        │ SensorsHost (non-AOT, NAudio) │──named pipe──► Windows/NamedPipeSensorFeed
        └────────────────────────┬──────┘        │ GifBakeHost (non-AOT, Magick) │──.kbanim + stdout JSON──► App/GifImportService
                                 │               └───────────────┬───────────────┘
                        ┌────────▼────────────────────────────────▼──┐
                        │ RSS_II_RGB.Core (純邏輯 + 介面 + IPC 合約)   │◄── tests/RSS_II_RGB.Core.Tests
                        └─────────────────────────────────────────────┘
```

## 1. 拆分總覽

拆成 **6 個功能區塊**。每塊有明確的檔案範圍與對外合約，可以平行審查；跨區塊的合約（§8）由兩邊的審查者各自從自己那一側確認。

| # | 區塊 | 主要專案 | 約行數 | 既有測試 | 風險等級 |
| --- | --- | --- | --- | --- | --- |
| A | 裝置通訊與鍵盤輸入 | Core/Device·Layout·Input、Windows | ~1,180（+ POC 491） | 有（~250 行） | **高**（硬體 I/O、unmanaged callback） |
| B | 渲染引擎與效果合成 | Core/Engine·Effects·Rendering | ~1,440 | 有（~440 行） | 中（熱路徑、跨執行緒交接） |
| C | 感測器子系統（SensorsHost IPC） | SensorsHost、Core/Ipc·Sensors、Windows pipe、App/SensorService | ~1,100 | **無** | **高**（跨程序、WASAPI 自癒、COM 回呼） |
| D | GIF 匯入與 `.kbanim` 管線 | GifBakeHost、Core/Animation、App/GifImport* | ~960 | 部分（KbAnim） | 中（不受信任的輸入檔） |
| E | App 主機、狀態、持久化與平台服務 | App（其餘）、Windows 的 log/startup/language | ~2,500 | **無** | **高**（生命週期、執行緒安全、規則遵循） |
| F | 建置、發佈與 CI | csproj/slnx、build.ps1/.cmd、release.yml | ~450 | — | 低–中（供應鏈、AOT 警告把關） |

---

## 2. 區塊 A — 裝置通訊與鍵盤輸入

**職責**：找到鍵盤的 HID 控制介面、把 `LedFrame` 編成 Direct 封包寫出、讀取韌體資訊；以 `WH_KEYBOARD_LL` 全域 hook 把 scan code 轉成 LED index。

**檔案範圍**

| 層 | 檔案 |
| --- | --- |
| Core 介面 / 資料 | `src/RSS_II_RGB.Core/Device/IKeyboardDevice.cs`、`Device/DirectProtocol.cs`、`Layout/KeyboardProfile.cs`、`Layout/ScopeIILayout.cs`、`Input/IKeyboardHook.cs`、`Input/KeyEvent.cs`、`Input/ScancodeMap.cs`、`Input/ScancodeResolver.cs`、`CoreConstants.cs`（協定常數部分） |
| Win32 實作 | `src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs`、`Win32KeyboardHook.cs`、`Interop/NativeMethods.cs`、`Interop/NativeMethods.Hook.cs`、`WindowsConstants.cs` |
| POC（參考用） | `tools/ScopeIIProbe/Program.cs`（使用 vendored hidapi，僅供驗證） |
| 測試 | `DirectProtocolTests.cs`、`ScancodeMapTests.cs`、`ScopeIILayoutTests.cs` |

**對外合約**：`IKeyboardDeviceFactory.FindAsync`、`IKeyboardDevice.WriteFrameAsync/ReadInfoAsync/DisposeAsync`、`IKeyboardHook.KeyChanged`（在 hook 執行緒觸發）、`KeyboardProfile`（被 B、E 使用）。

**審查重點**
1. `[LibraryImport]` 簽章、blittable struct 佈局（`SP_DEVICE_INTERFACE_DATA`、`HIDP_CAPS`、`KBDLLHOOKSTRUCT` 偏移 4/8）是否與 Win32 定義一致（x64）。
2. Direct 封包格式（65 bytes、15 LEDs/packet、`0xC0 0x81`）與 `vendor/openrgb` TUF 驅動比對；最後一個 packet 的邊界處理。
3. `ReadFile` 保留 report‑id 的 `+1` 偏移是否正確套用在所有讀取點。
4. `[UnmanagedCallersOnly] HookProc` 內的例外處理：任何例外逃出 unmanaged callback 都會直接讓程序崩潰。
5. Hook 執行緒生命週期：`_threadId` / `_hook` 跨執行緒讀寫的可見性、`StopAsync` 與 `MessageLoop` 啟動的競態。
6. SafeHandle 使用與釋放，`SetupDiDestroyDeviceInfoList` / `HidD_FreePreparsedData` 在所有路徑都有呼叫。
7. Scancode 對應表完整性（extended key、Pause/PrtSc 等特殊鍵）。

**初步線索（待查證）**
- `WriteFile` / `ReadFile` 為同步、非 overlapped 且無逾時：裝置不回應時，`ReadInfoAsync` 可能讓 lifecycle 永久卡住；`WriteFrameAsync` 可能讓 engine 執行緒卡住。
- `StartAsync` 在 `SetWindowsHookExW` 失敗（`_hook == 0`）時仍回傳成功，呼叫端（`KeyboardController`）未檢查 `IsInstalled`。
- `static _instance` 假設同一時間只有一個 hook 實例；重連時新舊實例的交替順序需確認。
- Factory 對所有支援的 PID 都回傳 `ScopeIILayout.Profile`，PID→profile 對應寫死。

---

## 3. 區塊 B — 渲染引擎與效果合成

**職責**：~32–40 FPS render loop、按鍵事件消化（含 auto‑repeat 過濾）、多層 compositor（mask + blend + z‑order）、所有效果層的產生邏輯。

**檔案範圍**

| 類別 | 檔案 |
| --- | --- |
| Engine | `src/RSS_II_RGB.Core/Engine/RenderEngine.cs` |
| 合成 | `Effects/Compositor.cs`、`Effects/IEffectLayer.cs`、`Effects/EffectPrimitives.cs` |
| 效果層 | `Effects/Layers/BaseLayers.cs`、`ReactiveLayers.cs`、`StarlightLayer.cs`、`SensorLayers.cs`、`MetricLayers.cs`、`GifLayer.cs` |
| 基礎型別 | `Rendering/LedFrame.cs`、`Rendering/Rgb.cs` |
| 測試 | `CompositorTests.cs`、`EffectLayerTests.cs`、`AudioBarsLayerTests.cs`、`RgbTests.cs` |

**對外合約**：`RenderEngine.SetEffectLayers`（任意執行緒呼叫，engine 執行緒套用）、`EnqueueKeyEvent`（hook 執行緒）、`RunAsync` 結束即代表裝置遺失（E 依賴此語意）；`SensorState` 讀取（來自 C）；`KbAnim` 讀取（來自 D）。

**審查重點**
1. 跨執行緒交接：`volatile _pendingLayers` 的 swap 語意，layer 物件本身是否被 UI 執行緒與 engine 執行緒同時存取。
2. Blend 模式（Normal / Additive / Multiply / Max / Over）的數學正確性與飽和處理；「Over 時黑色視為透明」的規則在所有層一致。
3. 熱路徑配置：每 frame 是否有 LINQ、closure、陣列配置（GC 壓力會造成掉 frame）。
4. 時間處理：`TimeSpan` / `Stopwatch` 長時間運行（數天）後的精度與溢位（例如 `int` 毫秒）。
5. `_heldKeys` auto‑repeat 過濾：key‑up 遺失（鎖定畫面、hook 重裝）時是否會卡住。
6. 效果層的邊界：mask 長度與 `LedCount` 不一致、`KbAnim` grid 與 matrix 尺寸不一致、感測值為 `NaN` 時的行為。
7. 每次 UI 變更都 `Rebuild()` 重建所有 layer：有狀態的層（Starlight、Ripple、Breathing 相位）是否因此重置、產生閃爍。

**初步線索（待查證）**
- `RenderEngine.DisposeAsync` 會 dispose 外部傳入的 device，與 `KeyboardController.TeardownConnectionAsync` 的 dispose 責任重疊。
- `Task.Delay` 受 Windows timer 解析度（~15.6 ms）限制，README 已記錄實際 ~32 FPS — 確認沒有累積漂移。

---

## 4. 區塊 C — 感測器子系統（SensorsHost IPC）

**職責**：non‑AOT helper 程序收集 CPU/Mem/GPU（NVML）與 WASAPI loopback 音訊 FFT，以 JSON lines 經 named pipe 串流給主程式；主程式端重連、寫入共享的 `SensorState`。

**檔案範圍**

| 端 | 檔案 |
| --- | --- |
| Helper 程序 | `src/RSS_II_RGB.SensorsHost/Program.cs`、`AudioProvider.cs`、`SystemMetricsProvider.cs`、`ISensorProvider.cs`、`RSS_II_RGB.SensorsHost.csproj` |
| 合約 | `src/RSS_II_RGB.Core/Ipc/SensorContracts.cs`、`CoreConstants.cs`（`SensorPipeName`） |
| 主程式端 | `src/RSS_II_RGB.Windows/NamedPipeSensorFeed.cs`、`src/RSS_II_RGB.Core/Sensors/SensorState.cs`、`src/RSS_II_RGB.App/SensorService.cs` |
| 測試 | **無** |

**對外合約**：`SensorSample` JSON schema（source‑generated `SensorJsonContext`）、pipe 名稱 `\\.\pipe\RSS_II_RGB.sensors`、helper 參數 = 父程序 PID；`SensorState` 的讀取 API（被 B 的 Sensor/Metric 層使用）。

**審查重點**
1. **AudioProvider 自癒**：`RecordingStopped`、`IMMNotificationClient` 回呼（COM 執行緒）、1 Hz `Poll` watchdog 三條路徑的鎖順序（`_captureLock` vs `_gate`）與重入；USB DAC 選擇性暫停情境（參考 commit `a838070`）。
2. FFT / band 計算正確性：取樣率變更、mono/stereo、float vs PCM 格式、auto‑gain 與 silence gate 的數值穩定性。
3. NVML 載入失敗、無 NVIDIA GPU、`GetSystemTimes` 首次取樣的處理。
4. Pipe 安全性：server 未設 ACL、未驗證 client；本機其他程序可搶先建立同名 pipe（pipe squatting）餵假資料給主程式，或搶連線讓主程式收不到資料。
5. 程序生命週期：parent‑PID watchdog、helper crash 後主程式是否重新啟動 helper、殘留 helper 佔住 `maxInstances: 1` 的 pipe。
6. 例外吞噬：多處裸 `catch`，確認不會把持續性故障變成靜默的忙碌迴圈。

**初步線索（待查證）**
- `SensorService` 只在 `Start()` 啟動一次 helper；helper crash 後 `NamedPipeSensorFeed` 會無限重連，但沒有人重新啟動 helper。
- `LocateHelper` 的 dev fallback 用 `baseDir.Replace("RSS_II_RGB.App", ...)` 字串替換，路徑中若出現該字串多次會出錯（GifImportService 也一樣）。
- SensorsHost 未帶 PID 參數時會永久運行。
- `ServeOneClientAsync` 每 33 ms 對每個 sample 各做一次 serialize + `WriteLineAsync`（AutoFlush），client 很慢時的 back‑pressure 行為。

---

## 5. 區塊 D — GIF 匯入與 `.kbanim` 管線

**職責**：選檔 → 4:1 裁切視窗 → 啟動 non‑AOT `GifBakeHost`（Magick.NET）解碼、裁切、縮到 24×6 → 寫出 `.kbanim` → 主程式載入並由 `GifLayer` 播放。

**檔案範圍**

| 端 | 檔案 |
| --- | --- |
| Helper 程序 | `src/RSS_II_RGB.GifBakeHost/Program.cs`、`RSS_II_RGB.GifBakeHost.csproj` |
| 合約 / 格式 | `src/RSS_II_RGB.Core/Ipc/GifBakeContracts.cs`、`src/RSS_II_RGB.Core/Animation/KbAnim.cs` |
| 主程式端 | `src/RSS_II_RGB.App/GifImportService.cs`、`GifCropWindow.axaml(.cs)`；`MainViewModel.ImportGifAsync/LoadGifAnimation`（與 E 共用） |
| 播放端 | `Core/Effects/Layers/GifLayer.cs`（由 B 審查渲染部分，D 審查格式假設） |
| 測試 | `KbAnimTests.cs` |

**對外合約**：`GifBakeRequest` JSON 檔（argv[0]）、stdout 最後一行 `GifBakeResult` JSON、`--preview <gif> <png>` 模式、`.kbanim` v1 二進位格式。

**審查重點**
1. `.kbanim` 解析的健壯性：`KbAnim.Load` 處理截斷檔、`cols*rows` 為 0、frame 數極大（最多 65,535 × 每 frame 配置）——檔案位於使用者可寫入的 `%LOCALAPPDATA%`。
2. 寫入的原子性：bake 直接 `File.Create` 覆寫 `current.kbanim`，中途失敗會留下半個檔案，下次啟動載入失敗。
3. 資源上限：超大 / 惡意 GIF 對 Magick.NET 的記憶體與時間消耗；helper 程序**無逾時**。
4. 「AOT app 從不解碼 GIF」的設計宣稱 vs `LoadFirstFrameAsync` 先用 Avalonia `Bitmap` 直接開啟使用者 GIF（在主程序內解碼不受信任的影像）。
5. 裁切座標：UI 座標 → 影像像素的縮放、4:1 鎖定比例的捨入、`ClampCrop` 的邊界（`iw - x` 為 0 的情況）。
6. 暫存檔（`%TEMP%` 的 request JSON / preview PNG）清理與命名。
7. `cols`/`rows` 以 `byte` 寫入：request 若指定 >255 會被截斷。

---

## 6. 區塊 E — App 主機、狀態、持久化與平台服務

**職責**：程序進入點（single‑instance Mutex、語言偵測）、Avalonia 組成根、`KeyboardController`（連線生命週期 + z‑band 圖層組合）、MainViewModel / Zone Editor、設定持久化、系統匣、開機自啟、日誌。

**檔案範圍**

| 子區 | 檔案 |
| --- | --- |
| 進入點 / 組成根 | `src/RSS_II_RGB.App/Program.cs`、`App.axaml(.cs)`、`AppConstants.cs`、`app.manifest` |
| 控制器 | `KeyboardController.cs`、`MetricLayouts.cs`、`AudioBarRows.cs`、`EffectChoice.cs`、`AudioLayoutChoice.cs`、`Zone.cs` |
| UI / MVVM | `MainViewModel.cs`、`MainWindow.axaml(.cs)`、`ZoneEditorViewModel.cs`、`ZoneEditorWindow.axaml(.cs)`、`KeyVM.cs`、`EnumDisplayConverter.cs`、`TrayIconManager.cs`、`L.cs` |
| 持久化 | `AppSettings.cs`、`SettingsService.cs` |
| 平台服務 | `src/RSS_II_RGB.Windows/RotatingFileLogSink.cs`、`Win32StartupManager.cs`、`Win32UiLanguageProvider.cs`；Core 介面 `Logging/ILogSink.cs`、`Startup/IStartupManager.cs`、`Localization/*` |
| 測試 | **無** |

**對外合約**：消費 A（device/hook）、B（RenderEngine/layers）、C（SensorService）、D（GifImportService）；擁有 z‑band 規格（`docs/ARCHITECTURE.md` 表格）與 `settings.json` schema。

**審查重點**
1. **生命週期 / 關機**：`App.OnShutdownRequested` 是 `async void`，Avalonia 不會等待它——確認關機時 engine、hook、HID handle、helper 程序是否真的釋放。
2. **執行緒安全**：`KeyboardController.Rebuild()` 同時被 UI 執行緒（`Apply`）與 lifecycle 執行緒（連線時）呼叫；`_globalEffect`、`_zones`、`Enable*` 等欄位無同步，連線瞬間可能套用到不一致的狀態。
3. **持久化**：`SettingsService.Save()` 在 UI 執行緒同步寫檔、每次 slider 變動都寫（規則 3 Async everywhere）；非原子寫入，crash 時檔案損毀 → `Load` 靜默回到預設值。
4. 設定遷移（舊的 `EffectChoice.Reactive/Audio/Starlight/CpuTemp`）與數值範圍驗證（閾值、倍率、亮度、`GifCrop` 長度）。
5. Single instance：Mutex 名稱的 session 範圍（`Local\` vs `Global\`）、show‑window `EventWaitHandle` 的建立時機與 race。
6. 開機自啟：Run key 的路徑引號、`--minimized` 參數。
7. 本地化：`L.cs` 中英文 key 完整性、格式字串參數數量一致。
8. 平台抽象（規則 4）：`KeyboardController` 直接 `new Win32KeyboardDeviceFactory()` / `new Win32KeyboardHook()`，而非透過介面注入。

**初步線索（待查證）**
- **規則 6**：`RotatingFileLogSink` 把 `rss.log`、`rss.N.log` 直接寫在 `Logs\` 根目錄，CLAUDE.md 要求「Root `Logs/` has only subfolders, no loose files」。
- **規則 7**：`"settings.json"`、`"RSS_II_RGB"`、`"Logs"`、`"rss.log"`、`"anims"`、`"current.kbanim"`、helper 子目錄與 exe 名稱散落在各檔案，未集中到 `AppConstants` / `WindowsConstants`。
- `RotatingFileLogSink.RotateIfNeeded` 中 `File.Move/Delete` 失敗會從 `Log()` 拋出，或讓 `_writer` 永久為 null（日誌靜默停止）。
- `KeyboardController.DisposeAsync` dispose 了不屬於它的共享 `ILogSink`。

---

## 7. 區塊 F — 建置、發佈與 CI

**檔案範圍**：`RSS_II_RGB.slnx`、所有 `*.csproj`（特別是 App 的 `BuildAndCopySensorsHost` / `BuildAndCopyGifBakeHost` target）、`build.ps1`、`build.cmd`、`.github/workflows/release.yml`、`.gitignore`、`vendor/update_vendors.ps1`。

**審查重點**
1. AOT / trim 警告把關：`build-test` job 只做 JIT build，AOT 警告只在 `release` job 才會出現；是否應有 `TreatWarningsAsErrors` 或在 CI 跑一次 AOT publish。
2. 供應鏈：Actions 以 tag 而非 commit SHA 釘選；`permissions: contents: write` 設在 workflow 層級，連 `build-test` job 也拿到寫入權限。
3. Helper 複製 target：`bin\$(Configuration)\net10.0-windows\**` glob 會把過期檔案一併帶進發佈包；`Build;Publish` 兩次觸發的重複建置。
4. 發佈包內容：`.pdb` 移除只在 `build.ps1` 做，CI 的 zip 沒有做；helper 需要 .NET 10 Runtime 的使用者告知。
5. 文件漂移：CLAUDE.md 寫 Avalonia 12，csproj 實際為 11.3.17。

---

## 8. 跨區塊合約（需兩側共同確認）

| 合約 | 生產者 → 消費者 | 檢查點 |
| --- | --- | --- |
| `IKeyboardDevice` / 寫入失敗語意 | A → B → E | 寫入例外 = 裝置遺失；engine 結束 = 重連 |
| `KeyEvent` 經 `ConcurrentQueue` | A（hook 執行緒）→ B（engine 執行緒） | `KeyIndex = -1` 的處理、時間戳來源 |
| `KeyboardProfile` | A → B、E | `LedCount`、matrix 尺寸、key 表順序 |
| `SensorSample` JSON / pipe | C（helper）→ C（app）→ B | schema 版本相容、`NaN`、band 數量 |
| `.kbanim` v1 + `GifBakeResult` | D（helper）→ D（app）→ B | grid 尺寸 vs matrix、版本欄位 |
| z‑band 優先序 | E → B | 與 `docs/ARCHITECTURE.md`、README 顯示優先序一致 |

## 9. 橫切審查面向（每個區塊都要套用）

| 面向 | 依據 |
| --- | --- |
| CLAUDE.md 規則 1–8 遵循 | 特別是規則 3（async）、4（平台抽象）、5（AOT‑safe）、6（log 路徑）、7（magic strings） |
| 執行緒模型 | UI / engine / hook / lifecycle / pipe pump / NAudio / COM 回呼共 7 種執行緒情境 |
| 例外處理 | 全專案大量裸 `catch { }`；區分「刻意的盡力而為」與「吞掉的錯誤」 |
| 資源釋放 | `IAsyncDisposable` 擁有權是否清楚，是否有重複 dispose |
| 不受信任輸入 | `settings.json`、`.kbanim`、使用者 GIF、named pipe 資料 |
| 測試缺口 | C、E 完全沒有測試；列出可在不動架構下補測的純邏輯 |

## 10. 執行建議

1. **平行度**：A–F 檔案範圍互不重疊（`MainViewModel` 的 GIF 部分、`GifLayer` 例外，已於各區塊標明分工），可同時派給 6 個審查者。
2. **優先順序**（若需序列化）：E → A → C → B → D → F（依「影響常駐穩定性」與「無測試保護」排序）。
3. **每個區塊的產出**：寫入 `docs/code-audit-2026-11-28-<區塊代號>.md`，每個 finding 包含：檔案:行號、嚴重度（Critical / High / Medium / Low / Nit）、觸發情境、建議修法、是否已在本計畫「初步線索」中。
4. **驗證規則**：依 CLAUDE.md 的 Workflow rules，審查中提出的修正須在完整 rebuild 並檢查建置輸出後才算完成；硬體相關 finding（A、C 的音訊裝置）需註明是否已在實機（Scope II RX、fw 01.00.13）重現。
5. **本計畫不包含**：`vendor/` 內容（唯讀）、效能 profiling 實測、UI 視覺設計審查。
