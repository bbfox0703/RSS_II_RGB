# Code Audit — 區塊 D：GIF 匯入與 `.kbanim` 管線

> 依據：[`code-audit-2026-11-28-plan.md`](code-audit-2026-11-28-plan.md) §5、§8、§9、§10。
> 基準：`dev` 分支 HEAD `a838070`；行號皆以此 commit 為準。
> 性質：**純靜態審查**，未修改任何程式碼、未執行建置或測試、未讀取 `vendor/`。
> 硬體：本區塊沒有與鍵盤 HID 或音訊裝置相關的 finding，因此不需要實機驗證註記。

## 0. 審查範圍與分工邊界

| 端 | 檔案 | 本報告審查的部分 |
| --- | --- | --- |
| Helper | `src/RSS_II_RGB.GifBakeHost/Program.cs`、`RSS_II_RGB.GifBakeHost.csproj` | 全部 |
| 合約 / 格式 | `src/RSS_II_RGB.Core/Ipc/GifBakeContracts.cs`、`src/RSS_II_RGB.Core/Animation/KbAnim.cs` | 全部 |
| 主程式端 | `src/RSS_II_RGB.App/GifImportService.cs`、`GifCropWindow.axaml(.cs)` | 全部 |
| 主程式端（與 E 共用） | `MainViewModel.cs` | **只看** L127–129（`GifStatusText`）、L202、L234–287（`LoadGifAnimation` / `ImportGifAsync`）；`MainWindow.axaml(.cs)` 只看 GIF 按鈕與 `OnImportGif` |
| 播放端（與 B 共用） | `Core/Effects/Layers/GifLayer.cs` | **只看格式假設**（grid ↔ matrix 對應、越界處理）；熱路徑效能與 blend 交給 B |
| 參考（不審） | `KeyboardController.cs` L238–242、L379–389 | 只用來確認 `SetGifAnimation` → `Rebuild()` 的呼叫語意；執行緒安全問題屬於 E §6 重點 2 |
| 測試 | `tests/RSS_II_RGB.Core.Tests/KbAnimTests.cs` | 全部 |

**關於「是否已在初步線索中」欄位**：計畫書 §5 沒有獨立的「初步線索（待查證）」小節，所以本欄採三種標記：

- **是（§x 初步線索）**：計畫書其他區塊的初步線索已經明確點名本區塊的檔案（§4 的 `LocateHelper`、§6 的規則 7 magic strings）。
- **計畫已點名（§5 重點 n）**：沒有列在初步線索，但 §5「審查重點」已提出這個疑點。
- **否**：本次審查新發現的問題。

## 1. Findings 總覽

| # | 嚴重度 | 標題 | 位置 | 計畫標記 |
| --- | --- | --- | --- | --- |
| D-01 | Medium | 匯入流程的未處理例外會經由 `async void` 讓常駐程式崩潰 | `GifImportService.cs:80,111,176` → `MainWindow.axaml.cs:19` | 否 |
| D-02 | Medium | Helper 用內容偵測格式讀取任意檔案，可能啟用 GIF 以外的 ImageMagick coder | `GifBakeHost/Program.cs:51,108` | 否 |
| D-03 | Medium | Helper 沒有逾時、資源上限與取消機制，主程式結束後也不會被清掉 | `GifImportService.cs:148,193-194`；`Program.cs:51-52` | 計畫已點名（§5 重點 3） |
| D-04 | Medium | 主程式在 UI 執行緒內用 Skia 解碼使用者 GIF，違反文件宣稱的設計不變量 | `GifImportService.cs:30,117-127,154`；`ARCHITECTURE.md:121-123,168` | 計畫已點名（§5 重點 4） |
| D-05 | Low | 匯入可重入：bake 期間按鈕沒有停用，兩個 helper 會競爭同一個 `current.kbanim` | `MainWindow.axaml:80`、`MainWindow.axaml.cs:19-25` | 否 |
| D-06 | Low | `.kbanim` 原地覆寫且非原子；啟動時載入失敗被靜默吞掉，鍵盤整片變黑 | `KbAnim.cs:95-99`、`MainViewModel.cs:249-252` | 計畫已點名（§5 重點 2） |
| D-07 | Low | `Save` 靜默截斷 `cols`/`rows`（byte）與 frame 數（ushort），`Load` 也不檢查尾端資料 | `KbAnim.cs:22-31,109-111,142-161` | 計畫已點名（§5 重點 7、重點 1） |
| D-08 | Low | 同步檔案 I/O 與影像解碼跑在 UI 執行緒（規則 3） | `MainViewModel.cs:244,273`、`GifImportService.cs:111,121,154` | 否 |
| D-09 | Low | GIF 匯入或載入失敗都沒有寫入日誌 | `MainViewModel.cs:249,283`；`GifImportService.cs:124,157,198` | 否 |
| D-10 | Low | 錯誤訊息未本地化（規則 1） | `GifImportService.cs:50,56,94,172,191,196`；`Program.cs:27,43,97,112` | 否 |
| D-11 | Low | Magic strings 散落各處，`--preview` 跨程序合約字串沒有集中（規則 7） | `GifImportService.cs:110,112,135,139,175,234,236`；`Program.cs:21` | 是（§6 初步線索：規則 7） |
| D-12 | Low | 裁切座標四個值各自捨入，4:1 比例會漂移；小 GIF 可能裁出 1×1 | `GifCropWindow.axaml.cs:82,86,165,251-259` | 計畫已點名（§5 重點 5） |
| D-13 | Low | Grid 尺寸寫死為 `CoreConstants`，沒有跟連線中的 `KeyboardProfile` 對應（§8 合約） | `GifImportService.cs:81-89`、`GifCropWindow.axaml.cs:22-23`、`GifLayer.cs:36-45` | 否 |
| D-14 | Low | 忽略 helper 的 exit code；缺少 .NET Runtime 時錯誤訊息無法辨識 | `GifImportService.cs:193-196` | 否 |
| D-15 | Nit | `TotalDurationMs` / `totalMs` 為 `int` 累加，可能溢位 | `KbAnim.cs:38-49`、`Program.cs:55,91` | 否 |
| D-16 | Nit | `Load` 遇到截斷檔時拋 `EndOfStreamException`，與文件宣稱的 `InvalidDataException` 不一致 | `KbAnim.cs:130-161` | 計畫已點名（§5 重點 1） |
| D-17 | Nit | `LocateHelper` dev fallback 使用 `string.Replace`，會取代路徑中所有符合的片段 | `GifImportService.cs:236` | 是（§4 初步線索 #2） |
| D-18 | Nit | Request 經由 `%TEMP%` JSON 傳遞，helper 完全信任 `OutputPath` | `GifImportService.cs:175-177`、`Program.cs:39-40,101` | 計畫已點名（§5 重點 6） |
| D-19 | Nit | 裁切拖曳沒有處理 `PointerCaptureLost`，也不檢查滑鼠按鍵 | `GifCropWindow.axaml.cs:93-146` | 否 |
| D-20 | Nit | 狀態列顯示的 frame 數來自 helper 回報，不是實際載入的數量 | `MainViewModel.cs:278-279` | 否 |
| D-21 | Nit | `DelayMs` 保留 0–10 ms 的延遲，與瀏覽器慣例（≤10 ms 視為 100 ms）不同 | `Program.cs:131-139` | 否 |
| D-22 | Nit | 其他：動畫相位沒有在匯入時歸零、`FrameAt` 線性掃描、`Frame.Pixels` 可變、Skia 與 Magick 的畫布尺寸可能不同、版本欄位沒有向前相容策略 | 見 §2 | 否 |

統計：Critical 0、High 0、Medium 4、Low 10、Nit 8。

---

## 2. Findings 詳述

### D-01 — Medium — 匯入流程的未處理例外會經由 `async void` 讓常駐程式崩潰

- **位置**：`src/RSS_II_RGB.App/GifImportService.cs:80`（`OutputPath()`）、`:111`（`Directory.CreateDirectory`）、`:176-177`（`File.WriteAllTextAsync`，位於 L178 的 `try` 之前）；`src/RSS_II_RGB.App/MainViewModel.cs:259-260`（`await GifImportService.ImportAsync` 沒有包在 try 內）；`src/RSS_II_RGB.App/MainWindow.axaml.cs:19-25`（`async void OnImportGif` 沒有 try/catch）；`src/RSS_II_RGB.App/Program.cs:33`（沒有任何全域 `UnhandledException` handler）。
- **觸發情境**：
  1. `%LOCALAPPDATA%\RSS_II_RGB\anims` 已經以**檔案**形式存在、ACL 拒絕寫入，或 LocalAppData 被重導到離線的網路磁碟 → `Directory.CreateDirectory` 拋出 `IOException` / `UnauthorizedAccessException`。
  2. `%TEMP%` 磁碟已滿、被清理工具鎖住，或 `TMP` 指向不存在的路徑 → `File.WriteAllTextAsync` 拋出例外。
  3. `OpenFilePickerAsync` 或 `ShowDialog` 在平台層失敗。
- **根因**：`ImportAsync` 只在「helper 啟動與讀取 stdout」那一段（L178–205）有 `try`。上面這些呼叫都在 try 外面，`MainViewModel.ImportGifAsync` 只保護了 `KbAnim.Load` 那一段（L271–286）。例外會一路傳到 `async void` 事件處理常式，重新拋到 Avalonia dispatcher 上。整個專案又沒有註冊 `Dispatcher.UIThread.UnhandledException` 或 `AppDomain.UnhandledException`，所以系統匣常駐程式會直接終止，鍵盤燈光控制隨之中斷。
- **建議修法**：
  - 在 `ImportAsync` 外層（或 `MainViewModel.ImportGifAsync` 內）包一層 `try { … } catch (Exception ex) { return GifImportOutcome.Failed(ex.Message); }`，並把 `File.WriteAllTextAsync` 移進 L178 的 try。
  - `OnImportGif` 這類 `async void` 事件處理常式一律加最外層 try/catch 並寫入日誌（可在區塊 E 統一規範）。
  - 屬於 E 的範圍，但建議一併處理：在 `App` 註冊全域 unhandled exception handler 寫日誌。
- **是否已在初步線索中**：否。

### D-02 — Medium — Helper 用內容偵測格式讀取任意檔案，可能啟用 GIF 以外的 ImageMagick coder

- **位置**：`src/RSS_II_RGB.GifBakeHost/Program.cs:51`（`new MagickImageCollection(req.SourceGifPath)`）、`:108`（`--preview` 模式同樣如此）；`GifImportService.cs:41`（只有 `*.gif` 的 picker filter）。
- **觸發情境**：使用者從網路下載一個副檔名為 `.gif` 的檔案（或在檔案對話框輸入其他檔名，繞過 `*.gif` filter）。ImageMagick 依**檔案內容的 magic bytes** 選擇 coder，而不是依副檔名。所以一個實際內容是 SVG / MVG / MSL / PS 等格式的「.gif」，會交給對應的 coder 解析。歷史上這類 coder 可以讀取本機其他檔案（例如 MVG 的 `image over … 'path'`、`text:`），MSL 甚至可以寫檔（ImageTragick 類型的攻擊）。Helper 以使用者身分執行，可能造成以使用者權限任意寫檔。
- **根因**：沒有指定 `MagickReadSettings.Format = MagickFormat.Gif`，沒有事先驗證檔頭 `GIF87a`/`GIF89a`，也沒有設定 ImageMagick security policy 來限制允許的 coder。
- **建議修法**：
  1. 讀取前先檢查前 6 bytes 是否為 `GIF87a`/`GIF89a`，不是就回傳 `Fail`。
  2. 用 `new MagickImageCollection(path, new MagickReadSettings { Format = MagickFormat.Gif })` 強制使用 GIF coder（bake 與 preview 都要改）。
  3. 啟動時用 Magick.NET 的 security policy 機制（例如 `MagickNET.SetSecurityPolicy` / 自訂 `policy.xml`）只允許 GIF（讀）與 PNG（寫）。
- **待驗證**：這是靜態推論。Magick.NET-Q8-AnyCPU 14.14.0 實際內建哪些 coder（MSL/MVG/SVG/TEXT 是否存在）、是否附帶預設 policy，需要用 `MagickNET.SupportedFormats` 實際列出確認，再決定最終嚴重度。
- **是否已在初步線索中**：否。§9 的「不受信任輸入：使用者 GIF」只是審查面向，沒有點出格式偵測的問題。

### D-03 — Medium — Helper 沒有逾時、資源上限與取消機制，主程式結束後也不會被清掉

- **位置**：`GifImportService.cs:148`（preview：`await proc.WaitForExitAsync()`）、`:193-194`（bake：`ReadToEndAsync` + `WaitForExitAsync`，都沒有 token 或逾時）；`GifBakeHost/Program.cs:51-52`（一次把所有 frame 讀進記憶體，再 `Coalesce()`）。
- **觸發情境**：
  - 解析度高、frame 數多的 GIF（例如 2000×2000、1000 frames）。`MagickImageCollection` 會一次解碼全部 frame，`Coalesce` 又把每一 frame 展開成完整畫布。Q8 RGBA 約 4 B/px，2000×2000×1000 約 16 GB。依 ImageMagick 的 resource 設定，可能耗盡記憶體，或把 pixel cache 溢寫到 `%TEMP%` 的磁碟，執行數十分鐘甚至塞滿系統磁碟。
  - 惡意 GIF（logical screen 宣告 65535×65535、極多 frame 等 decompression bomb）。
  - 在此期間，UI 會一直顯示「Processing GIF… please wait.」，**沒有取消按鈕**，也沒有任何逾時。
  - 使用者從系統匣結束程式時，helper 不會被 kill（沒有 Job Object 或父 PID watchdog；SensorsHost 有 watchdog，GifBakeHost 沒有），會繼續消耗資源，直到完成後寫入 `current.kbanim`。
- **根因**：helper 是 one-shot 設計，預設「很快結束」；但輸入不受信任，所以實際上沒有任何保證。
- **建議修法**：
  1. Helper 端：設定 `ResourceLimits`（`Width`/`Height`/`Area`/`Memory`/`Disk`/`ListLength`/`Time`）。用 `MagickReadSettings` 先讀第一 frame 的尺寸（或用 `MagickImageInfo` / ping）檢查是否超過上限。另外可考慮逐 frame 讀取（例如 `FrameIndex`/`FrameCount`），自己用前一 frame 做合成，避免把全部 frame 同時放在記憶體。
  2. App 端：`WaitForExitAsync(cts.Token)` 搭配逾時（例如 60 秒）；逾時或取消時呼叫 `proc.Kill(entireProcessTree: true)`。把 helper 加入 `KILL_ON_JOB_CLOSE` 的 Job Object（要透過 Windows 專案的介面實作，以符合規則 4），或比照 SensorsHost 傳入父 PID。
  3. UI：處理中顯示「取消」按鈕。
- **待驗證**：Magick.NET 14.x 的預設 `ResourceLimits` 實際數值需在執行期確認。
- **是否已在初步線索中**：計畫已點名（§5 重點 3）。

### D-04 — Medium — 主程式在 UI 執行緒內用 Skia 解碼使用者 GIF，違反文件宣稱的設計不變量

- **位置**：`GifImportService.cs:117-127`（`new Bitmap(gifPath)`，失敗才退回 helper）、`:154`（fallback 時再把 helper 產生的 PNG 解碼）、`:30-31`（XML 註解寫「so the AOT app never decodes a GIF itself」）；`docs/ARCHITECTURE.md:121-123`（「the native GIF decoder … kept out of the main app entirely」）、`:168`。
- **觸發情境**：使用者選了一個 logical screen 很大的 GIF（例如 16384×16384）。Skia 在主程序的 UI 執行緒同步解碼第一 frame，約需 1 GB 記憶體。UI 會凍結，常駐程式的記憶體暴增，極端情況可能 OOM。主程序也因此直接暴露在 Skia GIF 解碼器的攻擊面上，而這正是設計原本想隔離的部分。
- **根因**：為了讓裁切視窗能預覽，優先採用最方便的 Avalonia `Bitmap`，但沒有把「主程式不解碼不受信任影像」當成硬性規則；文件也沒有同步更新。
- **建議修法**（二擇一）：
  - **維持隔離**：一律走 helper `--preview`，並由 helper 輸出**縮小過、有尺寸上限**的 PNG（例如長邊 ≤ 1024，同時把原始尺寸放進 `GifBakeResult` 回傳，讓座標換算使用原始尺寸）。主程式只解碼這個受控的 PNG。
  - **接受現況**：修改 `ARCHITECTURE.md` 與 `GifImportService` 的註解，明講「預覽第一 frame 由 Skia 在主程序解碼」。在呼叫 `new Bitmap` 前先讀 GIF 檔頭（logical screen 寬高位於 offset 6–9）做尺寸上限檢查，並把解碼移到 `Task.Run`。
- **是否已在初步線索中**：計畫已點名（§5 重點 4）。

### D-05 — Low — 匯入可重入：bake 期間按鈕沒有停用，兩個 helper 會競爭同一個 `current.kbanim`

- **位置**：`MainWindow.axaml:80`（Import 按鈕沒有 `IsEnabled` 綁定）、`MainWindow.axaml.cs:19-25`；`GifImportService.cs:112`（固定的輸出路徑）。
- **觸發情境**：大型 GIF 的 bake 需要幾秒。裁切對話框關閉後主視窗又能操作，使用者在「Processing GIF…」期間再按一次 Import，選第二個 GIF 並送出：
  - 兩個 helper 都 `File.Create` 同一路徑（`FileShare.None`），後到者拿到 `IOException` → 顯示「GIF 匯入失敗：The process cannot access the file…」。
  - 或者第一個流程的 `KbAnim.Load`（`FileShare.Read`）剛好和第二個 helper 的 `File.Create` 重疊，導致讀取失敗或讀到截斷內容。
  - 或者兩者先後成功，但流程 A 的 continuation 讀到的是 B 寫入的內容，卻把 A 的 `GifSourcePath`/`GifCrop`/`FrameCount` 寫進設定。持久化狀態變得不一致，下次再裁切時會以錯誤的來源和裁切框重新播種。
- **根因**：`async void` 事件處理常式沒有重入保護；輸出路徑是單一固定檔名。
- **建議修法**：在 `MainViewModel` 加入 `IsImportingGif` 旗標並綁定到按鈕的 `IsEnabled`（或改成 `[RelayCommand]` 的 `AsyncRelayCommand`，它預設不允許並行執行）。輸出改成每次唯一的暫存檔名，成功後再 rename（與 D-06 一起處理）。
- **是否已在初步線索中**：否。

### D-06 — Low — `.kbanim` 原地覆寫且非原子；啟動時載入失敗被靜默吞掉，鍵盤整片變黑

- **位置**：`KbAnim.cs:95-99`（`File.Create(path)` 直接截斷）；`GifBakeHost/Program.cs:101`；`GifImportService.cs:112`（永遠是同一個 `current.kbanim`）；`MainViewModel.cs:249-252`（裸 `catch` → `GifNone`）。
- **查證後的範圍限縮**：計畫書擔心「bake 中途失敗會留下半個檔案」。實際上 `Save` 只在**所有 frame 都已在記憶體中解碼完成之後**才呼叫（`Program.cs:57-101`），Magick 解碼失敗、OOM、格式錯誤等最常見的失敗都發生在 `File.Create` 之前，不會動到舊檔。剩下的風險只在寫入當下：磁碟已滿、helper 在寫入中被 kill 或防毒軟體攔截，以及 D-05 的並行寫入。
- **觸發情境**：寫入中途失敗 → `current.kbanim` 只剩一部分。當下這次 app 仍在播放記憶體中的舊動畫，使用者不會察覺；**下次啟動**時 `LoadGifAnimation` 拋出 `EndOfStreamException`，被裸 catch 吞掉。這時 `SelectedEffect` 仍從設定還原為 `Gif`，而 `_gifAnim == null`，`KeyboardController.cs:385-388` 退回黑色 `SolidLayer` → 整個鍵盤變黑。狀態列只顯示「No GIF imported.」，日誌也沒有記錄。
- **另一個變體**：bake 成功但隨後 `KbAnim.Load(outcome.AnimPath)` 失敗（`MainViewModel.cs:283`）。設定裡的 `GifAnimPath` 指向同一個檔案，但 `GifSourcePath`/`GifCrop` 仍是舊值，下次啟動會載入新內容並搭配舊名稱。
- **建議修法**：
  1. `KbAnim.Save(string)` 改成先寫 `path + ".tmp"`、`Flush(flushToDisk: true)`，再 `File.Move(tmp, path, overwrite: true)`（或用 `File.Replace` 保留 `.bak`）。
  2. 啟動時載入失敗要寫日誌（見 D-09），並把 `SelectedEffect` 降級為非 Gif 的效果，或在狀態列顯示「上次匯入的 GIF 無法讀取，請重新匯入」，不要使用與「從未匯入」相同的文案。
- **是否已在初步線索中**：計畫已點名（§5 重點 2）；嚴重度依上述查證下修。

### D-07 — Low — `Save` 靜默截斷 `cols`/`rows`（byte）與 frame 數（ushort），`Load` 也不檢查尾端資料

- **位置**：`KbAnim.cs:22-31`（建構子只檢查 `> 0`，沒有上限）、`:109-111`（`(byte)Cols`、`(byte)Rows`、`(ushort)Frames.Count`）、`:142-161`（`Load` 讀完 `count` 個 frame 就回傳，不檢查是否到 EOF）；`GifBakeHost/Program.cs:46-47`（`req.Cols > 0 ? req.Cols : …`，沒有上限）、`:62`、`:68`。
- **觸發情境**：
  - **Frame 數 > 65,535**（例如把長影片轉成的 GIF）：`(ushort)70000 = 4464`。檔頭只記錄 4464 frame，但所有 frame 的資料都會寫出；`Load` 只讀前 4464 個，其餘被忽略且不報錯。`GifBakeResult.FrameCount` 仍回報 70000，狀態列顯示錯誤的數量（D-20）。如果剛好是 **65,536 frame**，則 `count = 0` → `new KbAnim(…, frames: [])` 拋出「needs at least one frame」→ bake 明明回報成功，匯入卻失敗，錯誤訊息令人困惑。
  - **`Cols`/`Rows` > 255**（目前 UI 不會送出，但 request 是 `%TEMP%` 裡的 JSON，`GifBakeRequest` 也是公開合約）：`Cols = 300` → 寫入 `44`，`Load` 依 44×rows 切 frame，得到**錯位的垃圾動畫但不報錯**；`Cols = 256` → 寫入 `0` → `Load` 把像素資料誤讀成 delay，最後由建構子拋例外。`Cols` 極大（例如 100000）時，helper 端 `Resize` 與 `new Rgb[cols*rows]` 會配置巨量記憶體或溢位。
- **根因**：格式上限（byte/ushort）沒有回推到建構子與 request 驗證；`Load` 沒有做結構完整性檢查。
- **建議修法**：
  1. `KbAnim` 建構子驗證 `cols is >= 1 and <= 255`、`rows is >= 1 and <= 255`、`frames.Count <= ushort.MaxValue`，不符合就拋 `ArgumentOutOfRangeException`，避免任何路徑寫出不一致的檔案。
  2. Helper 驗證 request：`Cols`/`Rows` 限制在 1..64（或與 profile 一致），frame 數超過上限時明確 `Fail`（或在 65,535 處截斷並回報實際數量）。
  3. `Load` 在可取得長度時（`stream.CanSeek`）先驗證 `stream.Length == 9 + count × (2 + cols×rows×3)`，不符合就拋 `InvalidDataException`。
- **是否已在初步線索中**：計畫已點名（§5 重點 7：byte 截斷；§5 重點 1：frame 數）。

### D-08 — Low — 同步檔案 I/O 與影像解碼跑在 UI 執行緒（規則 3）

- **位置**：`MainViewModel.cs:244`（啟動時 `KbAnim.Load`）、`:273`（匯入後 `KbAnim.Load`）；`GifImportService.cs:111`（`Directory.CreateDirectory`）、`:121`、`:154`（`new Bitmap(...)` 同步解碼）。`MainViewModel.cs:281` 的 `_settings.Save()` 屬於 E 的審查範圍（§6 重點 3）。
- **觸發情境**：正常的 `.kbanim` 很小（432 B/frame），實際影響有限；但 `.kbanim` 位於使用者可寫的位置，屬於不受信任輸入。被換成大檔案時，啟動時的 `Load` 會在 UI 執行緒逐 byte 讀取（`BinaryReader.ReadByte` × 3 / pixel），可能讓 UI 凍結數秒。大型 GIF 的 Skia 解碼也會凍結 UI（D-04）。
- **根因**：CLAUDE.md 規則 3 要求「all I/O … are async」，這幾處沒有遵守。
- **建議修法**：新增 `KbAnim.LoadAsync(string, CancellationToken)`（先 `await File.ReadAllBytesAsync`，或用 `FileOptions.Asynchronous` 搭配 `ReadExactlyAsync`，再從 `MemoryStream`/`ReadOnlySpan<byte>` 解析，順便消除逐 byte 讀取），並在解析前用 D-07 的長度檢查擋掉異常大小。`Bitmap` 解碼包在 `Task.Run` 裡。
- **是否已在初步線索中**：否。

### D-09 — Low — GIF 匯入或載入失敗都沒有寫入日誌

- **位置**：`MainViewModel.cs:249-252`（裸 `catch`，無日誌）、`:283-286`（只更新狀態列）；`GifImportService.cs:124-127`（Skia 解碼失敗，刻意吞掉的 fallback）、`:157-160`（preview 失敗 → `null`，原因遺失）、`:198-201`、`:220-223`（`ParseResult` 的逐行嘗試，屬刻意設計，可接受）。
- **觸發情境**：使用者回報「GIF 匯入失敗」或「重開後鍵盤全黑」（D-06）時，`%LOCALAPPDATA%\RSS_II_RGB\Logs\` 裡找不到任何線索；helper 的 exit code 與 Magick 例外類型也都遺失。
- **根因**：`MainViewModel` 與 `GifImportService` 都沒有取得 `ILogSink`。
- **區分**（§9 例外處理）：L124（Skia 失敗 → fallback）與 L220（非 JSON 行）屬於**刻意的盡力而為**；L157（preview 整體失敗）、L249（啟動載入失敗）屬於**吞掉的錯誤**，應該記錄。
- **建議修法**：把 `ILogSink` 注入 `MainViewModel`（或 `GifImportService` 改為帶有 log 的實例類別）。在 L157、L198、L249、L283 寫入 `Warning`/`Error`，內容包含 helper exit code（見 D-14）。
- **是否已在初步線索中**：否。

### D-10 — Low — 錯誤訊息未本地化（規則 1）

- **位置**：`GifImportService.cs:50`（「The selected file has no local path.」）、`:56`（「Could not read the GIF.」）、`:94`（「Bake failed.」）、`:172`（「GifBakeHost.exe not found.」）、`:191`、`:196`；`GifBakeHost/Program.cs:27,43,97,112`；`MainViewModel.cs:267,285` 把上述字串或 `ex.Message` 代入 `L.GifImportFailedFormat`。
- **觸發情境**：繁體中文 OS 下，狀態列會顯示「GIF 匯入失敗：GifBakeHost.exe not found.」這類中英混雜的文字。
- **根因**：錯誤用自由字串跨越 helper 與 App 的邊界傳遞，`L.cs` 沒有對應的 key。
- **建議修法**：在 `GifBakeResult` 增加 `ErrorCode` 列舉（例如 `NotAGif`、`TooLarge`、`NoFrames`、`DecodeFailed`、`WriteFailed`），App 端用 `L.cs` 對應成本地化文案；`Error` 字串只保留給日誌使用。App 內部的固定錯誤字串也改用 `L.xxx`。
- **是否已在初步線索中**：否。

### D-11 — Low — Magic strings 散落各處，`--preview` 跨程序合約字串沒有集中（規則 7）

- **位置**：
  - `GifImportService.cs:110`（`"RSS_II_RGB"`，與已存在的 `AppConstants.AppFolderName` 重複）、`:110`（`"anims"`）、`:112`（`"current.kbanim"`）、`:135`（`"rss_gifprev_"`）、`:139`（`"--preview"`）、`:175`（`"rss_gifbake_"`）、`:234`（`"gifbakehost"`、`"RSS_II_RGB.GifBakeHost.exe"`，後者也出現在 `RSS_II_RGB.App.csproj`）、`:236`（`"RSS_II_RGB.App"`、`"RSS_II_RGB.GifBakeHost"`）。
  - `GifBakeHost/Program.cs:21`（`"--preview"`）：與 App 端各自寫死同一個字串，屬於跨程序合約，任一邊改名都會無聲失效。
  - `KbAnim.cs:104-107,133`（`'K','B','A','N'` 寫兩次），格式 magic 建議改成單一 `const`/`ReadOnlySpan<byte>`。
- **建議修法**：`--preview` 與 helper exe 名稱移到 `CoreConstants`（App 與 helper 都參照 Core）；路徑片段與暫存檔前綴移到 `AppConstants`，並改用現有的 `AppFolderName`；KBAN magic 改成 `KbAnim` 內的私有常數。
- **是否已在初步線索中**：是（§6 初步線索：規則 7 列出 `"anims"`、`"current.kbanim"`、helper 子目錄與 exe 名稱）。本報告補充 `--preview` 跨程序重複與 `AppFolderName` 已有常數卻沒有使用這兩點。

### D-12 — Low — 裁切座標四個值各自捨入，4:1 比例會漂移；小 GIF 可能裁出 1×1

- **位置**：`GifCropWindow.axaml.cs:251-259`（`OnOk` 對 x/y/w/h 各自 `Math.Round(... / _scale)`）、`:82`、`:86`（`DefaultCrop` 使用 `Math.Round`，預設是銀行家捨入）、`:165`（`MinBox` 以**顯示像素**為單位）。
- **觸發情境**：
  - 50×50 的 GIF：`DefaultCrop` 算出 `h = Math.Round(12.5) = 12`（銀行家捨入），`w = 50` → 50:12 ≈ 4.17:1。helper 以 `IgnoreAspectRatio` 縮到 24×6，水平方向壓縮約 4%。
  - 32×32 的 GIF（`_scale = min(760/32, 520/32) = 16.25`）：使用者拖出剛好 `MinBox = 8` 顯示像素寬的框 → `w = round(0.49) = 0 → 1`、`h = round(0.12) = 0 → 1` → 送出 **1×1** 的裁切框，被放大成單一顏色的 24×6。
- **根因**：比例鎖定只在顯示座標空間成立，換算回來源像素時沒有重新施加 4:1 約束；最小尺寸也沒有以來源像素表達。
- **建議修法**：`OnOk` 先算 `w = round(_cropW / _scale)`，再推導 `h = max(1, round(w × AspectH / AspectW))`，若 `y + h > _srcHeight` 就反推 `w`；最小框改成來源像素至少 `AspectW/AspectH` 的整數倍（例如 ≥ 4×1）。這些換算可以抽成純函式並加入單元測試（見 §4）。
- **查證結果**：§5 重點 5 的「`ClampCrop` 的 `iw - x` 為 0」**不成立**，見 §5 排除說明。
- **是否已在初步線索中**：計畫已點名（§5 重點 5）。

### D-13 — Low — Grid 尺寸寫死為 `CoreConstants`，沒有跟連線中的 `KeyboardProfile` 對應（§8 合約）

- **位置**：`GifImportService.cs:81-89`（request 沒有設定 `Cols`/`Rows`，走 `GifBakeContracts.cs:24-25` 的 `CoreConstants` 預設值）；`GifCropWindow.axaml.cs:22-23`（比例同樣取自 `CoreConstants`）；`GifLayer.cs:36-45`（以 `key.Row * cols + key.Col` 對應，沒有縮放）；`KbAnim.Load` 不檢查 grid 是否符合 profile。
- **§8 檢查點「grid 尺寸 vs matrix」**：目前 `ScopeIILayout.Profile` 由 `CoreConstants.MatrixRows/MatrixCols` 建構（`ScopeIILayout.cs:142`），Factory 也對所有 PID 回傳同一個 profile（區塊 A 的初步線索），所以**目前一致、沒有錯誤**。但 `KeyboardProfile` 明確設計成可依裝置變化（`KeyboardProfile.cs:3-11`）。若之後加入 matrix 不是 24×6 的 profile：
  - grid 比 matrix 小 → 超出範圍的鍵維持黑色（`Compositor` 每層都會 `scratch.Clear()`，所以 `GifLayer.cs:10-11` 註解所說的「stay black」成立）；
  - grid 比 matrix 大 → 多出來的 cell 被忽略；
  - 兩種情況都會產生裁切或偏移，而不是縮放，且舊的 `.kbanim` 會靜默套用到新 profile。
- **建議修法**：`ImportAsync` 接受 `KeyboardProfile`（或 cols/rows）並寫入 request，裁切視窗比例也用同樣的值；`LoadGifAnimation` 載入後若 `anim.Cols/Rows` 與目前 profile 不同，就記錄警告並提示重新匯入（或讓 `GifLayer` 以最近鄰縮放對應）。
- **是否已在初步線索中**：否（§8 列為檢查點，本報告確認「目前一致、未來有風險」）。

### D-14 — Low — 忽略 helper 的 exit code；缺少 .NET Runtime 時錯誤訊息無法辨識

- **位置**：`GifImportService.cs:193-196`。
- **觸發情境**：helper 是 framework-dependent 的 .NET 10 console 程式（`GifBakeHost.csproj` 沒有 `SelfContained`）。使用者沒有安裝 .NET 10 Runtime 時，apphost 只會往 stderr 輸出訊息（沒有被 redirect）並以非零 exit code 結束，stdout 沒有 JSON → UI 顯示「GIF 匯入失敗：No result from GifBakeHost.」。README（L102–108）雖有說明需要 Runtime，但 UI 沒有任何提示。Helper 因 native crash 或 `FailFast` 結束時，也會落到同一個訊息。
- **建議修法**：讀取 `proc.ExitCode`，並 `RedirectStandardError` 收集 stderr 前幾行寫入日誌。若 exit code 屬於 apphost 的「找不到 runtime」類別（例如 `0x80008096` 系列；確切值需實測確認），就顯示「需要安裝 .NET 10 Runtime」的本地化訊息。
- **是否已在初步線索中**：否。

### D-15 — Nit — `TotalDurationMs` / `totalMs` 為 `int` 累加，可能溢位

- **位置**：`KbAnim.cs:38-49`（`int acc`）、`GifBakeHost/Program.cs:55,91`（`int totalMs`）。
- **觸發情境**：65,535 frames × 每 frame 最大 65,535 ms ≈ 4.29×10⁹ > `int.MaxValue`。這可以由手工製作的 `.kbanim`（約 28 MB）觸發，從 GIF 則需要約 32,769 個最大延遲的 frame。在 unchecked context 下會繞回：若 `TotalDurationMs <= 0`，`FrameAt` 固定回傳第 0 frame；若繞回成小的正數，後段 frame 永遠不會顯示。**不會崩潰**，只是播放錯誤。
- **建議修法**：`_frameEndMs` 與 `TotalDurationMs` 改用 `long`（`FrameAt` 原本就把 `elapsed` 轉成 `long`），或在建構子以 `checked` 拒絕超大總長。
- **是否已在初步線索中**：否。

### D-16 — Nit — `Load` 遇到截斷檔時拋 `EndOfStreamException`，與文件宣稱的 `InvalidDataException` 不一致

- **位置**：`KbAnim.cs:130-161`。
- **說明**：magic 與版本錯誤會拋 `InvalidDataException`，但截斷檔、`cols`/`rows = 0`、`count = 0` 會依序拋出 `EndOfStreamException` / `ArgumentException`。目前的呼叫端都用裸 catch 或 `catch (Exception)`，所以不會出錯；但 API 語意不一致，未來呼叫端若只 catch `InvalidDataException` 就會漏接。
- **查證結果（§5 重點 1）**：「frame 數極大 × 每 frame 配置」**不構成記憶體放大**。每個 frame 是在讀取像素前才配置，截斷檔會在最多多配置一個 frame（最大 255×255×3 B ≈ 195 KB）後拋出例外；另外 `new Frame[count]` 最多約 512 KB。總配置量與檔案大小呈線性，不會因一個小檔案而爆量。`cols × rows = 0` 時每個 frame 只讀 2 bytes，最後由建構子拋例外，同樣不會無限迴圈。
- **建議修法**：在 `Load` 內把 `EndOfStreamException` 與 `ArgumentException` 包成 `InvalidDataException("Truncated or malformed .kbanim", inner)`，並在讀取 frame 前先驗證 `cols`、`rows`、`count` 都大於 0（搭配 D-07 的長度檢查）。
- **是否已在初步線索中**：計畫已點名（§5 重點 1）。

### D-17 — Nit — `LocateHelper` dev fallback 使用 `string.Replace`，會取代路徑中所有符合的片段

- **位置**：`GifImportService.cs:236`。
- **觸發情境**：repo clone 在名稱含 `RSS_II_RGB.App` 的目錄底下（例如 `D:\RSS_II_RGB.App\src\RSS_II_RGB.App\bin\Debug\net10.0-windows\`），兩處都會被取代，得到不存在的路徑 → dev 環境出現「GifBakeHost.exe not found.」。部署環境會先命中 L234 的 `gifbakehost\` 子目錄；即使沒命中，若安裝路徑不含該字串，`Replace` 也不會改變任何內容，只是多查一次 app 自己的目錄，沒有安全疑慮。
- **建議修法**：改成從 `baseDir` 往上找到 `src` 目錄，再組出 sibling 專案路徑（或只取代最後一次出現的片段），或以 `#if DEBUG` 限定 dev fallback。與 `SensorService.LocateHelper` 共用同一個實作（區塊 C）。
- **是否已在初步線索中**：是（§4 初步線索 #2 註明「GifImportService 也一樣」，已查證屬實）。

### D-18 — Nit — Request 經由 `%TEMP%` JSON 傳遞，helper 完全信任 `OutputPath`

- **位置**：`GifImportService.cs:175-177`；`GifBakeHost/Program.cs:39-40`、`:101`。
- **說明**：暫存檔使用 GUID 命名，並在 `finally` 刪除（查證：正常與例外路徑都會清理；preview PNG 同樣如此）。殘餘風險有兩點：
  1. 主程式在 bake 期間崩潰時，`rss_gifbake_*.json` 會留在 `%TEMP%`（內容包含使用者 GIF 的完整路徑，屬於輕微隱私問題）。
  2. 寫入到 helper 讀取之間存在 TOCTOU 窗口；同一使用者的其他程序可以改寫 `OutputPath`，讓 helper 用 `.kbanim` 內容覆寫任意使用者可寫的檔案。由於是同一使用者，沒有權限提升，所以只列為 Nit。
- **建議修法**：改用 `RedirectStandardInput` 經 stdin 傳送 request JSON，完全不需要暫存檔；helper 端驗證 `OutputPath` 位於 `%LOCALAPPDATA%\RSS_II_RGB\anims\` 底下，且副檔名為 `.kbanim`。
- **是否已在初步線索中**：計畫已點名（§5 重點 6）。查證結論是「清理與命名正確」，只剩上述殘餘風險。

### D-19 — Nit — 裁切拖曳沒有處理 `PointerCaptureLost`，也不檢查滑鼠按鍵

- **位置**：`GifCropWindow.axaml.cs:93-114`、`:139-146`、`GifCropWindow.axaml:15-18`。
- **觸發情境**：拖曳時按 Alt+Tab 或跳出系統對話框 → capture 遺失，但 `_mode` 仍維持 `Draw`/`Move`/`Resize`。回到視窗後即使沒有按鍵，滑鼠移動仍會改變選取框，直到下一次放開。另外右鍵或中鍵也會開始拖曳。
- **建議修法**：訂閱 `PointerCaptureLost` 並重設 `_mode = Mode.None`；在 `OnSurfacePointerPressed` 檢查 `e.GetCurrentPoint(CropSurface).Properties.IsLeftButtonPressed`。
- **是否已在初步線索中**：否。

### D-20 — Nit — 狀態列顯示的 frame 數來自 helper 回報，不是實際載入的數量

- **位置**：`MainViewModel.cs:278-279`（使用 `outcome.FrameCount`），對照 `:247`（啟動時使用 `anim.Frames.Count`）。
- **說明**：兩者通常相同；在 D-07 的 > 65,535 frame 情況下會不一致（匯入當下顯示 70000，重開後顯示 4464）。
- **建議修法**：統一使用 `anim.Frames.Count`。`GifBakeResult.DurationMs` 目前完全沒有被使用，可以考慮顯示或移除。
- **是否已在初步線索中**：否。

### D-21 — Nit — `DelayMs` 保留 0–10 ms 的延遲，與瀏覽器慣例（≤10 ms 視為 100 ms）不同

- **位置**：`GifBakeHost/Program.cs:131-139`。
- **說明**：只有 `delay = 0` 會被改成 100 ms；`delay = 1 cs`（10 ms）會原樣保留。主流瀏覽器把 ≤ 1 cs 的延遲都當成 100 ms，所以有些網路 GIF 在鍵盤上會播放得比在瀏覽器裡快很多。而且 10 ms 遠低於 engine 約 25–31 ms 的 frame 週期，會直接跳過 frame。
- **建議修法**：`ms <= 10 ? 100 : ms`，並在 README 說明。
- **是否已在初步線索中**：否。

### D-22 — Nit — 雜項

| 位置 | 說明 | 建議 |
| --- | --- | --- |
| `GifLayer.cs:34` | 使用 engine 啟動以來的 `ctx.Elapsed`，新匯入的動畫會從迴圈中段開始播放，而不是第 0 frame。GIF 的 loop count（例如「只播一次」）也被忽略。 | 在 `GifLayer` 建構時記錄起始時間，或在文件中註明「永遠循環」。 |
| `KbAnim.cs:85-91` | `FrameAt` 每 tick 線性掃描，最多 65,535 次比較 × 40 FPS；不算熱點，但很容易改善（B 可評估）。 | `Array.BinarySearch(_frameEndMs, t + 1)` 或維護上一次的索引。 |
| `KbAnim.cs:63-74` | `Frame.Pixels` 是公開可變的 `Rgb[]`，`KbAnim` 實例在 UI 執行緒建立後交給 engine 執行緒讀取。目前沒有人會寫入，但不可變性沒有被型別強制。 | 對外暴露 `ReadOnlyMemory<Rgb>` / `ReadOnlySpan<Rgb>`。 |
| `GifImportService.cs:121` vs `Program.cs:52,59` | 預覽尺寸取自 Skia 的 `bmp.PixelSize`，裁切是在 Magick `Coalesce` 後的畫布上做。對於 logical screen 為 0 或 frame 超出 logical screen 的異常 GIF，兩者尺寸可能不同；`ClampCrop` 能避免例外，但裁切結果會偏移（靜態推論）。 | 與 D-04 一併處理：一律以 helper 回報的畫布尺寸為準。 |
| `KbAnim.cs:18,137-141` | `CurrentVersion` 同時是寫入版本與**唯一**接受的讀取版本。v2 推出時，舊版 app 會拒絕新檔（合理），但新版 app 也需要額外保留 v1 reader。目前沒有問題，只需記錄策略（§8「版本欄位」）。 | 在格式註解中寫明相容策略。 |

---

## 3. 橫切審查面向（§9）在本區塊的結論

| 面向 | 結論 |
| --- | --- |
| 規則 1（英文原始碼 + 執行期本地化） | 原始碼與註解為英文 ✅；錯誤訊息未本地化 → D-10。 |
| 規則 2（single instance） | 不適用。 |
| 規則 3（async everywhere） | helper 啟動與等待是 async ✅；`KbAnim.Load`、`Directory.CreateDirectory`、`new Bitmap` 是同步 → D-08。 |
| 規則 4（平台抽象） | `GifImportService` 只使用 BCL 跨平台 API（`Process`、`Path`、`Environment`），沒有 P/Invoke 或 registry，**沒有違規**。D-03 建議的 Job Object 若實作，需經 `Core` 介面 + `Windows` 實作。 |
| 規則 5（AOT-safe） | App 端只使用 `GifBakeJsonContext` source-gen ✅；Magick.NET 只存在於 non-AOT helper ✅；`ParseResult` 中的 LINQ `Reverse()` 與 AOT 相容 ✅。 |
| 規則 6（log 路徑） | 本區塊沒有寫任何 log → D-09（是缺漏，不是路徑違規）。 |
| 規則 7（magic strings） | → D-11。 |
| 規則 8（vendor） | 不適用（Magick.NET 是 NuGet，不在 `vendor/`）。 |
| 執行緒模型 | `ImportAsync` 全程在 UI 執行緒（沒有 `ConfigureAwait(false)`，continuation 回到 UI，`onStatus` 回呼在 UI 執行緒，正確）✅。`SetGifAnimation` 在 UI 執行緒呼叫 `Rebuild()`，與 lifecycle 執行緒的 `Rebuild()` 並行 → 屬於 **E §6 重點 2**，本報告不重複列出；`_gifAnim` 的參考賦值是原子操作，最壞情況只是套用到前一個動畫一次。`KbAnim` 建立後只讀，可安全跨執行緒共用（見 D-22 的不可變性備註）。 |
| 例外處理（裸 catch） | 刻意的盡力而為：`GifImportService.cs:124`、`:163`、`:204`、`:220`；吞掉的錯誤：`:157`、`MainViewModel.cs:249` → D-09；漏接的例外 → D-01。Helper `Main` 的 `catch (Exception)` → `Fail(ex.Message)` 是合理的頂層處理 ✅。 |
| 資源釋放 / `IAsyncDisposable` | 本區塊沒有 `IAsyncDisposable` 型別。`Process` 都包在 `using` 內 ✅；預覽 `Bitmap` 在 `ImportAsync` 的 `using` 區塊中於對話框關閉後釋放，所有路徑都涵蓋（`GifCropWindow` 在已關閉的視窗上持有已釋放的 `Source`，不影響）✅；Magick 的 `MagickImageCollection` / `IPixelCollection` 都有 `using` ✅。**沒有重複 dispose**。唯一的擁有權缺口是 helper **程序**本身的生命週期 → D-03。 |
| 不受信任輸入 | 使用者 GIF → D-02、D-03、D-04；`.kbanim` → D-06、D-07、D-16；`settings.json` 的 `GifCrop` → 經 `GifImportService.cs:61`（`Length: 4`）與 `GifCropWindow.IsWithinSource` 驗證 ✅；`GifAnimPath` → 只要指向任何檔案就會 `KbAnim.Load`，結果同 D-07/D-16，不會造成程式碼執行。 |
| stdout IPC | 先 `ReadToEndAsync` 再 `WaitForExitAsync`，不會因 pipe buffer 塞滿而死結 ✅。Helper 的 JSON 經 STJ 預設 encoder 輸出，非 ASCII 字元會轉成 `\uXXXX`，不受 console code page（例如 CP950）影響 ✅。 |

## 4. 測試缺口

`KbAnimTests.cs` 已涵蓋：round-trip、bad magic、`FrameAt` 前進與循環、0 delay 前進、`GifLayer` 的 Row/Col 對應、`GifLayer` 隨時間換 frame。

**不必改動架構就能補上的純邏輯測試**：

1. `KbAnim.Load` 的負向測試：版本不符、截斷於 header / delay / 像素中段（目前會得到 `EndOfStreamException`，對應 D-16）、`cols = 0`、`rows = 0`、`count = 0`、帶尾端多餘資料（D-07）。
2. `KbAnim` 的邊界：`cols = 256` 或 `frames.Count = 65536` 時應被拒絕（D-07；目前會靜默截斷，可先寫成預期失敗的測試來鎖定修正）。
3. `FrameAt` 傳入負的 `elapsed`（目前的雙重取模可以處理，值得鎖定行為）；總長接近 `int.MaxValue` 的情況（D-15）。
4. `GifLayer`：grid 比 matrix 小時，超出範圍的鍵為黑色；grid 比 matrix 大時多餘 cell 被忽略（D-13）。
5. **需要先抽出成純函式**（建議移到 Core 或 internal static helper，再以 `InternalsVisibleTo` 開放給測試）：
   - `GifCropWindow` 的 `DefaultCrop`、`BuildFromAnchor`、`OnOk` 的座標換算（D-12）；
   - helper 的 `ClampCrop`、`DelayMs`、`BuildGammaLut`（目前在 `GifBakeHost`，沒有任何測試專案涵蓋）；
   - `GifImportService.ParseResult`（多行 stdout、非 JSON 行、空字串）。
6. Helper 的整合測試（可選）：用 1×1、2 frame 的小 GIF fixture 跑一次 bake，驗證輸出的 `.kbanim`。需要建立 non-AOT 測試專案引用 Magick.NET，屬於區塊 F 的建置決策。

## 5. 計畫書疑點的排除與查證說明

| 疑點來源 | 查證結論 |
| --- | --- |
| §5 重點 1：frame 數極大 × 每 frame 配置 | **排除記憶體放大的疑慮**。配置是逐 frame 進行，總量與檔案大小呈線性；截斷檔最多多配置約 195 KB + 512 KB 就會拋出例外。`cols × rows = 0` 不會造成無限迴圈，最後由建構子拋出例外。剩下的是例外型別不一致（D-16）與不檢查尾端資料（D-07）。 |
| §5 重點 2：寫入非原子、中途失敗會留下半個檔案 | **部分成立，嚴重度下修**。Magick 解碼失敗都發生在 `File.Create` 之前，不會動到舊檔；只有寫入當下失敗（磁碟已滿、程序被 kill、D-05 並行）才會留下截斷檔 → D-06（Low）。 |
| §5 重點 3：資源上限、無逾時 | **成立** → D-03。 |
| §5 重點 4：「AOT app 從不解碼 GIF」vs `LoadFirstFrameAsync` | **成立**，且 `ARCHITECTURE.md:121-123,168` 的文字與實作不符 → D-04。 |
| §5 重點 5：`ClampCrop` 在 `iw - x` 為 0 的情況 | **排除**。`x = Clamp(req.CropX, 0, max(0, iw - 1))` 保證 `x ≤ iw - 1`，所以 `iw - x ≥ 1`，`Math.Clamp(w, 1, iw - x)` 的 min ≤ max 一定成立，不會拋例外。只有 `iw = 0` 時才會出問題，而 Magick 解碼成功的影像寬度不可能為 0。y/h 同理。App 端的 `GifCropWindow.OnOk` 使用相同的箝制邏輯（L256–259），且 `_srcWidth/_srcHeight` 已在 L51–52 以 `Math.Max(1, …)` 保護，也沒有問題。**真正的問題在捨入造成比例漂移**，另列為 D-12。 |
| §5 重點 6：暫存檔清理與命名 | **大致排除**。兩種暫存檔都使用 GUID 命名，並在 `finally` 清理，正常與例外路徑都涵蓋。preview PNG 在 `new Bitmap(png)` 完整讀入後才刪除，順序正確。剩下的是「request 檔寫入在 try 之外」（併入 D-01）與 TOCTOU / 崩潰殘留（D-18，Nit）。 |
| §5 重點 7：`cols`/`rows` 以 byte 寫入 | **成立，但目前的 UI 路徑無法觸發**（App 一律送出預設的 24×6）。只有手工製作的 request 能觸發；同類問題還有 frame 數的 ushort 截斷，後者可由真實的長 GIF 觸發 → D-07。 |
| §4 初步線索 #2：`LocateHelper` 的 `Replace`（「GifImportService 也一樣」） | **成立**，僅影響 dev fallback → D-17（Nit）。 |
| §6 初步線索：規則 7 magic strings（`"anims"`、`"current.kbanim"`、helper 子目錄與 exe 名稱） | **在本區塊檔案中成立** → D-11，並補充 `--preview` 跨程序重複，以及 `AppConstants.AppFolderName` 已存在卻沒有使用。 |
| §8 `.kbanim` v1 + `GifBakeResult`：grid 尺寸 vs matrix | **目前一致**（profile 與 bake 都來自 `CoreConstants` 的 24×6）。`GifLayer` 對越界 cell 的「維持黑色」語意，因 `Compositor.cs:51` 的 `scratch.Clear()` 而成立。未來的風險列為 D-13。 |
| §8：版本欄位 | `Load` 嚴格拒絕非 v1 的檔案，這是正確的保守行為；只缺相容策略的文件 → D-22。 |
| 重複匯入（效果已是 Gif 時）是否會漏掉套用 | **排除**。`SetGifAnimation` 本身就會 `Rebuild()`（`KeyboardController.cs:238-242`），`SelectedEffect` 沒有變化時，`MainViewModel.cs:281` 也會明確呼叫 `_settings.Save()`，所以新動畫會立即生效並寫入設定。 |
| `GifImportOutcome.Success` 與 `AnimPath!` 的 null 安全 | **排除**。`Success` 要求 `AnimPath is not null`，`MainViewModel.cs:273` 的 `!` 是安全的。 |
