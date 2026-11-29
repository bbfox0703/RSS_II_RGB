# Audit control table — 2026-11-28 code audit

這份表是本輪所有問題（審查發現與之後新增的 issue）的**狀態唯一來源**。細節看
[計畫](code-audit-2026-11-28-plan.md) 與區塊報告 [A](code-audit-2026-11-28-a.md)、[B](code-audit-2026-11-28-b.md)、
[C](code-audit-2026-11-28-c.md)、[D](code-audit-2026-11-28-d.md)、[E](code-audit-2026-11-28-e.md)、
[F](code-audit-2026-11-28-f.md)；報告是當時的紀錄，不回頭修改。`tools/check_audit_control.py` 檢查每個 finding 在此恰好一列。

## 使用規則

- 一次做一組（G1 → G11）。做完一組就停下，由維護者確認用量後再開始下一組。
- 修好一項：`狀態` 改 `Fixed`，`Commit` 填 short hash，`dev-log.md` 記一筆；註解不寫歷史，最多寫 `[TAG]`。
- 新 issue 以 `X-NN` 加入。決定不修：`Won't fix` 並在備註寫原因。查證後不成立：`Rejected`。
- 修正前先依 `查證` 欄補齊：`Code` 可直接修；`Code+HW` 修前或修後要在實機重現；`Partial` 開工時重讀剩餘部分；`Unverified` 先查證。
- **狀態**：`Open`、`In progress`、`Fixed`、`Won't fix`、`Rejected`。
- **查證**：`Code` = 2026-11-29 對照原始碼確認；`Code+HW` = 程式碼確認，行為需實機；`Partial` = 只確認其中部分；`Unverified` = 未查證。

## 修正順序

依「最高嚴重度 → 是否為同一程式碼群組 → 是否讓後續除錯更容易」排序。G1 唯一的 High 在最前；G3（日誌）提前，因為後面各組要靠它診斷。
需要實機的 G6、G7、G8 放在同一段，可一次驗證。

| 組 | 內容 | 項數 | 最高嚴重度 | 主要檔案 |
| --- | --- | --- | --- | --- |
| G1 | 關機與生命週期 | 9 | High | App.axaml.cs、TrayIconManager、KeyboardController、RenderEngine |
| G2 | 設定驗證與崩潰迴圈 | 8 | Medium | MainViewModel、SettingsService、AppSettings、Zone、EffectPrimitives |
| G3 | 日誌 | 6 | Medium | RotatingFileLogSink、KeyboardController |
| G4 | Render engine 與 compositor | 15 | Medium | RenderEngine、Compositor、Effects/Layers |
| G5 | SensorsHost pipe 與 helper 生命週期 | 15 | Medium | SensorService、SensorHelperFeed、SensorState、SensorsHost/Program |
| G6 | 音訊擷取 | 10 | Medium | AudioProvider |
| G7 | 鍵盤 hook 與 scan code | 7 | Medium | Win32KeyboardHook、ScancodeResolver |
| G8 | 裝置 HID I/O 與 profile | 12 | Medium | Win32KeyboardDevice、NativeMethods、KeyboardProfile |
| G9 | GIF 匯入與 .kbanim | 23 | Medium | GifImporter、GifCropWindow、GifBakeHost、KbAnim |
| G10 | 建置、發佈與 CI | 24 | Medium | release.yml、csproj、build.ps1 |
| G11 | App UI 與平台服務其餘項 | 12 | High | Program、TrayIconManager、L、Win32StartupManager |

## G1 — 關機與生命週期

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| E-01 | High | OS 登出 / 關機被系統匣攔截擋下，且被取消後程序變成殭屍 | Code+HW | Fixed |  | [G1-SHUTDOWN-2026-11-29] Avalonia 12 重現後修正；`WM_QUERYENDSESSION` 0 → 1，尚未做真實登出 |
| E-02 | Medium | 關機清理不可靠 | Code+HW | Fixed |  | [G1-SHUTDOWN-2026-11-29] `Shutdown()` 不觸發 `ShutdownRequested`，清理改在 `Exit`；真鍵盤 AOT 版驗證 |
| E-07 | Medium | 沒有全域未處理例外的記錄 | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] `async void` 呼叫端本身的 try/catch 屬 D-01、E-10 |
| A-07 | Low | Hook 執行緒生命週期 | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] 沒有採用「拒絕第二個實例」：在 A-05 讓 hook 失敗不致命之前，拒絕會讓鍵盤連不上 |
| B-07 | Low | `RenderEngine.DisposeAsync` 會 dispose 外部傳入的 device | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] 採方案 (a) |
| C-17 | Low | `SensorService.DisposeAsync` 不是冪等的 | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] |
| E-08 | Low | `DisposeAsync` 與 lifecycle 的競態 | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] 連線途中結束已驗證；競態沒有自動化測試，見 X-04 |
| E-14 | Low | `KeyboardController` dispose 了不屬於它、與其他元件共用的 `ILogSink` | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] sink 由 `Program` 擁有 |
| E-27 | Nit | `Win32KeyboardHook.DisposeAsync` 從未被呼叫，`ManualResetEventSlim` 沒有被釋放 | Code | Fixed |  | [G1-SHUTDOWN-2026-11-29] hook 不再有需要釋放的 wait handle |

## G2 — 設定驗證與崩潰迴圈

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| B-03 | Medium | `KeyMask.FromIndices` 依「最大 index」配置陣列且沒有上限 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] 上限 `CoreConstants.MaxLedCount` |
| E-03 | Medium | `settings.json` 內的 null / 超大數值讓啟動永久崩潰，且不留任何紀錄 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] 門檻不強制排序：不改使用者的值 |
| E-04 | Medium | 未驗證的 zone `KeyIndices` 讓 `Rebuild()` 拋例外 → 每 2 秒無限重連，或 UI 一有變更就崩潰 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] 與 B-03 同根；`Rebuild` 失敗時保留原 layers |
| E-05 | Medium | 設定寫入非原子、每個 slider tick 都在 UI 執行緒同步寫檔、失敗靜默，損毀後被預設值覆寫 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] 無法開啟的檔案不覆寫，該次執行不存檔 |
| B-08 | Low | 尺寸不變量（scratch 長度 = frame 長度 = `profile.LedCount`）只靠呼叫端「剛好」一致，沒有任何檢查 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] |
| B-09 | Low | `MetricOverlayLayer` 對 cell index 與門檻陣列長度都沒有檢查，跟其他 layer 的防禦風格不一致（潛在問題，會掉進 B‑02） | Code | Fixed |  | [G2-SETTINGS-2026-11-29] |
| E-20 | Low | 列舉值的反序列化接受整數 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] |
| E-26 | Nit | z‑band 在 zone 超過 1000 個時會重疊 | Code | Fixed |  | [G2-SETTINGS-2026-11-29] 限制 256 個 zone；改存 KeyId 的部分移到 X-05 |

## G3 — 日誌

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| E-06 | Medium | log 輪替失敗時例外從 `Log()` 拋出，日誌永久停止，還可能讓 lifecycle 迴圈死掉 | Code | Fixed |  | [G3-LOGGING-2026-11-29] |
| A-10 | Low | 裝置找得到但開不起來（被 Armoury Crate 獨佔）時沒有任何診斷，UI 只會一直「搜尋中」 | Code | Fixed |  | [G3-LOGGING-2026-11-29] 實機：獨佔時連用途查詢的開啟都被拒，報告所指的位置不會執行到 |
| C-16 | Low | 可觀測性為零 | Code | Fixed |  | [G3-LOGGING-2026-11-29] 第二個 helper 寫不到同一個 log，見 C-08 |
| D-09 | Low | GIF 匯入或載入失敗都沒有寫入日誌 | Code | Fixed |  | [G3-LOGGING-2026-11-29] |
| E-11 | Low | 規則 6 | Code | Fixed |  | [G3-LOGGING-2026-11-29] `Logs\App`、`Logs\SensorsHost`；程式不自動清舊檔 |
| E-19 | Low | 裝置找得到但連線失敗時，每 2 秒重開裝置並記一筆含 stack 的 Error log | Code | Fixed |  | [G3-LOGGING-2026-11-29] 2 s → 30 s 退避 |

## G4 — Render engine 與 compositor

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| B-01 | Medium | `ApplyPendingLayers` 的「先讀、再設 null」不是原子操作，新的 layer set 可能遺失（lost update） | Code | Fixed |  | [G4-RENDER-2026-11-29] 競態本身沒有自動化測試 |
| B-02 | Medium | `Compose` / `layer.Render` 的例外沒有被隔離 | Code | Fixed |  | [G4-RENDER-2026-11-29] 故障的 layer 每幀略過而不是永久停用，恢復後自動回來 |
| B-04 | Low | 每次 UI 變更都重建 layer | Code | Fixed |  | [G4-RENDER-2026-11-29] |
| B-05 | Low | `Over` 是「非黑即不透明」的二元判斷 | Code+HW | Fixed |  | [G4-RENDER-2026-11-29] 使用者已目視確認（2026-11-29） |
| B-06 | Low | `_heldKeys` 遺失 key‑up 後沒有任何復原機制 | Code | Fixed |  | [G4-RENDER-2026-11-29] |
| B-10 | Low | Audio band 數量的假設不一致 | Code | Fixed |  | [G4-RENDER-2026-11-29] 來源 band 較多時平均，不截斷 |
| E-09 | Low | `Rebuild()` 同時被 UI 與 lifecycle 執行緒呼叫，連線瞬間可能套用舊的設定 | Code | Fixed |  | [G4-RENDER-2026-11-29] `ControllerConfig` 一次交換 |
| E-22 | Low | 任何 UI 變更都重建整個 layer stack，有狀態的層因此重置，且拖曳時大量配置 | Code | Fixed |  | [G4-RENDER-2026-11-29] 報告說 GIF 會從頭播不正確（見 B-04） |
| B-11 | Nit | 每次連線時，engine 在第一次 `SetEffectLayers` 之前就開始寫 frame | Code+HW | Fixed |  | [G4-RENDER-2026-11-29] 使用者已目視確認（2026-11-29） |
| B-12 | Nit | `List.Sort` 不穩定 | Code | Fixed |  | [G4-RENDER-2026-11-29] |
| B-13 | Nit | 熱路徑上還有少量每幀配置（介面列舉器、`Task.Delay`） | Code | Fixed |  | [G4-RENDER-2026-11-29] `Task.Delay` 的配置保留，註解已改 |
| B-14 | Nit | `GifLayer` 每幀用 `FrameAt` 線性掃描 | Code | Fixed |  | [G4-RENDER-2026-11-29] D-15 的 `KbAnim` 部分一併修好 |
| B-15 | Nit | Starlight 加權抽籤的 fallback `keys[^1]` 在浮點誤差下可能選到權重為 0 的鍵（違反「不相鄰」規則） | Code | Fixed |  | [G4-RENDER-2026-11-29] |
| B-16 | Nit | `Rgb.FromHsv` 沒有夾住 s/v，`Lerp` 用截斷 | Code | Fixed |  | [G4-RENDER-2026-11-29] |
| B-17 | Nit | 文件 / 註解漂移（blend 模式、LED 數、「no log spam」） | Code | Fixed |  | [G4-RENDER-2026-11-29] |

## G5 — SensorsHost pipe 與 helper 生命週期

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| C-01 | Medium | Helper 沒有人監看、也不會被重新啟動 | Code | Fixed |  | [G5-SENSORS-2026-11-29] 實測 helper 被殺後自動重啟；缺 runtime 有明確 log 且不重試 |
| C-02 | Medium | Helper 不存在時，client 每輪用 `SpinWait` 半忙碌輪詢 2 秒，常駐耗 CPU（README 支援的「未裝 runtime」設定會永久觸發） | Code | Fixed |  | [G5-SENSORS-2026-11-29] 未重現（9 秒約 16 ms CPU）；client 輪詢已隨 C-07 移除 |
| C-03 | Medium | `SensorState` 沒有過期機制 | Code | Fixed |  | [G5-SENSORS-2026-11-29] |
| C-07 | Medium | 全域固定 pipe 名稱 + 預設 DACL + 不驗證對端 | Code | Fixed |  | [G5-SENSORS-2026-11-29] 採建議 B：app 當 server、隨機名稱、CurrentUserOnly、驗證 PID |
| C-08 | Low | 多 session 或殘留 helper | Code | Fixed |  | [G5-SENSORS-2026-11-29] 每個 app 各自的 pipe |
| C-09 | Low | Pipe 輸入完全沒有驗證 | Code | Fixed |  | [G5-SENSORS-2026-11-29] 含行長上限 |
| C-14 | Low | Parent watchdog 有漏洞 | Code | Fixed |  | [G5-SENSORS-2026-11-29] Job Object + PID watch；無 parent 即結束 |
| C-15 | Low | 串流節奏與 back‑pressure | Code | Fixed |  | [G5-SENSORS-2026-11-29] 實測音訊 30.2/s、metrics 1/s |
| C-18 | Low | NVML | Code | Fixed |  | [G5-SENSORS-2026-11-29] 未在多 GPU 或舊驅動上測試 |
| F-09 | Low | 缺 .NET 10 Runtime 時 helper 靜默失敗 | Code | Fixed |  | [G5-SENSORS-2026-11-29] RollForward=Major；GIF 側的提示見 D-14 |
| C-19 | Nit | `ReadCpu` 用 `ulong` 相減，`dIdle > dTotal` 時下溢，被夾成 100% | Code | Fixed |  | [G5-SENSORS-2026-11-29] |
| C-21 | Nit | Schema 沒有版本 | Code | Fixed |  | [G5-SENSORS-2026-11-29] 協定版本以 argv 交換；移除 CpuTemp，舊 zone 改 Rainbow |
| C-22 | Nit | `LocateHelper` 的 dev fallback | Code | Fixed |  | [G5-SENSORS-2026-11-29] |
| C-25 | Nit | 規則 3/4/7 小項 | Code | Fixed |  | [G5-SENSORS-2026-11-29] |
| F-19 | Nit | LocateHelper 的 dev fallback 在現行輸出佈局下永遠不會命中 | Code | Fixed |  | [G5-SENSORS-2026-11-29] SensorsHost 側；GifImportService 同樣寫法見 D-17 |

## G6 — 音訊擷取

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| C-04 | Medium | 音訊 NaN/Inf 會永久汙染 `_peaks`/`_smoothed`，使 JSON 序列化拋例外，整條 pipe（含 CPU/GPU）每約 1.5 秒斷線重連 | Code+HW | Fixed |  | [G6-AUDIO-2026-11-29] |
| C-05 | Medium | 重建請求有 lost‑wakeup 競態 | Code+HW | Fixed |  | [G6-AUDIO-2026-11-29] 切換到其他輸出再切回：使用者實機確認（2026-11-29）；斷電再上電未測 |
| C-06 | Medium | 播放停止後 loopback 不再送資料，`_bands` 凍結在最後一幀而不是淡出 | Code+HW | Fixed |  | [G6-AUDIO-2026-11-29] 本機未重現凍結；已加防護；停止後淡出使用者確認（2026-11-29） |
| C-10 | Low | 音訊重建、COM 呼叫與 `captureThread.Join()` 同步跑在串流迴圈內，任一處卡住就會凍結整個 helper 串流 | Code+HW | Fixed |  | [G6-AUDIO-2026-11-29] worker thread；卡住 20 秒即結束 helper 由 app 重啟，卡住情況未實測 |
| C-11 | Low | 持續性故障下的重建風暴 | Code+HW | Fixed |  | [G6-AUDIO-2026-11-29] 未實測 |
| C-12 | Low | `TryStartCapture` 失敗路徑沒有釋放已建立的 `MMDevice` / `WasapiLoopbackCapture` | Code | Fixed |  | [G6-AUDIO-2026-11-29] exclusive 佔用未實測 |
| C-13 | Low | 分析參數綁定在「FFT 幀」而非時間 / 頻率 | Code+HW | Fixed |  | [G6-AUDIO-2026-11-29] 192 kHz 實機重現並驗證；音樂下的頻譜使用者確認（2026-11-29） |
| C-20 | Nit | `OnDefaultDeviceChanged` 不分 role，Communications 預設裝置變更也會重建 capture | Code | Fixed |  | [G6-AUDIO-2026-11-29] |
| C-23 | Nit | 良性資料競爭 | Code | Fixed |  | [G6-AUDIO-2026-11-29] |
| C-24 | Nit | 文件 / 註解漂移（csproj、SensorContracts、ARCHITECTURE、AudioProvider 摘要） | Code | Fixed |  | [G6-AUDIO-2026-11-29] |

## G7 — 鍵盤 hook 與 scan code

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| A-02 | Medium | NumLock / Pause 的 scan code 對應錯誤 | Code+HW | Fixed |  | [G7-HOOK-2026-11-29] 使用者實機確認（2026-11-29） |
| A-03 | Medium | `WH_KEYBOARD_LL` hook 逾時後會被 Windows 靜默移除，程式無法偵測也不會重裝 | Code+HW | Fixed |  | [G7-HOOK-2026-11-29] 本機未重現（12 次逾時後仍在）；看門狗以人為移除驗證；Raw Input 未採用 |
| A-05 | Low | `SetWindowsHookExW` 失敗時 `StartAsync` 仍然成功返回，也沒有保留錯誤碼 | Code | Fixed |  | [G7-HOOK-2026-11-29] 與 E-18 一起修 |
| A-06 | Low | `[UnmanagedCallersOnly] HookProc` 完全沒有例外防護，任何 subscriber 拋例外都會讓程序直接 FailFast（潛在問題） | Code | Fixed |  | [G7-HOOK-2026-11-29] |
| A-11 | Low | Hook 不過濾 injected 事件，而且即使 Reactive 關閉也常駐一個全域 hook | Code | Fixed |  | [G7-HOOK-2026-11-29] Reactive 關閉時不裝 hook；忽略程式產生的按鍵 |
| E-18 | Low | Hook 安裝失敗（`IsInstalled == false`）沒有被檢查，Reactive 靜默失效 | Code | Fixed |  | [G7-HOOK-2026-11-29] 與 A-05 一起修；安裝失敗的情況未實測 |
| A-17 | Nit | `KeyEvent.KeyId` 對沒有 LED 的鍵填 0，和 ESCAPE 的 key id 相同 | Code | Fixed |  | [G7-HOOK-2026-11-29] 移除 `KeyId` |

## G8 — 裝置 HID I/O 與 profile

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| A-01 | Medium | HID I/O 是同步、非 overlapped、沒有逾時 | Code+HW | Fixed |  | [G8-DEVICE-2026-11-29] 真鍵盤 FPS 不變；不回應的裝置以 pipe 模擬 |
| A-04 | Medium | 讀到的 layout id 完全沒用 | Code+HW | Fixed |  | [G8-DEVICE-2026-11-29] 採完整修法與 vendor 規則；報告的「≠17 就警告」會誤報 layout 116；ISO 未在實機驗證 |
| A-08 | Low | `HidD_*` 回傳的是 1‑byte `BOOLEAN`，卻以 4‑byte `UnmanagedType.Bool` marshal | Code | Fixed |  | [G8-DEVICE-2026-11-29] |
| A-09 | Low | `ReadInfoAsync` 不驗證回應是不是對應的命令，也不檢查讀到的長度 | Code+HW | Fixed |  | [G8-DEVICE-2026-11-29] 回應會回顯命令（實機確認） |
| A-12 | Low | 規則 3 | Code | Fixed |  | [G8-DEVICE-2026-11-29] |
| A-13 | Low | 規則 7 | Code | Fixed |  | [G8-DEVICE-2026-11-29] `HidD_GetAttributes` 改為移除 |
| A-14 | Nit | `KeyboardProfile` 建構子沒有驗證（重複 KeyId、`Index` 與位置不符、Row/Col 越界、空表） | Code | Fixed |  | [G8-DEVICE-2026-11-29] |
| A-15 | Nit | 沒有被使用的 API | Code | Fixed |  | [G8-DEVICE-2026-11-29] 移除 flash 寫入；韌體效果已接上（X-03） |
| A-16 | Nit | Scope II 專屬常數（`LedCount`、`PacketsPerFrame`）和 profile 推導值並存，兩個來源可能漂移 | Code | Fixed |  | [G8-DEVICE-2026-11-29] |
| A-18 | Nit | 與 vendor 的時序不同 | Code+HW | Fixed |  | [G8-DEVICE-2026-11-29] 差異記在 `Win32KeyboardDevice` 註解 |
| X-03 | Low | 結束程式後鍵盤停在最後一幀：沒有送全黑或切回韌體效果 | Code+HW | Fixed |  | [G8-DEVICE-2026-11-29] 維護者選擇切回韌體效果（色彩循環，不寫 flash）；使用者目視確認（2026-11-29） |
| X-05 | Nit | zone 以 LED index 持久化，profile 的鍵表順序一變就對錯鍵；應改存 KeyId | Code | Fixed |  | [G8-DEVICE-2026-11-29] 舊的 `KeyIndices` 會讀入並轉換 |

## G9 — GIF 匯入與 .kbanim

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| D-01 | Medium | 匯入流程的未處理例外會經由 `async void` 讓常駐程式崩潰 | Code | Fixed |  | [G9-GIF-2026-11-29] 與 E-10 一起修 |
| D-02 | Medium | Helper 用內容偵測格式讀取任意檔案，可能啟用 GIF 以外的 ImageMagick coder | Code | Fixed |  | [G9-GIF-2026-11-29] 改名的 PNG、SVG 修正前可解碼，現在拒絕 |
| D-03 | Medium | Helper 沒有逾時、資源上限與取消機制，主程式結束後也不會被清掉 | Code | Fixed |  | [G9-GIF-2026-11-29] 60 秒上限、可取消、Job Object、2 GB 上限 |
| D-04 | Medium | 主程式在 UI 執行緒內用 Skia 解碼使用者 GIF，違反文件宣稱的設計不變量 | Code | Fixed |  | [G9-GIF-2026-11-29] 維護者選擇保留 helper；預覽一律由 helper 產生 |
| X-01 | Medium | Magick.NET 14.14.0 有已知弱點（NuGetAudit：NU1901 Low、NU1902 Moderate，共 60 個 build warning） | Code | Fixed |  | [G9-GIF-2026-11-29] Magick.NET 15.1.1；NuGetAudit 警告歸零 |
| D-05 | Low | 匯入可重入 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-06 | Low | `.kbanim` 原地覆寫且非原子 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-07 | Low | `Save` 靜默截斷 `cols`/`rows`（byte）與 frame 數（ushort），`Load` 也不檢查尾端資料 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-08 | Low | 同步檔案 I/O 與影像解碼跑在 UI 執行緒（規則 3） | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-10 | Low | 錯誤訊息未本地化（規則 1） | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-11 | Low | Magic strings 散落各處，`--preview` 跨程序合約字串沒有集中（規則 7） | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-12 | Low | 裁切座標四個值各自捨入，4:1 比例會漂移 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-13 | Low | Grid 尺寸寫死為 `CoreConstants`，沒有跟連線中的 `KeyboardProfile` 對應（§8 合約） | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-14 | Low | 忽略 helper 的 exit code | Code | Fixed |  | [G9-GIF-2026-11-29] |
| E-10 | Low | GIF 匯入沒有重入防護 | Code | Fixed |  | [G9-GIF-2026-11-29] 與 D-01、D-05 一起修 |
| D-15 | Nit | `TotalDurationMs` / `totalMs` 為 `int` 累加，可能溢位 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-16 | Nit | `Load` 遇到截斷檔時拋 `EndOfStreamException`，與文件宣稱的 `InvalidDataException` 不一致 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-17 | Nit | `LocateHelper` dev fallback 使用 `string.Replace`，會取代路徑中所有符合的片段 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-18 | Nit | Request 經由 `%TEMP%` JSON 傳遞，helper 完全信任 `OutputPath` | Code | Fixed |  | [G9-GIF-2026-11-29] 改用 stdin；輸出只建新檔 |
| D-19 | Nit | 裁切拖曳沒有處理 `PointerCaptureLost`，也不檢查滑鼠按鍵 | Code | Fixed |  | [G9-GIF-2026-11-29] 使用者實機拖曳確認（2026-11-29） |
| D-20 | Nit | 狀態列顯示的 frame 數來自 helper 回報，不是實際載入的數量 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-21 | Nit | `DelayMs` 保留 0–10 ms 的延遲，與瀏覽器慣例（≤10 ms 視為 100 ms）不同 | Code | Fixed |  | [G9-GIF-2026-11-29] |
| D-22 | Nit | 其他 | Code | Fixed |  | [G9-GIF-2026-11-29] 含首幀起播、`Pixels` 唯讀、版本策略註解 |

## G10 — 建置、發佈與 CI

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| F-01 | Medium | Workflow 層級 `contents: write`，`build-test` 也拿到寫入 token（還被 checkout 持久化進 `.git/config`） | Code | Fixed |  | [G10-BUILD-2026-11-29] workflow 尚未在 GitHub 上跑過 |
| F-02 | Medium | Actions 以可變 tag 釘選，包含持有寫入權限的第三方 `softprops/action-gh-release` | Code | Fixed |  | [G10-BUILD-2026-11-29] SHA 釘選＋Dependabot；release 改用內建 `gh`，不再有第三方 action |
| F-03 | Medium | 發佈包帶了 Magick.NET 8 個平台的原生庫，約 212 MB 是無用的 | Code | Fixed |  | [G9-GIF-2026-11-29] 隨 X-01 一併修好：`dist` 約 270 → 69 MB |
| F-04 | Medium | AOT／trim 警告沒有任何把關 | Code | Fixed |  | [G10-BUILD-2026-11-29] IL 警告視為錯誤，build 與 ILC 兩端都驗證；觸發時機維持原樣（只有 tag 與手動） |
| F-05 | Medium | App 自己的 restore 不涵蓋 helper | Code | Fixed |  | [G10-BUILD-2026-11-29] 全新 clone：修正前 NETSDK1004，修正後成功 |
| F-06 | Medium | Helper 複製 glob 寫死子專案輸出路徑 | Code | Fixed |  | [G10-BUILD-2026-11-29] 五種輸出配置驗證；缺 helper 會失敗 |
| F-07 | Low | Copy 只增不刪＋`dist\` 預設不清 → 過期檔案累積（實證 | Code | Fixed |  | [G10-BUILD-2026-11-29] |
| F-08 | Low | CI zip 不移除 `.pdb`，也不驗證包內容 | Code | Fixed |  | [G10-BUILD-2026-11-29] `tools/package.ps1`；`.pdb` 另存 artifact |
| F-10 | Low | `release` job 的 `if` 擋不住「在 tag 上手動 dispatch」，與註解不符 | Code | Fixed |  | [G10-BUILD-2026-11-29] |
| F-11 | Low | 發佈包沒有附 LICENSE／第三方授權聲明（Magick.NET／ImageMagick Apache‑2.0 等） | Code | Fixed |  | [G10-BUILD-2026-11-29] 打包時由實際套件產生 THIRD-PARTY-NOTICES |
| F-12 | Low | 沒有版本號注入，所有 release 的檔案版本都是 1.0.0.0 | Code | Fixed |  | [G10-BUILD-2026-11-29] 版本取自日期 tag（`v20260617-v2` → 2026.6.17.2） |
| F-13 | Low | 工具鏈與相依性未釘選（無 `global.json`、`10.0.x`、`windows-latest`、無 lock file、NuGetAudit 不擋） | Code | Fixed |  | [G10-BUILD-2026-11-29] 釘 SDK、NU1903／NU1904 視為錯誤、Dependabot。不用 lock file：ILCompiler 版本跟著 SDK 修補版變動 |
| F-14 | Low | 文件漂移 | Code | Fixed |  | Avalonia 12.2.0 已升級、`tools/CLAUDE.md` 指標已移除 [ENV-REFRESH-2026-11-29] |
| F-15 | Low | `${{ github.ref_name }}` 直接插值進 pwsh 指令（script injection 樣式） | Code | Fixed |  | [G10-BUILD-2026-11-29] |
| F-16 | Low | `build.ps1` | Code | Fixed |  | [G10-BUILD-2026-11-29] `-SkipRestore` 已移除 |
| F-17 | Low | `update_vendors.ps1` 追蹤未釘選的 `master` | Code | Fixed |  | [G10-BUILD-2026-11-29] 釘在目前的 commit 4306603a |
| X-02 | Low | `global.json` 未釘選 SDK：本機同時裝有 11.0.100 與 10.0.404，建置會選 11，CI 用 10.0.x | Code | Fixed |  | [G10-BUILD-2026-11-29] 10.0.404，rollForward latestFeature |
| F-18 | Nit | `AfterTargets="Build | Code | Fixed |  | [G10-BUILD-2026-11-29] SDK 10 的一般 build 不再產生 publish 內容 |
| F-20 | Nit | Helper 子目錄／exe 名稱在 csproj、build.ps1、C# 四處重複（規則 7，build 那一側） | Code | Fixed |  | [G10-BUILD-2026-11-29] csproj 端兩個屬性，其餘由打包檢查把關 |
| F-21 | Nit | csproj／腳本註解過期或規則編號錯誤 | Code | Fixed |  | [G10-BUILD-2026-11-29] |
| F-22 | Nit | AOT App 設了 `BuiltInComInteropSupport=true`（待驗證是否為無效開關） | Code | Fixed |  | [G10-BUILD-2026-11-29] 移除後 AOT 發佈、檔案對話框與系統匣驗證正常 |
| F-23 | Nit | CI 與 repo 衛生小項（無 `concurrency`／`timeout-minutes`、測試結果不上傳、`.claude/` 未忽略） | Code | Fixed |  | [G10-BUILD-2026-11-29] coverlet 先前已移除 |
| X-08 | Low | `build.cmd` 帶參數時以目前資料夾為根（`shift` 會移動 `%0`）；從別處執行時 SDK 不依 `global.json` | Code | Fixed |  | [G10-BUILD-2026-11-29] 驗證 F-16 時發現 |
| X-09 | Medium | 乾淨 clone 平行建置 solution 時 helper 被建兩次、互搶檔案（CS2012），由 G10 引入 | Code | Fixed |  | [CI-FIX-2026-11-29] CI 試跑時發現；helper 參照只移除必要屬性 |

## G11 — App UI 與平台服務其餘項

| ID | 嚴重度 | 摘要 | 查證 | 狀態 | Commit | 備註 |
| --- | --- | --- | --- | --- | --- | --- |
| E-12 | Low | 規則 7 | Code | Fixed |  | [G11-UI-2026-11-29] |
| E-13 | Low | 規則 4 | Code | Fixed |  | [G11-UI-2026-11-29] |
| E-15 | Low | Single instance | Code | Fixed |  | [G11-UI-2026-11-29] 啟動期間第二次啟動：修正前 12 次漏 11 次，修正後 0 次 |
| E-16 | Low | 每個 session 一個 Mutex，多個登入 session 會同時驅動同一把鍵盤 | Code | Fixed |  | [G11-UI-2026-11-29] 非 console session 讓出鍵盤；兩個實際登入的 session 未測 |
| E-17 | Low | 開機自啟只檢查值是否存在，exe 搬移後或在工作管理員停用後 UI 仍顯示「已啟用」 | Code | Fixed |  | [G11-UI-2026-11-29] 目標檔案已不存在才自動改指向；其他副本的登錄不動 |
| E-21 | Low | 可同時開多個 Zone Editor，各自持有 zone 副本，彼此覆寫 | Code | Fixed |  | [G11-UI-2026-11-29] |
| E-23 | Low | 規則 3 | Code | Won't fix |  | [G11-UI-2026-11-29] 剩下兩處刻意同步：設定檔在第一個視窗前讀取，非同步會先顯示預設值並可能被存回；日誌同步寫入，當機前最後一行才留得住。其餘先前各組已改 |
| E-24 | Nit | 在地化缺口 | Code | Fixed |  | [G11-UI-2026-11-29] |
| E-25 | Nit | 以 `--minimized` 啟動時，視窗會先顯示再隱藏（閃一下） | Code | Fixed |  | [G11-UI-2026-11-29] 修正前視窗可見 175 ms，修正後 0 |
| X-04 | Low | `KeyboardController`、hook 與關機流程沒有自動化測試 | Code | Fixed |  | [G11-UI-2026-11-29] controller、hook、關機清理；刻意改壞的五種版本都會被測試抓到 |
| X-06 | High | Avalonia 12.2 升級後沒有系統匣圖示：縮到系統匣後無法叫回或結束 | Code+HW | Fixed |  | [TRAY-ICON-2026-11-29] 由使用者回報；升級造成的迴歸 |
| X-07 | Low | 主視窗內容很長但看不出可以捲動（預設只見約 59%） | Code+HW | Fixed |  | [UI-LENGTH-2026-11-29] 由使用者提出；設定跟著選項顯示、捲軸常駐、底部提示 |
