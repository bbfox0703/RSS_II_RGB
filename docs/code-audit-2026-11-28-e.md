# Code Audit — 區塊 E：App 主機、狀態、持久化與平台服務

> 依據：[`docs/code-audit-2026-11-28-plan.md`](code-audit-2026-11-28-plan.md) §6、§8、§9、§10。
> 基準：`dev` 分支 HEAD **`a838070`**（所有行號以此為準）。
> 方法：**純靜態審查**。本回合未修改任何程式碼、未派發 subagent、未讀取 `vendor/`。
> 審查日期：2026-11-28。

## 0. 範圍與限制

**已逐檔審查（區塊 E 檔案範圍）**

| 子區 | 檔案 |
| --- | --- |
| 進入點 / 組成根 | `App/Program.cs`、`App/App.axaml(.cs)`、`App/AppConstants.cs`、`App/app.manifest`、`App/RSS_II_RGB.App.csproj`（僅與 E 相關部分） |
| 控制器 | `App/KeyboardController.cs`、`MetricLayouts.cs`、`AudioBarRows.cs`、`EffectChoice.cs`、`AudioLayoutChoice.cs`、`Zone.cs` |
| UI / MVVM | `App/MainViewModel.cs`（GIF 部分只審狀態 / 持久化 / 執行緒面，格式假設歸 D）、`MainWindow.axaml(.cs)`、`ZoneEditorViewModel.cs`、`ZoneEditorWindow.axaml(.cs)`、`KeyVM.cs`、`EnumDisplayConverter.cs`、`TrayIconManager.cs`、`L.cs` |
| 持久化 | `App/AppSettings.cs`、`App/SettingsService.cs` |
| 平台服務 | `Windows/RotatingFileLogSink.cs`、`Windows/Win32StartupManager.cs`、`Windows/Win32UiLanguageProvider.cs`、`Windows/WindowsConstants.cs`（規則 7 對照）；Core `Logging/ILogSink.cs`、`Startup/IStartupManager.cs`、`Localization/*` |

**為確認跨區塊合約而唯讀參照（不在本區塊下結論）**：`Core/Engine/RenderEngine.cs`、`Core/Effects/EffectPrimitives.cs`（`KeyMask`）、`Core/Effects/Layers/*`（建構子預設 blend / z）、`Core/Layout/ScopeIILayout.cs`（key id 對照）、`Windows/Win32KeyboardHook.cs`、`Windows/Win32KeyboardDevice.cs`、`App/SensorService.cs`、`App/GifImportService.cs`、`docs/ARCHITECTURE.md`、`README.md`。

**分工邊界**：`MainViewModel.ImportGifAsync / LoadGifAnimation` 中，`.kbanim` 解析健壯性與 bake 原子性歸 D；本報告只看 UI 重入、例外路徑、設定持久化與在地化。`GifLayer` 渲染歸 B。

**限制**：Avalonia 11.3.17 的關機流程（`ShutdownRequested` / `Shutdown()` / 視窗 `Closing`）無法在本環境反組譯確認（PowerShell 處於 ConstrainedLanguage 模式，反射被拒）。相關 finding（E‑01、E‑02）的結論依據 `Avalonia.Controls.xml` 的官方文件註解與 Avalonia 11 lifetime 的已知設計推論，已標註「需實測」，並附上驗證步驟。

---

## 1. Finding 總覽

| ID | 嚴重度 | 標題 | 位置 | 在初步線索中 |
| --- | --- | --- | --- | --- |
| E‑01 | **High** | OS 登出 / 關機被系統匣攔截擋下，且被取消後程序變成殭屍 | `TrayIconManager.cs:77`、`App.axaml.cs:47` | 否 |
| E‑02 | Medium | 關機清理不可靠：`async void` 未被等待、後續 continuation 可能永不執行 | `App.axaml.cs:47-58`、`TrayIconManager.cs:111` | 否（審查重點 #1） |
| E‑03 | Medium | `settings.json` 內的 null / 超大數值讓啟動永久崩潰，且不留任何紀錄 | `MainViewModel.cs:178,190-201,208`、`Zone.cs:40` | 否（審查重點 #4） |
| E‑04 | Medium | 未驗證的 zone `KeyIndices` 讓 `Rebuild()` 拋例外 → 每 2 秒無限重連，或 UI 一有變更就崩潰 | `KeyboardController.cs:317-321` | 否 |
| E‑05 | Medium | 設定寫入非原子、每個 slider tick 都在 UI 執行緒同步寫檔、失敗靜默，損毀後被預設值覆寫 | `SettingsService.cs:22-50`、`MainViewModel.cs:401` | 否（審查重點 #3） |
| E‑06 | Medium | log 輪替失敗時例外從 `Log()` 拋出，日誌永久停止，還可能讓 lifecycle 迴圈死掉 | `RotatingFileLogSink.cs:65-88` | **是** |
| E‑07 | Medium | 沒有全域未處理例外的記錄；fire‑and‑forget task 的錯誤沒人觀察 | `Program.cs:33`、`App.axaml.cs:40`、`KeyboardController.cs:104` | 否 |
| E‑08 | Low | `DisposeAsync` 與 lifecycle 的競態：engine CTS 沒有連結到 lifecycle token（可能永遠卡住）、CTS 已 dispose 仍被 Cancel（ODE） | `KeyboardController.cs:143-149,191-198,414-415` | 否 |
| E‑09 | Low | `Rebuild()` 同時被 UI 與 lifecycle 執行緒呼叫，連線瞬間可能套用舊的設定 | `KeyboardController.cs:153,222-242`、`MainViewModel.cs:369-383` | 否（審查重點 #2） |
| E‑10 | Low | GIF 匯入沒有重入防護；`async void` 處理常式有未捕捉的例外路徑 | `MainWindow.axaml.cs:19-25`、`MainWindow.axaml:80` | 否 |
| E‑11 | Low | 規則 6：log 檔散落在 `Logs\` 根目錄 | `RotatingFileLogSink.cs:15,25,90` | **是** |
| E‑12 | Low | 規則 7：magic strings 沒有集中管理（另外兩個 Constants 檔的註解把規則編號寫錯） | 多處（見內文） | **是** |
| E‑13 | Low | 規則 4：`KeyboardController` 直接 new Win32 具體型別 | `KeyboardController.cs:11,27,110,144` | 否（審查重點 #8） |
| E‑14 | Low | `KeyboardController` dispose 了不屬於它、與其他元件共用的 `ILogSink` | `KeyboardController.cs:426` | **是** |
| E‑15 | Low | Single instance：show‑window 事件建立得太晚，第二次啟動可能被靜默吞掉 | `Program.cs:17-31`、`TrayIconManager.cs:117` | 否（審查重點 #5） |
| E‑16 | Low | 每個 session 一個 Mutex，多個登入 session 會同時驅動同一把鍵盤 | `AppConstants.cs:7-8`、`Win32KeyboardDevice.cs:33` | 否 |
| E‑17 | Low | 開機自啟只檢查值是否存在，exe 搬移後或在工作管理員停用後 UI 仍顯示「已啟用」 | `Win32StartupManager.cs:27-38` | 否（審查重點 #6） |
| E‑18 | Low | Hook 安裝失敗（`IsInstalled == false`）沒有被檢查，Reactive 靜默失效 | `KeyboardController.cs:144-146` | **是**（列於區塊 A） |
| E‑19 | Low | 裝置找得到但連線失敗時，每 2 秒重開裝置並記一筆含 stack 的 Error log | `KeyboardController.cs:160-181` | 否 |
| E‑20 | Low | 列舉值的反序列化接受整數；未知字串會讓「全部」設定重置 | `AppSettings.cs:8,26,38,61,66` | 否 |
| E‑21 | Low | 可同時開多個 Zone Editor，各自持有 zone 副本，彼此覆寫 | `MainWindow.axaml.cs:10-17`、`ZoneEditorViewModel.cs:43,92-96` | 否 |
| E‑22 | Low | 任何 UI 變更都重建整個 layer stack，有狀態的層因此重置，且拖曳時大量配置 | `MainViewModel.cs:359-402`、`KeyboardController.cs:255-345` | 否（跨 B #7） |
| E‑23 | Low | 規則 3：UI / engine 執行緒上還有其他同步 I/O；`InitializeAsync` 其實是同步方法 | `MainViewModel.cs:144-215,244`、`RotatingFileLogSink.cs:31-47` | 否（審查重點 #3） |
| E‑24 | Nit | 在地化缺口：英文錯誤訊息直接進入中文 UI、狀態字串寫死 "RX"、中文名稱重複 | `L.cs:91-92,135`、`MainViewModel.cs:267,285` | 否（審查重點 #7） |
| E‑25 | Nit | 以 `--minimized` 啟動時，視窗會先顯示再隱藏（閃一下） | `TrayIconManager.cs:51-63` | 否 |
| E‑26 | Nit | z‑band 在 zone 超過 1000 個時會重疊；zone 以 LED index 而非 KeyId 持久化 | `KeyboardController.cs:244-253,313-326`、`AppSettings.cs:59` | 否 |
| E‑27 | Nit | `Win32KeyboardHook.DisposeAsync` 從未被呼叫，`ManualResetEventSlim` 沒有被釋放 | `KeyboardController.cs:201-206` | 否 |

統計：High 1、Medium 6、Low 16、Nit 4（共 27 項）。

---

## 2. Findings 詳述

### E‑01 — OS 登出 / 關機被系統匣攔截擋下，且被取消後程序變成殭屍【High】

- **位置**：`src/RSS_II_RGB.App/TrayIconManager.cs:77-85`（`OnClosing`）、`TrayIconManager.cs:36`（`ShutdownMode.OnExplicitShutdown`）、`src/RSS_II_RGB.App/App.axaml.cs:31,47-58`
- **在初步線索中**：否
- **驗證狀態**：靜態推論，**需實測**（見最後的驗證步驟）

**觸發情境**
程式常駐系統匣、主視窗隱藏時（開機自啟的預設狀態），使用者登出、重新開機，或 Windows Update 要求重開機。

**根因分析**
1. Windows 送出 `WM_QUERYENDSESSION`。Avalonia 會把它轉成 lifetime 的 `ShutdownRequested`（`Avalonia.Controls.xml` 對 `IClassicDesktopStyleApplicationLifetime.ShutdownRequested` 的說明：*"On Windows this will be called when an OS Session (logout or shutdown) terminates. Cancelling the eventargs will block OS shutdown."*）。
2. `App.OnShutdownRequested`（`App.axaml.cs:47`）**無條件**開始拆除：`_tray.Dispose()`（系統匣圖示與 show‑event 一起消失）、`SensorService.DisposeAsync()`（helper 被 kill）、`KeyboardController.DisposeAsync()`。
3. 接著 Avalonia 嘗試關閉所有沒有 owner 的視窗（`WindowCloseReason.OSShutdown`）。`TrayIconManager.OnClosing` 只要不是從系統匣「結束」觸發（`_exiting == false`）就一律 `e.Cancel = true`。這段程式完全沒有看 `WindowClosingEventArgs.CloseReason`。
4. 隱藏的主視窗仍在 `desktop.Windows` 清單裡 → 關閉被取消 → lifetime 把整個 shutdown 標為取消 → `WM_QUERYENDSESSION` 回傳 FALSE → **Windows 顯示「此應用程式正在阻止登出 / 關機」**。
5. 如果使用者在那個畫面按「取消」（或是由其他應用程式造成的取消），程序會繼續存活，但第 2 步已經把所有東西拆掉：鍵盤不再被驅動、系統匣圖示消失、show‑event 已關閉（第二次啟動拿不到 handle，`Program.cs:26` 的 catch 讓它靜默結束），而 Mutex 仍被持有 → **無法從 UI 復原，只能用工作管理員結束**。

**影響**：每次登出 / 關機都會被擋（自啟的系統匣程式幾乎一直在跑）；如果關機被取消，就會留下殭屍程序。

**建議修法**
- `OnClosing` 改用 `WindowClosingEventArgs`，只有在 `CloseReason == WindowCloseReason.WindowClosing`（使用者按 X）且不是程式化關閉時才 `Cancel`；`OSShutdown` / `ApplicationShutdown` 一律放行。
- 不要在 `ShutdownRequested` 裡做「不可逆」的拆除（這個事件之後 shutdown 仍可能被取消）。把清理移到 `desktop.Exit`（真正確定要結束時才觸發），或是確認 `e.Cancel == false` 之後才拆除。
- 驗證步驟：在 `OnShutdownRequested` 與 `OnClosing` 加上 log 後登出；觀察是否出現阻擋畫面，以及 log 中 `CloseReason` 的值。

---

### E‑02 — 關機清理不可靠：`async void` 未被等待、後續 continuation 可能永不執行【Medium】

- **位置**：`App.axaml.cs:47-58`、`TrayIconManager.cs:104-112`、`KeyboardController.cs:409-427`、`SensorService.cs:101-121`
- **在初步線索中**：否（對應審查重點 #1）
- **硬體註記**：「鍵盤保留最後一幀」一點**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**觸發情境**：系統匣選單「結束」，或 OS 結束 session。

**根因分析**
1. `OnShutdownRequested` 是 `async void`，Avalonia 不會等它。遇到第一個未完成的 `await _sensorService.DisposeAsync()` 時，處理常式就返回 → lifetime 繼續 `Exit` → dispatcher 停止 → `Main` 返回 → 程序結束。
2. `await _sensorService.DisposeAsync()` **沒有** `ConfigureAwait(false)`，continuation 會 Post 回 Avalonia 的 `SynchronizationContext`。dispatcher 停止之後，Post 的工作不會再被處理 → **`_controller.DisposeAsync()` 很可能根本不會執行**（除非 SensorService 的 dispose 剛好同步完成）。
3. 系統匣「結束」走的是 `_desktop.Shutdown()`（`TrayIconManager.cs:111`），不是 `TryShutdown()`。依 XML 文件，`TryShutdown` 才明確說會經過 `ShutdownRequested`；`Shutdown()` 在 Avalonia 11 走的是 force 路徑，**很可能根本不會觸發 `ShutdownRequested`** → 完全沒有清理（需實測確認）。
4. 即使清理有執行，`KeyboardController.DisposeAsync` 在 `ConfigureAwait(false)` 之後於 thread pool 上進行，和程序結束互相競速。

**實際影響**：`SensorsHost` 不一定會被 kill（要靠 helper 端的 parent‑PID watchdog 收尾，屬區塊 C）；engine 可能在一幀寫到一半時被中止；hook / HID handle 由 OS 回收（影響小）。另外即使走「乾淨」路徑，`Win32KeyboardDevice.DisposeAsync`（`Win32KeyboardDevice.cs:283-287`）也只關 handle，不會把鍵盤切回韌體效果，所以結束程式後鍵盤會停在最後一幀（設計缺口）。

**建議修法**
- 在 `desktop.Exit`（同步事件）中做**有時限的同步等待**：`Task.WhenAll(sensor.DisposeAsync().AsTask(), controller.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2))`。兩者內部都已 `ConfigureAwait(false)`，不會 deadlock。
- 或者在 `ShutdownRequested` 中設 `e.Cancel = true` → 非同步清理 → 再呼叫 `Shutdown()`（必須搭配 E‑01 的修法，並且不能用在 OS 關機路徑）。
- 系統匣「結束」改走同一條清理路徑，不要依賴 `ShutdownRequested`。
- 考慮在 dispose 時送出「回到韌體效果」或全黑一幀（需 A 提供 API，且要實機驗證）。
- 驗證步驟：按系統匣「結束」後，看工作管理員裡 `RSS_II_RGB.SensorsHost.exe` 是否殘留，以及 log 是否有 "Render loop stopped"。

---

### E‑03 — `settings.json` 內的 null / 超大數值讓啟動永久崩潰，且不留任何紀錄【Medium】

- **位置**：`MainViewModel.cs:178`（→ `404-406`）、`MainViewModel.cs:190-201`、`MainViewModel.cs:208`、`Zone.cs:28,40`、`App.axaml.cs:40`
- **在初步線索中**：否（對應審查重點 #4、§9「不受信任輸入」）

**觸發情境**（以下 JSON 都是合法 JSON，可以成功反序列化）
- `"GlobalColorHex": null` → `TryParseColor(null)` → `s.Trim()` **NRE**（`MainViewModel.cs:406`）。
- `"PercentThresholds": null` / `"TempThresholds": null` → `.Length` **NRE**（`:190,196`）。
- `"PercentThresholds": [1e30, 60, 90]` → `(decimal)1e30` 拋 **OverflowException**（`:192`）。
- `"Zones": null` → `s.Zones.Select` **NRE**（`:208`）；`"ColorHex": null`（zone）→ `ZoneMapping.ParseRgb` → `hex.Trim()` **NRE**（`Zone.cs:40`）。

**根因分析**
- System.Text.Json source‑gen 預設不強制 nullable 註記（`RespectNullableAnnotations = false`），所以 null 會直接寫進非 nullable 屬性；`SettingsService.Load` 也沒有任何正規化或範圍驗證。
- `InitializeAsync` **不是** `async` 方法（`MainViewModel.cs:144` 回傳 `Task.CompletedTask`），例外會**同步**從 `App.OnFrameworkInitializationCompleted`（`App.axaml.cs:40`，`_ = viewModel.InitializeAsync()`）拋出 → Avalonia 啟動失敗 → 程序崩潰。
- 這時 log sink 已經建好，但沒有任何全域處理常式寫入（見 E‑07）。用 `--minimized` 自啟時使用者什麼都看不到。**每次啟動都會重現**，直到手動刪除 `settings.json`。

**建議修法**
- 在 `SettingsService.Load` 之後加一個 `AppSettings.Normalize()`：null → 預設值；數值 clamp 到 UI 範圍（亮度 0–100、靈敏度 0.5–4、倍率 0.3–3、門檻 0–100 / 0–120，且排序）；`GifCrop` 長度不是 0 或 4 就清掉；拒絕 NaN / ∞。
- `TryParseColor` / `ParseRgb` 接受 `string?`。
- `(decimal)` 轉型前先 clamp，或改用 `decimal.TryParse` 的語意。
- 搭配 E‑07 的全域例外記錄；啟動時如果設定套用失敗，退回預設值並記 log，不要崩潰。

---

### E‑04 — 未驗證的 zone `KeyIndices` 讓 `Rebuild()` 拋例外 → 每 2 秒無限重連，或 UI 一有變更就崩潰【Medium】

- **位置**：`KeyboardController.cs:315-321`；成因在 `AppSettings.cs:59`、`Zone.cs:28`（未驗證）；爆點在 `Core/Effects/EffectPrimitives.cs:87`（`new bool[max + 1]`）
- **在初步線索中**：否
- **硬體註記**：「鍵盤每 2 秒被重開」**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**觸發情境**：`settings.json` 的 zone 含有 `"KeyIndices": null`（→ `zone.KeyIndices.Count` NRE）、`[2147483647]`（→ `max + 1` 溢位成負數 → `OverflowException`），或 `[2000000000]`（→ 配置約 2 GB → `OutOfMemoryException`）。

**根因分析**
- 啟動時 engine 還是 null，所以 `SetZones`（`MainViewModel.cs:208`）裡的 `Rebuild()` 會直接 return，程式能正常起來。
- 連上鍵盤後，lifecycle 執行緒在 `KeyboardController.cs:153` 呼叫 `Rebuild()` → 拋例外 → 被 `:163` 的 catch 記成 "Keyboard connection failed" → teardown → 2 秒後重連 → 再拋一次……**無限循環**：鍵盤每 2 秒被開關一次，log 每 2 秒多一筆 stack trace。
- 已連線之後，UI 執行緒上任何 `Apply()` / `SetZones()` 都會在 `Rebuild()` 裡拋出 → RelayCommand / 屬性變更處理常式中的未處理例外 → **App 崩潰**。

**建議修法**
- 載入時用 `profile.LedCount` 過濾 `KeyIndices`（去掉 `< 0` 與 `>= LedCount` 的值、去重、null → 空陣列）；空 zone 直接丟掉。
- `Rebuild()` 包一層 try/catch：失敗時記 log，保留上一組 layer，不要讓例外中斷連線（B 端 `KeyMask.FromIndices` 也應拒絕超出範圍的 index — 交給 B 確認）。

---

### E‑05 — 設定寫入非原子、每個 slider tick 都在 UI 執行緒同步寫檔、失敗靜默，損毀後被預設值覆寫【Medium】

- **位置**：`SettingsService.cs:22-33`（`Save`）、`SettingsService.cs:35-50`（`Load`）、`MainViewModel.cs:401`、`ZoneEditorViewModel.cs:168`
- **在初步線索中**：否（審查重點 #3 已點出，本報告確認並補充後果）

**觸發情境 / 根因分析**
1. **非原子**：`File.WriteAllText` 會先截斷再寫入。寫到一半時遇到斷電、程序被 kill，或防毒軟體鎖檔造成 IOException，都會留下空檔或半截 JSON。
2. **寫入頻率**：Avalonia `Slider` 拖曳時每次 pointer move 都會更新 `Value` → `OnBrightnessPercentChanged` → `Apply()` → `Save()`。一秒可能有數十次「序列化 + 截斷 + 寫入」，全部在 **UI 執行緒同步**進行（違反規則 3），也讓 1. 的風險窗口暴增。
3. **靜默失敗**：`Save` 的 `catch { }` 不記 log；`SettingsService` 甚至沒有 `ILogSink`。
4. **損毀後的連鎖反應**：`Load` 的 `catch { }` 靜默回到 `new AppSettings()` → `InitializeAsync` 結尾的 `Apply()`（`MainViewModel.cs:209`）會立刻 `Save()`，**用預設值覆寫掉損毀的檔案**。使用者的 zones 與 GIF 設定永久遺失，也沒有任何備份或 log 可以追查。

**建議修法**
- 原子寫入：寫到 `settings.json.tmp` → `Flush(true)` → `File.Replace` / `File.Move(tmp, path, overwrite: true)`。
- Debounce：`Apply()` 只標記 dirty，由 250–500 ms 的計時器在背景（`Task.Run` + `File.WriteAllTextAsync`）儲存；結束時 flush 一次（搭配 E‑02）。序列化在 UI 執行緒做快照，寫檔放到背景。
- `Load` 解析失敗時，先把原檔改名為 `settings.json.corrupt-<時間戳>` 再用預設值，並記 Warning log。
- 注入 `ILogSink`，讓 `Save` 失敗時記一筆 log（可做節流）。

---

### E‑06 — log 輪替失敗時例外從 `Log()` 拋出，日誌永久停止，還可能讓 lifecycle 迴圈死掉【Medium】

- **位置**：`RotatingFileLogSink.cs:44`、`:65-88`（尤其 `:72-73` 先把 `_writer` 設成 null，`:79/:83/:85/:87` 可能拋出）；連鎖影響 `KeyboardController.cs:165,175-179`
- **在初步線索中**：**是**（查證屬實，且後果比線索描述更嚴重）

**觸發情境**：`rss.log` 達到 8 MB 時的下一次 `Log()`，剛好 `rss.1.log` 到 `rss.3.log` 中有檔案被其他程序開啟且沒給 `FILE_SHARE_DELETE`（例如被文字編輯器鎖住、防毒軟體掃描或備份軟體佔用），`File.Delete` / `File.Move` 就會拋 `IOException`；`OpenWriter` 遇到 `rss.log` 被鎖住時也一樣。

**根因分析**
- `RotateIfNeeded` 先 `_writer.Dispose(); _writer = null;` 才搬移檔案。只要搬移拋例外，`_writer` 就永遠是 null → 之後每次 `Log()` 都在 `:39` 直接 return → **日誌永久靜默停止**，而且沒有重試機制。
- 例外本身會從 `Log()` 傳到**呼叫端**。最壞的情況：發生在 `KeyboardController.cs:178`（`_connected = false` 之後、`StateChanged?.Invoke()` 之前）→ 例外逃出 `RunLifecycleAsync` → `_lifecycleTask` faulted，但沒有人觀察 → **永遠不會再重連**，而 UI 因為沒收到 `StateChanged`，一直顯示「已連線」。如果發生在 `:165` 的 catch 裡，也會跳過 `TeardownConnectionAsync`。其他呼叫端（`RenderEngine.cs:96` 的 catch、SensorService / pipe feed）同樣會被這個非預期的例外打斷。
- 建構子裡的 `OpenWriter()`（`:28`）失敗時，會讓 `App.OnFrameworkInitializationCompleted` 崩潰（啟動失敗）。

**建議修法**
- `Log()` 必須是 **no‑throw**：整個主體包在 `try/catch`；輪替失敗時不要清空 writer，改成繼續寫目前的檔案（或改名失敗就截斷），並在下一次寫入時重試。
- 建構子失敗時退化成 no‑op sink，不要讓啟動崩潰。
- 呼叫端的關鍵路徑（lifecycle）不應該依賴 log 呼叫不會拋例外。這一點要靠修正 sink 本身來保證。

---

### E‑07 — 沒有全域未處理例外的記錄；fire‑and‑forget task 的錯誤沒人觀察【Medium】

- **位置**：`Program.cs:33`（沒有 try/catch）、`App.axaml.cs:40`（`_ = viewModel.InitializeAsync()`）、`KeyboardController.cs:104`（`_lifecycleTask` 只存起來，沒人觀察）、`MainWindow.axaml.cs:19`（`async void`）、`App.axaml.cs:47`（`async void`）
- **在初步線索中**：否

**根因分析**：全專案都沒有 `AppDomain.CurrentDomain.UnhandledException`、`TaskScheduler.UnobservedTaskException` 或 `Dispatcher.UIThread.UnhandledException` 的處理常式（已用 grep 確認）。因此：
- E‑03 / E‑04 的 UI 執行緒崩潰、`async void` 中的例外，都會讓程式「消失」而不留 log。對一個開機自啟、常駐系統匣的程式來說，等於無法診斷。
- `_lifecycleTask` faulted（例如 E‑06）完全靜默。

**建議修法**：在 `Program.Main` 一開始就建立 log sink（或延後注入），並註冊上述三個處理常式寫入 Error log。`Main` 外層包 try/catch 記 Fatal。`RunLifecycleAsync` 最外層也包 try/catch，faulted 時記 log 並重啟迴圈。

---

### E‑08 — `DisposeAsync` 與 lifecycle 的競態【Low】

- **位置**：`KeyboardController.cs:139-149`、`:191-198`、`:414-418`
- **在初步線索中**：否

**觸發情境 / 根因分析**
1. **永久等待**：`_engineCts` 是在 `:148` 才 `new` 出來，而且**沒有連結**到 lifecycle 的 `ct`。如果 `DisposeAsync` 在 `:139`（`ReadInfoAsync`，A 線索指出它是同步 `ReadFile`、可能不理會 `ct`）到 `:148` 之間執行，`:415` 讀到的 `_engineCts` 是 null → 新建的 engine 不會被取消 → `:158 await _engineTask` 永遠不會完成 → `:418` 的 `await _lifecycleTask` 永遠卡住。結合 E‑02，這代表清理永遠不會完成。
2. **ObjectDisposedException**：如果裝置剛好在使用者結束程式時被拔除，lifecycle 執行緒正在 `:197`（`_engineCts.Dispose()`）與 `:198`（設成 null）之間，此時 UI 執行緒 `:415` 的 `_engineCts?.Cancel()` 會拋 `ObjectDisposedException` → 逃出 `async void OnShutdownRequested`。
3. `_device` / `_hook` / `_engineCts` / `_engineTask` 都不是 volatile，卻被兩條執行緒讀寫。

**建議修法**：`_engineCts = CancellationTokenSource.CreateLinkedTokenSource(ct)`，而且要在建立 engine **之前**；`DisposeAsync` 只取消 `_lifecycleCts`，engine 由 lifecycle 自己收尾（單一擁有者）。`ReadInfoAsync` 前後都檢查 `ct.ThrowIfCancellationRequested()`。

---

### E‑09 — `Rebuild()` 同時被 UI 與 lifecycle 執行緒呼叫，連線瞬間可能套用舊的設定【Low】

- **位置**：`KeyboardController.cs:153`（lifecycle 執行緒）、`:222-242`（UI 執行緒的 setter → `Rebuild`）、`:255-345`；`MainViewModel.cs:369-383`
- **在初步線索中**：否（審查重點 #2 已點出，查證屬實）

**觸發情境**：鍵盤連上的那一瞬間（開機、插拔、從睡眠恢復），使用者剛好在拖 slider 或切換選項。

**根因分析**
- `Apply()` 會逐一設定約 12 個屬性（`EnableReactive` … `TempThresholds`），最後才呼叫 `SetGlobalEffect`。lifecycle 執行緒上的 `Rebuild()` 可能讀到「一半新、一半舊」的組合（torn state）。
- 兩條執行緒各自建好 layer list 後都呼叫 `engine.SetEffectLayers`，**後寫的贏**。如果 lifecycle 的舊快照比 UI 的新快照晚寫入，鍵盤就會停在舊設定，直到下一次 UI 變更。
- 欄位沒有任何同步機制（`_globalEffect`、`_zones`、各個 `Enable*`、`AudioLayout` 等）。在 x64 上不至於讀到撕裂的參考，但順序沒有保證。
- 窗口很窄，後果可以自行恢復，所以列為 Low。

**建議修法**：把「設定」收斂成一個不可變的 `ControllerConfig` record，用一次 `Volatile.Write` 交換；`Rebuild()` 只讀這個快照。或者在 `Rebuild` 內加鎖，並帶一個遞增的版本號，只有版本較新的結果才能寫入 engine。lifecycle 連線時改成「請 UI 執行緒 Rebuild」（`Dispatcher.UIThread.Post`）也是一種解法。

---

### E‑10 — GIF 匯入沒有重入防護；`async void` 處理常式有未捕捉的例外路徑【Low】

- **位置**：`MainWindow.axaml.cs:19-25`、`MainWindow.axaml:80`（按鈕沒有綁 `IsEnabled` / Command 的 CanExecute）、`MainViewModel.cs:256-287`；例外來源舉例 `GifImportService.cs:111`（`Directory.CreateDirectory` 在任何 try 之外）
- **在初步線索中**：否（D 負責 bake 原子性；本項只談 UI 狀態與例外路徑）

**觸發情境 / 根因分析**
- 檔案選擇器與裁切視窗是 modal，但 **bake 階段**（`onStatus(L.GifProcessing)` 之後）主視窗可以操作 → 使用者再按一次「匯入 GIF」→ 第二個流程開始 → 兩個 `GifBakeHost` 同時寫 `anims\current.kbanim`，或是 A 的結果被 B 的狀態文字蓋掉，`settings.GifSourcePath` / `GifCrop` 與實際的 `.kbanim` 對不上。
- `ImportAsync` 中 try 之外的例外（`OpenFilePickerAsync`、`OutputPath()` 的 `Directory.CreateDirectory`、`ShowDialog`）會逃出 `async void OnImportGif` → UI 執行緒未處理例外 → 程序崩潰（而且依 E‑07 不會留下 log）。

**建議修法**：改用 `[RelayCommand] async Task ImportGif()`（CommunityToolkit 會自動在執行期間停用 `CanExecute`），或加一個 `IsImporting` 旗標綁到 `IsEnabled`。整個流程包 try/catch，並把錯誤轉成 `GifStatusText` 加上 log。

---

### E‑11 — 規則 6：log 檔散落在 `Logs\` 根目錄【Low】

- **位置**：`RotatingFileLogSink.cs:15`（`"rss.log"`）、`:25`（`Path.Combine(root, "RSS_II_RGB", "Logs")`）、`:27`、`:90`
- **在初步線索中**：**是**（查證屬實）

**根因**：CLAUDE.md 規則 6 要求 "Root `Logs/` has only subfolders, no loose files"，但實作把 `rss.log`、`rss.1.log` 到 `rss.3.log` 直接寫在 `%LOCALAPPDATA%\RSS_II_RGB\Logs\`。README.md:166 與 ARCHITECTURE 也沒有提到子資料夾。

**建議修法**：改成 `Logs\App\rss*.log`（SensorsHost / GifBakeHost 若之後也要寫 log，各自用 `Logs\SensorsHost\`、`Logs\GifBakeHost\`）。路徑常數集中（見 E‑12）。同步更新 README.md:166，並考慮第一次啟動時遷移或清除舊的根目錄檔案。

---

### E‑12 — 規則 7：magic strings 沒有集中管理【Low】

- **在初步線索中**：**是**（查證屬實，另外補充幾個點）

| 位置 | 字串 | 應集中到 |
| --- | --- | --- |
| `SettingsService.cs:18` | `"settings.json"` | `AppConstants` |
| `RotatingFileLogSink.cs:15,25` | `"rss.log"`、`"RSS_II_RGB"`、`"Logs"` | `WindowsConstants`（或由 App 以參數傳入目錄） |
| `RotatingFileLogSink.cs:90` | `$"rss.{index}.log"` | 同上 |
| `GifImportService.cs:110,112` | `"RSS_II_RGB"`、`"anims"`、`"current.kbanim"` | `AppConstants`（`"RSS_II_RGB"` 已有 `AppConstants.AppFolderName` 卻沒用） |
| `GifImportService.cs:234,236`、`SensorService.cs:87,89` | `"gifbakehost"`、`"sensorshost"`、helper exe 名稱、`"RSS_II_RGB.App"` | `AppConstants` |
| `Win32UiLanguageProvider.cs:28` | `"kernel32.dll"` | 已存在的 `WindowsConstants.Kernel32` |
| `MainWindow.axaml:7,15` | `"Strix Scope II RGB"` | 已存在的 `AppConstants.AppTitle`（用 `{x:Static}`） |
| `AppConstants.cs:3`、`WindowsConstants.cs:4` | 註解寫 "CLAUDE.md rule 8" | magic strings 是**規則 7**（規則 8 是 vendor） |

另外，`AppFolderName` 在 Windows 專案（log sink）與 App 專案各寫了一份；兩個專案不能互相引用常數類別，建議 `RotatingFileLogSink` 改為從建構子接收目錄路徑，由 App 組成根決定。

---

### E‑13 — 規則 4：`KeyboardController` 直接 new Win32 具體型別【Low】

- **位置**：`KeyboardController.cs:11`（`using RSS_II_RGB.Windows`）、`:27`（欄位型別 `Win32KeyboardHook?`）、`:110`（`new Win32KeyboardDeviceFactory()`）、`:144`（`new Win32KeyboardHook(_profile)`）
- **在初步線索中**：否（審查重點 #8，查證屬實）

**根因**：Core 已經定義了 `IKeyboardDeviceFactory` 與 `IKeyboardHook`，控制器卻綁死具體型別，所以 lifecycle、z‑band 組合、重連邏輯都無法在沒有硬體的情況下測試（見 §6 測試缺口）。組成根（`App.axaml.cs:21-26`、`Program.cs:15`）直接 new Windows 型別是可以接受的。

**建議修法**：建構子注入 `IKeyboardDeviceFactory` 與 `Func<KeyboardProfile, IKeyboardHook>`，由 `App.axaml.cs` 傳入 Win32 實作。欄位型別改成介面。

---

### E‑14 — `KeyboardController` dispose 了不屬於它、與其他元件共用的 `ILogSink`【Low】

- **位置**：`KeyboardController.cs:426`；sink 在 `App.axaml.cs:21` 建立，並同時交給 `SensorService`（`:23`）
- **在初步線索中**：**是**（查證屬實）

**根因**：擁有權不清楚。`ILogSink` 沒有繼承 `IDisposable`，控制器卻用 `as IDisposable` 去探測型別後 dispose。目前 `App` 先 dispose SensorService，所以沒有實際的 use‑after‑dispose；而且 dispose 後的 `Log()` 會靜默 return，所以不會崩潰，但之後的 log（例如 SensorService 晚到的錯誤）會靜默遺失。另外，如果 E‑08 讓 lifecycle 卡住，log sink 就永遠不會被 dispose。

**建議修法**：由建立者（App）在所有消費者都 dispose 之後才 dispose sink。從 `KeyboardController` 移除 `:426`。

---

### E‑15 — Single instance：show‑window 事件建立得太晚，第二次啟動可能被靜默吞掉【Low】

- **位置**：`Program.cs:17-31`、`TrayIconManager.cs:115-121`（`:117` 才建立 `EventWaitHandle`）
- **在初步線索中**：否（審查重點 #5）

**觸發情境 / 根因**：第一個實例在 `Main` 取得 Mutex 之後，要等到 Avalonia 初始化、`OnFrameworkInitializationCompleted`、`TrayIconManager.Initialize` 都跑完才建立事件（冷啟動可能要數百 ms 到數秒）。在這段期間的第二次啟動（例如使用者連點兩下捷徑，或開機自啟時又手動點）會讓 `OpenExisting` 拋例外 → `Program.cs:26` 的 catch 吞掉 → 以 0 結束，使用者看不到任何視窗。E‑01 的殭屍狀態也會走到同一條路徑。

**建議修法**：在 `Program.Main` 取得 Mutex 之後**立刻**建立 show 事件（`EventWaitHandle(false, AutoReset, name, out _)`），再交給 `TrayIconManager`。第一個實例的 UI 準備好之後，再處理已經被 Set 的事件（AutoReset 會保留信號）。第二個實例也可以改用 `EventWaitHandle(false, AutoReset, name, out createdNew)` 開啟或建立，不需要 `OpenExisting`。

---

### E‑16 — 每個 session 一個 Mutex，多個登入 session 會同時驅動同一把鍵盤【Low】

- **位置**：`AppConstants.cs:7-8`（無 `Global\` 前綴，刻意設計為每個 session 一份）、`Win32KeyboardDevice.cs:30-34`（`FILE_SHARE_READ | FILE_SHARE_WRITE`）
- **在初步線索中**：否
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**觸發情境**：快速使用者切換或 RDP 讓兩個使用者同時登入，且都設定了開機自啟 → 每個 session 各有一個實例 → 兩邊都能以共享模式開啟同一個 HID 介面，交錯寫入 Direct 封包 → 鍵盤閃爍、畫面混雜（推論）。背景 session 的 hook 收不到按鍵，但 render loop 仍在持續寫入。

**建議修法**：除了每個 session 的 Mutex 之外，再加一個 `Global\` 的「裝置擁有權」Mutex（只在持有期間驅動裝置；拿不到時 UI 顯示「鍵盤由其他工作階段使用中」）。或者偵測 session 是否為 active console session（`WTSGetActiveConsoleSessionId`，透過 Windows 專案的介面呼叫），非 active 時暫停 engine。

---

### E‑17 — 開機自啟只檢查值是否存在【Low】

- **位置**：`Win32StartupManager.cs:27-38`（`IsEnabled`）、`:52-55`
- **在初步線索中**：否（審查重點 #6）

**根因**：`IsEnabled()` 只看 Run 值存不存在。(a) 使用者把可攜版資料夾搬走或改名後，Run 值仍指向舊路徑 → UI 打勾、開機卻不會啟動；(b) 使用者在「工作管理員 → 啟動應用程式」停用（寫入 `HKCU\...\Explorer\StartupApproved\Run` 的二進位旗標）→ UI 仍顯示已啟用。

**建議修法**：`IsEnabled` 比對值與 `"\"{Environment.ProcessPath}\" --minimized"`（不分大小寫）；啟動時如果值存在但路徑不同，就自動更新為目前路徑。可以選擇也讀取 `StartupApproved\Run`，讓 UI 反映被停用的狀態。（路徑引號與 `--minimized` 參數本身正確，見 §7 排除說明。）

---

### E‑18 — Hook 安裝失敗沒有被檢查，Reactive 靜默失效【Low】

- **位置**：`KeyboardController.cs:144-146`；實作見 `Win32KeyboardHook.cs:34,36-48`
- **在初步線索中**：**是**（列於區塊 A 線索「呼叫端（`KeyboardController`）未檢查 `IsInstalled`」；從 E 這一側查證屬實）

**根因**：`StartAsync` 在 `SetWindowsHookExW` 失敗時仍正常返回；控制器沒有檢查 `_hook.IsInstalled`，也沒有記 log，Reactive overlay 會在沒有任何提示的情況下失效。

**建議修法**：`StartAsync` 之後如果 `!_hook.IsInstalled`，就記 Warning log（含 Win32 錯誤碼，需 A 提供），並選擇性地在 UI 狀態列提示；鍵盤燈光仍照常運作。

---

### E‑19 — 裝置找得到但連線失敗時，每 2 秒重開裝置並記一筆含 stack 的 Error log【Low】

- **位置**：`KeyboardController.cs:160-181`
- **在初步線索中**：否
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**根因**：`FindAsync` 成功，但 `ReadInfoAsync` / hook / `Rebuild` 失敗時（例如韌體不回應 feature report，或 E‑04 的情況），流程會走 `:165` 記 Error（含完整例外）→ teardown → `:175-179` 記 "Keyboard disconnected — searching…" 並觸發 `StateChanged`（即使從來沒有連上過）→ 2 秒後重來。這和 ARCHITECTURE.md:90-91「self‑heals without … log spam」的宣稱不一致，而且每次都會重新開啟 HID。

**建議修法**：連續失敗時使用指數退避（2 s → 最多 30 s），同樣的錯誤只記一次完整內容、之後只記計數。只有曾經 `_connected == true` 時才記 "disconnected" 並觸發 `StateChanged`。

---

### E‑20 — 列舉值的反序列化接受整數；未知字串會讓「全部」設定重置【Low】

- **位置**：`AppSettings.cs:8,26,38,61,66`（`JsonStringEnumConverter<T>`）
- **在初步線索中**：否

**根因**：`JsonStringEnumConverter<T>` 預設 `AllowIntegerValues = true`，`"GlobalEffect": 99` 會被接受，變成未定義的 `(EffectChoice)99`。`AddEffectLayers` 沒有 default 分支 → 沒有基礎層；ComboBox 的 `SelectedItem` 也對不上。反過來，未知的**字串**（例如未來版本新增的效果名稱，降級後讀到）會拋 `JsonException` → 整份設定在 `SettingsService.cs:45` 被靜默重置，再由 E‑05 的機制覆寫掉原檔（向前相容性很差）。

**建議修法**：converter 設 `allowIntegerValues: false`，並在 `Normalize()` 用 `Enum.IsDefined<T>` 驗證（AOT 安全的泛型版本）。對未知字串使用可容錯的自訂 converter（回到預設值，而不是讓整份檔案失敗），或在設定中加上 `SchemaVersion` 欄位。

---

### E‑21 — 可同時開多個 Zone Editor，各自持有 zone 副本，彼此覆寫【Low】

- **位置**：`MainWindow.axaml.cs:10-17`（每次點擊都 new 一個非 modal 視窗）、`ZoneEditorViewModel.cs:43,92-96,164-169`
- **在初步線索中**：否

**根因**：每個 editor 建構時都從 `_controller.Zones` 複製一份 `_zones`。在 editor A 新增 zone，再到 editor B 刪除某個 zone 時，B 會用自己的舊副本 `Push()`，覆蓋掉 A 新增的 zone（設定檔也一樣）。

**建議修法**：已經有一個開著時就 `Activate()` 它，不要再開新的。或者讓 zone 清單由單一共享的 model 管理，所有 editor 都訂閱同一份。

---

### E‑22 — 任何 UI 變更都重建整個 layer stack【Low】

- **位置**：`MainViewModel.cs:289-357,359-402`、`KeyboardController.cs:255-345`
- **在初步線索中**：否（與區塊 B 審查重點 #7 相關；E 這一側是成因）

**根因**：調整「溫度門檻」或「音訊靈敏度」也會重建 `StarlightLayer`（星星重新產生）、`GifLayer`（動畫從頭播放）、`RippleLayer`（進行中的漣漪消失）。拖曳 slider 時，每個 tick 都會配置新的 layer、`KeyMask` 陣列與 `MetricLayouts`，再加上 E‑05 的寫檔。

**建議修法**：layer 以 Id 重用；只有影響該層的參數改變時才替換（或讓 layer 暴露可變參數，並透過 engine 執行緒的命令佇列更新）。最少也要讓 `Apply()` 先比較新舊設定，沒有變化就不 `Rebuild`。

---

### E‑23 — 規則 3：UI / engine 執行緒上還有其他同步 I/O【Low】

- **位置**：`MainViewModel.cs:144-215`（`InitializeAsync` 名稱是 async，實際完全同步）、`:244`（`KbAnim.Load` 在 UI 執行緒同步讀檔）、`:273`、`SettingsService.cs:19`（建構子同步 `Load`）、`RotatingFileLogSink.cs:31-47`（engine / lifecycle / pipe 執行緒上同步寫檔，且持鎖）
- **在初步線索中**：否（審查重點 #3 的延伸）

**說明**：各自的影響都不大（檔案小、log 量低），但不符合 CLAUDE.md 規則 3 "all I/O … are async"。`InitializeAsync` 的命名會讓呼叫端誤以為例外會被包進 Task（實際上是同步拋出，見 E‑03）。

**建議修法**：`InitializeAsync` 改成真正的 `async`，用 `await Task.Run(() => KbAnim.Load(...))` 載入動畫；`SettingsService` 提供 `LoadAsync` / `SaveAsync`；log sink 可改用 `Channel<string>` 搭配背景 writer（同時解決 E‑06 呼叫端被拋例外的問題）。

---

### E‑24 — 在地化缺口【Nit】

- **位置 / 說明**
  - `GifImportService.cs:50,56,94` 的 `"The selected file has no local path."`、`"Could not read the GIF."`、`"Bake failed."` 以及 `ex.Message`（`MainViewModel.cs:285`），經由 `L.GifImportFailedFormat` 顯示，在中文 UI 中會出現英文句子。
  - `L.cs:91-92` 的 `StatusConnectedFormat` 寫死 "Scope II RX"，但裝置工廠也接受 NX（PID `0x1AB3`）。
  - `L.cs:135` 中 `AudioZoneMode.SolidRainbow` 的中文是「彩虹」，和 `EffectChoice.Rainbow`（`L.cs:111`）同名，zone 列表裡的「音訊 · 彩虹」語意不明確（英文是 "Solid rainbow"）。
- **在初步線索中**：否（審查重點 #7）
- **建議修法**：helper 回傳錯誤**代碼**，由 `L` 對應成在地化訊息（原始訊息只寫進 log）；狀態列改用裝置的型號名稱（由 profile 或 PID 提供）；中文改為「整區彩虹」之類可區分的名稱。

---

### E‑25 — 以 `--minimized` 啟動時，視窗會先顯示再隱藏【Nit】

- **位置**：`TrayIconManager.cs:51-63`
- **在初步線索中**：否
- **說明**：lifetime 會先 `Show()` 主視窗，`Opened` 之後才 `Hide()`，開機時可能看到視窗閃一下並搶走焦點。
- **建議修法**：自啟時先設 `ShowActivated = false`、`WindowState = Minimized`（或 `Opacity = 0`）再隱藏；或在 `startHidden` 時不設定 `desktop.MainWindow`，改由系統匣第一次「顯示」時才建立或顯示。

---

### E‑26 — z‑band 在 zone 超過 1000 個時會重疊；zone 以 LED index 持久化【Nit】

- **位置**：`KeyboardController.cs:244-253,313-326`；`AppSettings.cs:59`
- **在初步線索中**：否
- **說明**
  - 非音訊 zone 從 10 000 開始每個加 10，第 1000 個 zone 會到達 20 000，與音訊 zone band 重疊（UI 允許同一組按鍵重複 Assign，理論上 zone 數量沒有上限）。註解 "per‑item increments never collide" 並不嚴格成立。
  - 持久化的是 LED **index**（render 順序），不是裝置 **KeyId**。只要將來有 profile 調整了 key 表順序，舊設定就會對到錯誤的鍵。
- **建議修法**：限制 zone 數量（例如 ≤ 256），或把 band 的間距拉大；持久化改存 `KeyId`，載入時再透過 profile 解析成 index（`MetricLayouts` / `AudioBarRows` 已經採用這種做法）。

---

### E‑27 — `Win32KeyboardHook.DisposeAsync` 從未被呼叫【Nit】

- **位置**：`KeyboardController.cs:201-206`（只呼叫 `StopAsync`）；`Win32KeyboardHook.cs:66-70`
- **在初步線索中**：否
- **說明**：每次重連都會丟掉一個沒 dispose 的 `ManualResetEventSlim`。如果 `Wait` 曾經配置過 kernel event，就要等 finalizer 才會回收 handle。長時間反覆插拔時會小量洩漏。
- **建議修法**：teardown 改呼叫 `await _hook.DisposeAsync()`（它內部會先 `StopAsync`）。

---

## 3. 對「初步線索（待查證）」的查證結果

| 線索（plan §6） | 結論 | 對應 |
| --- | --- | --- |
| 規則 6：`rss.log` / `rss.N.log` 直接寫在 `Logs\` 根目錄 | **屬實** | E‑11 |
| 規則 7：`"settings.json"`、`"RSS_II_RGB"`、`"Logs"`、`"rss.log"`、`"anims"`、`"current.kbanim"`、helper 子目錄與 exe 名稱散落各處 | **屬實**，另外發現 `"kernel32.dll"`、視窗標題重複，以及兩個 Constants 檔的規則編號註解錯誤 | E‑12 |
| `RotateIfNeeded` 中 `File.Move/Delete` 失敗會從 `Log()` 拋出，或讓 `_writer` 永久為 null | **兩者同時屬實**（先清空 writer 再拋出），後果更嚴重：可能讓 lifecycle 迴圈死掉 | E‑06 |
| `KeyboardController.DisposeAsync` dispose 了共享的 `ILogSink` | **屬實**；以目前的 dispose 順序不會崩潰，但擁有權錯置 | E‑14 |

審查重點（§6 1–8）的對應：#1 → E‑01、E‑02；#2 → E‑09、E‑08；#3 → E‑05、E‑23；#4 → E‑03、E‑04、E‑20（遷移邏輯本身正確，見 §7）；#5 → E‑15、E‑16；#6 → E‑17（引號與參數正確）；#7 → E‑24（key 完整性正確）；#8 → E‑13。

---

## 4. §8 跨區塊合約（區塊 E 這一側）

| 合約 | E 這一側的檢查結果 |
| --- | --- |
| `IKeyboardDevice` 寫入失敗語意（A → B → E） | ✅ E 把 `_engineTask` 結束視為裝置遺失，並以 `ct` 區分「關機」和「遺失」。⚠️ 但 `RenderEngine.RunAsync` 的 `Compose`（`RenderEngine.cs:80`）在 try 之外，**layer 拋例外**也會讓 engine faulted → E 誤判為「連線失敗」→ 重連 → 再拋一次，形成無限循環（與 E‑04 同型）。**請 B 確認**是否要在 engine 內隔離 layer 例外。 |
| `SetEffectLayers` 跨執行緒交接（E → B） | ⚠️ `RenderEngine.ApplyPendingLayers`（`RenderEngine.cs:119-124`）是「先讀、再設 null」兩步，不是原子操作。如果 E 剛好在兩步之間 `SetEffectLayers`，**新的 layer 會被覆寫成 null 而遺失**，鍵盤停在舊效果，直到下一次 UI 變更。建議改用 `Interlocked.Exchange(ref _pendingLayers, null)`。**交給 B 定案**。 |
| `RenderEngine.DisposeAsync` 的擁有權（B 線索） | ✅ E 從未呼叫 `RenderEngine.DisposeAsync`（`TeardownConnectionAsync` 只把 `_engine` 設成 null，再 dispose device），**目前沒有重複 dispose**。⚠️ 但 `RenderEngine : IAsyncDisposable` 會 dispose 外部傳入的 device，語意有歧義；只要有人日後「補上」engine 的 dispose，就會變成重複 dispose。建議 B 讓 engine 不擁有 device，或移除它的 `IAsyncDisposable`。 |
| `KeyboardProfile`（A → B、E） | ✅ 已逐一比對 `MetricLayouts`（43 個 key id）與 `AudioBarRows`（39 個 key id），全部都能在 `ScopeIILayout` 解析（`ScopeIILayout.cs:27-133`）。Zone Editor 用 `Profile.Cols/Rows/Keys` 排版，一致。⚠️ zone 以 index 持久化（E‑26）。 |
| `KeyEvent`（A → B，經 E 轉接） | ✅ `OnKey` 只做 `_engine?.EnqueueKeyEvent`（`_engine` 是 volatile），teardown 時先解除訂閱。⚠️ `Win32KeyboardHook.StartAsync(ct)` 在 `ct` 被取消時，`_installed.Wait(ct)` 會拋例外，但 hook 執行緒已經啟動，而此時 `_threadId` 可能還是 0 → `StopAsync` 不會 Post `WM_QUIT` → 殘留一個 hook 執行緒（`Win32KeyboardHook.cs:43-57`）。**交給 A 確認**。 |
| z‑band 優先序（E → B） | ✅ `KeyboardController.cs:246-253` 與 `docs/ARCHITECTURE.md:37-46` 的表格、README.md:89 的優先序完全一致；blend 也一致（Starlight / Audio 是 `Over`，Reactive 是 `Additive`（寫死在 `ReactiveLayers.cs:33,96`），亮度是 `Multiply`，Metrics 在最上層）。⚠️ zone 超過 1000 個時會重疊（E‑26）。 |
| `SensorState`（C → B） | ✅ E 只是把同一個實例交給 `SensorService` 與各個 layer，本身不讀寫。 |
| `.kbanim`（D → B） | ✅ E 載入後把同一個 `KbAnim` 交給每次 `Rebuild` 新建的 `GifLayer`；格式健壯性歸 D。⚠️ `settings.GifAnimPath` 可以指向任意路徑（不受信任輸入，見 §5.5）。 |

---

## 5. §9 橫切審查面向

### 5.1 CLAUDE.md 規則 1–8 遵循（區塊 E 範圍）

| 規則 | 結果 | 說明 |
| --- | --- | --- |
| 1 語言 / 在地化 | ⚠️ | 程式碼與註解都是英文 ✅；`L.cs` 涵蓋所有 enum 值，中英兩種語言的格式佔位符一致 ✅；部分使用者可見訊息沒有在地化（E‑24）。 |
| 2 Single instance | ✅ / ⚠️ | 有 Mutex ✅；show 事件的競態（E‑15）；多 session（E‑16）。 |
| 3 Async everywhere | ❌ | `SettingsService` 同步 I/O，而且頻率很高（E‑05）；`InitializeAsync` 其實是同步（E‑23）；log 同步寫入。 |
| 4 平台抽象 | ⚠️ | `IStartupManager`、`IUiLanguageProvider`、`ILogSink` 都有介面 ✅；`KeyboardController` 綁死 Win32 型別（E‑13）。`Program` / `TrayIconManager` 使用具名 `Mutex` / `EventWaitHandle`（.NET 跨平台 API，可以接受）。 |
| 5 AOT‑safe | ✅ | `AppSettingsJsonContext` 使用 source‑gen；`JsonStringEnumConverter<T>` 是泛型（AOT 安全）；`[ObservableProperty]` / `[RelayCommand]`；`AvaloniaUseCompiledBindingsByDefault=true`，所有 axaml 都有 `x:DataType`；`EnumDisplayConverter` 沒有用反射；`[LibraryImport]`。沒有發現反射 API。 |
| 6 Log 路徑 / 輪替 | ❌ | 根目錄有散落的檔案（E‑11）；4 × 8 MB 的輪替邏輯本身正確 ✅；失敗處理有缺陷（E‑06）。 |
| 7 Magic strings | ❌ | E‑12。 |
| 8 Vendor | N/A | 區塊 E 沒有引用 `vendor/`。 |

### 5.2 執行緒模型（區塊 E 涉及的部分）

| 執行緒 | E 中執行的程式碼 | 共享狀態 / 風險 |
| --- | --- | --- |
| UI（Avalonia dispatcher） | `MainViewModel.*`、`ZoneEditorViewModel.*`、`Apply → SetGlobalEffect/SetZones → Rebuild`、`SettingsService.Save`、`OnShutdownRequested` | 與 lifecycle 同時 `Rebuild`（E‑09）；在 `DisposeAsync` 中讀取 `_engineCts`（E‑08） |
| Lifecycle（thread pool，`Task.Run`） | `RunLifecycleAsync`、連線時的 `Rebuild`、觸發 `StateChanged`、`TeardownConnectionAsync` | 寫入 `_device/_hook/_engine/_engineCts/_engineTask/Firmware/LayoutId/_profile`；只有 `_engine`、`_connected` 是 volatile |
| Engine | `RenderEngine.RunAsync`（B） | 透過 `_pendingLayers` 接收 E 的 layer（見 §4 的 lost update） |
| Hook | `OnKey → EnqueueKeyEvent` | 讀取 volatile 的 `_engine` ✅ |
| Tray activation（`rss-tray-activate`） | `ListenLoop → ShowWindow`（用 `Dispatcher.UIThread.Post` 轉回 UI）✅ | `_running` 是 volatile ✅ |
| `StateChanged` 處理常式 | `MainViewModel.OnControllerStateChanged` 用 `Dispatcher.UIThread.Post` 轉回 UI ✅ | 讀 `Firmware` 發生在 Post 之後，有 happens‑before ✅ |
| `DisposeAsync` 的 continuation | 在 `ConfigureAwait(false)` 之後於 thread pool 上執行 | 與程序結束競速（E‑02） |

### 5.3 例外處理：裸 `catch` 分類（區塊 E）

| 位置 | 分類 | 備註 |
| --- | --- | --- |
| `Program.cs:26` | 刻意 | 但會掩蓋 E‑15 的競態；建議至少記 Debug（但這時還沒有 log sink） |
| `KeyboardController.cs:194,204,210,418` | 刻意（teardown） | 可以接受；建議記 Debug，方便追查 hook / device 釋放失敗 |
| `KeyboardController.cs:123,163` | ✅ 有記 log | — |
| `MainViewModel.cs:249` | **吞錯** | `.kbanim` 載入失敗只顯示「尚未匯入 GIF」，沒有原因也沒有 log（MainViewModel 沒有 `ILogSink`） |
| `MainViewModel.cs:283` | 有顯示給使用者 | 但沒有記 log |
| `SettingsService.cs:29,45` | **吞錯** | E‑05 |
| `TrayIconManager.cs:134` | 刻意 | 正常情況只會在 Dispose 時觸發；其他情況會讓 listener 靜默結束 → 第二次啟動不再能喚出視窗；建議記 log |
| `Win32StartupManager.cs:34,63` | 刻意（best effort） | UI 會重新讀取狀態 ✅；建議記 log |
| `RotatingFileLogSink`（沒有 catch） | **反向問題** | 應該 no‑throw，卻會拋出（E‑06） |

### 5.4 `IAsyncDisposable` / `IDisposable` 擁有權

| 物件 | 建立者 | 釋放者 | 結論 |
| --- | --- | --- | --- |
| `RotatingFileLogSink` | `App` | `KeyboardController`（錯置） | E‑14 |
| `SensorService` | `App` | `App.OnShutdownRequested` | 可能不會執行（E‑02） |
| `KeyboardController` | `App` | `App.OnShutdownRequested` | 可能不會執行（E‑02） |
| `RenderEngine` | `KeyboardController` | **沒有人**（只設 null） | 目前沒有重複 dispose；語意有歧義（§4） |
| `IKeyboardDevice` | factory（經 `KeyboardController`） | `KeyboardController.TeardownConnectionAsync` | ✅ 單一擁有者 |
| `Win32KeyboardHook` | `KeyboardController` | 只呼叫 `StopAsync` | E‑27 |
| `TrayIconManager` / `TrayIcon` / `EventWaitHandle` | `App` / tray | `App.OnShutdownRequested` → `Dispose` | 會在可能被取消的 shutdown 中提早釋放（E‑01） |
| `Mutex` | `Program`（`using`） | `Main` 結束時 | ✅ |
| `CancellationTokenSource`（lifecycle / engine） | `KeyboardController` | `KeyboardController` | 有跨執行緒的 dispose 與 cancel 競態（E‑08） |

### 5.5 不受信任輸入（區塊 E）

| 輸入 | 風險 | 對應 |
| --- | --- | --- |
| `settings.json`（使用者可寫入的 `%LOCALAPPDATA%`） | null / 溢位讓啟動崩潰；超出範圍的 index 讓 Rebuild 崩潰；整數形式的 enum；未知字串讓整份設定重置 | E‑03、E‑04、E‑20 |
| `settings.GifAnimPath` / `GifSourcePath` | 可以指向任意檔案，交給 `KbAnim.Load` 解析（解析健壯性歸 D）；`GifCrop` 只在使用時檢查 `Length == 4`，數值本身沒有驗證（`ClampCrop` 歸 D） | D |
| 命令列參數 | 只比對 `--minimized`，無害 ✅ | — |
| Show 事件（同 session 的任何程序都能 Set） | 只會喚出視窗，無害 ✅ | — |
| Registry Run 值 | 只讀取是否存在，不執行內容 ✅ | E‑17 |

### 5.6 測試缺口與不需改架構即可補的純邏輯測試

目前 `tests/RSS_II_RGB.Core.Tests` 只參照 Core；區塊 E 的所有程式碼都**沒有任何測試**。以下項目可以直接寫測試（需要新增 `RSS_II_RGB.App.Tests` 專案引用 App，或把純邏輯搬到 Core）：

1. **設定遷移**：把 `InitializeAsync` 中的 `switch (s.GlobalEffect)` 抽成 `static (EffectChoice base, bool reactive, bool audio, bool starlight) Migrate(...)`，逐一測試 5 個舊值。
2. **`AppSettings` JSON 容錯**：null 欄位、`1e30`、整數形式的 enum、未知字串、截斷的 JSON → 應該得到正規化後的設定，而不是崩潰（目前會失敗 → 能抓到 E‑03 / E‑20）。
3. **`ZoneMapping`**：`ParseRgb`（含 `#` 前綴、長度錯誤、null）、`ToSetting ↔ ToZone` 往返。
4. **`MainViewModel.TryParseColor`**（抽成 static helper）。
5. **`MetricLayouts.Build` / `AudioBarRows`**：每種 layout 對 `ScopeIILayout.Profile` 解析出來的 index 數量都等於定義的 key id 數量（防止日後打錯 key id 或改了 profile）。
6. **z‑band 組合**：把 `Rebuild` 的 layer 清單產生抽成 `static IReadOnlyList<IEffectLayer> Compose(ControllerConfig, KeyboardProfile, SensorState)`，驗證排序與 blend 符合 ARCHITECTURE 表格，以及開關各個 overlay 時的層數。
7. **`RotatingFileLogSink`**：讓建構子接受目錄路徑後，用暫存目錄測試輪替、超過 8 MB 時的編號，以及檔案被鎖住時 `Log()` 不會拋例外（能抓到 E‑06）。
8. **`Win32UiLanguageProvider`**：把 LANGID 轉 `AppLanguage` 的部分抽成 static 純函式，測試 0x0404 / 0x0C04 / 0x1404 → Traditional、0x0804 / 0x1004 / 0x0409 → English。
9. **`Win32StartupManager`**：把 `BuildCommand(exe, arg)` 抽出來，測試含空白的路徑有被引號包住。
10. **`L` 字串表**：在兩種語言下，所有 `*Format` 屬性的 `{n}` 佔位符集合必須相同（反射只在測試中使用，不影響 AOT）。
11. 完成 E‑13 的注入後：用 fake `IKeyboardDeviceFactory` / `IKeyboardHook` 測試 lifecycle（拔除 → 重連、連線失敗的退避、`DisposeAsync` 在各個時間點都能結束 → 能抓到 E‑08 / E‑19）。

---

## 6. 交給其他區塊的觀察（本區塊不計入 finding）

- **B**：`RenderEngine.ApplyPendingLayers` 的 lost update（`RenderEngine.cs:119-124`）；`Compose` 在 try 之外，layer 例外會讓 engine faulted（`RenderEngine.cs:80`）；`KeyMask.FromIndices` 沒有拒絕過大的 index（`EffectPrimitives.cs:78-87`）；`RenderEngine.DisposeAsync` 的擁有權歧義（`RenderEngine.cs:161`）。
- **A**：`Win32KeyboardHook.StartAsync` 在取消時會殘留 hook 執行緒（`Win32KeyboardHook.cs:43-57`）；`Win32KeyboardDevice.DisposeAsync` 沒有「回到韌體效果」的步驟（`Win32KeyboardDevice.cs:283-287`）。
- **D**：GIF 匯入錯誤訊息沒有在地化（`GifImportService.cs:50,56,94`）；`OutputPath()` 的 `Directory.CreateDirectory` 在 try 之外（`GifImportService.cs:111`）。

---

## 7. 排除說明（查證後確認沒有問題的項目）

1. **開機自啟的引號與參數**：`Win32StartupManager.cs:55` 產生 `"\"{exe}\" --minimized"`，含空白的路徑有被正確引號包住；`AppConstants.StartMinimizedArg` 與 `App.axaml.cs:34` 的比對一致。Native AOT 下 `Environment.ProcessPath` 回傳 exe 路徑 ✅。
2. **Mutex 的 session 範圍**：不加前綴等於 `Local\`，是刻意設計（`AppConstants.cs:7` 有註解），可以正確阻擋同一 session 內的第二個實例 ✅。跨 session 的副作用另列於 E‑16。
3. **語言偵測**：`Win32UiLanguageProvider.cs:21-25` 的 LANGID 拆解（primary = 低 10 bit、sub = 高 6 bit）正確。zh‑TW 0x0404、zh‑HK 0x0C04、zh‑MO 0x1404 → 繁體中文；zh‑CN 0x0804、zh‑SG 0x1004 → 英文 ✅。
4. **`L.cs` key 完整性與格式字串**：`EffectName` 涵蓋全部 11 個 `EffectChoice`；`MetricLayoutName`、`AudioModeName`、`AudioLayoutName` 都涵蓋所有值；所有 `*Format` 字串的中英文佔位符一致（`{0}`，或 `GifImportedFormat` 的 `{0}{1}`），呼叫端的參數數量也正確（`MainViewModel.cs:30-31,85-89,221,247,267,278,285`）✅。
5. **設定遷移邏輯**：舊值 `Reactive/Audio/Starlight` → base Off 加上對應的 toggle；`CpuTemp/GpuTemp` → Rainbow。遷移在 `_loading` 期間不會觸發 `Apply`，之後由 `MainViewModel.cs:209` 的 `Apply()` 一次寫回，順序正確 ✅。（數值範圍驗證的缺口另列於 E‑03。）
6. **AOT 安全（規則 5）**：見 §5.1，沒有發現反射 API ✅。
7. **`StateChanged` 跨執行緒**：處理常式用 `Dispatcher.UIThread.Post` 轉回 UI 執行緒 ✅。
8. **門檻陣列共享**：`Apply()` 每次都 new 新陣列，同時交給 controller 與 settings，之後沒有任何地方原地修改 → 不會有 engine 執行緒讀到一半被改的情況 ✅。
9. **裝置 / engine 的重複 dispose（B 的線索，E 這一側）**：E 不會呼叫 `RenderEngine.DisposeAsync`，device 只由 `TeardownConnectionAsync` dispose 一次 ✅。
10. **log 輪替數量與大小**：`rss.log` 加上 `rss.1` 到 `rss.3` 共 4 個檔，在寫入前檢查是否 ≥ 8 MB，數量與大小都符合規則 6 的要求 ✅（路徑問題另列於 E‑11）。dispose 之後的 `Log()` 會安全地 return ✅。
11. **`MetricLayouts` / `AudioBarRows` 的 key id**：全部都能解析（見 §4）✅。
12. **Zone Editor 的列刪除**：`ZoneRows` 與 `_zones` 依同一順序新增與刪除，`RemoveRow` 用 index 對應是正確的 ✅。
13. **Zone Editor 框選座標**：`GetPosition(KeyboardHost)` 加上 `EdgePad` 的換算，與 `KeysMargin` 一致 ✅。
