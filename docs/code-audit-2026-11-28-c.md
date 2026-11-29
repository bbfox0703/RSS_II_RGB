# Code Audit — 區塊 C：感測器子系統（SensorsHost IPC）

> 依據：[`docs/code-audit-2026-11-28-plan.md`](code-audit-2026-11-28-plan.md) §4、§8、§9、§10。
> 基準：`dev` 分支 HEAD **`a838070`**（所有行號以此為準）。
> 方法：**純靜態審查**。本回合沒有修改任何程式碼、沒有派發 subagent，也沒有讀取 `vendor/`。
> 審查日期：2026-11-28。

## 0. 範圍與限制

**已逐檔審查（區塊 C 檔案範圍）**

| 端 | 檔案 |
| --- | --- |
| Helper 程序 | `src/RSS_II_RGB.SensorsHost/Program.cs`、`AudioProvider.cs`、`SystemMetricsProvider.cs`、`ISensorProvider.cs`、`RSS_II_RGB.SensorsHost.csproj` |
| 合約 | `src/RSS_II_RGB.Core/Ipc/SensorContracts.cs`、`src/RSS_II_RGB.Core/CoreConstants.cs`（`SensorPipeName`、`Audio*` 常數） |
| 主程式端 | `src/RSS_II_RGB.Windows/NamedPipeSensorFeed.cs`、`src/RSS_II_RGB.Core/Sensors/SensorState.cs`、`src/RSS_II_RGB.App/SensorService.cs` |

**為了確認跨區塊合約而唯讀參照（不在本區塊下結論）**：`App/App.axaml.cs`（SensorService 的建立與 dispose）、`App/KeyboardController.cs:143-166,294-305,340,373-402`（sensor layer 的組裝、engine 例外語意）、`App/RSS_II_RGB.App.csproj:45-64`（helper 複製 target）、`Core/Engine/RenderEngine.cs:62-114`、`Core/Effects/Compositor.cs:52`、`Core/Effects/Layers/SensorLayers.cs`、`Core/Effects/Layers/MetricLayers.cs`、`tests/RSS_II_RGB.Core.Tests/AudioBarsLayerTests.cs`、`docs/ARCHITECTURE.md:125-149`、`README.md:98-112`，以及 `docs/code-audit-2026-11-28-e.md`（避免和 E 重複列項）。

**分工邊界**
- `MainViewModel.ImportGifAsync / LoadGifAnimation`（D/E）與 `GifLayer`（B 審渲染、D 審格式）**不在本區塊範圍**，本報告沒有審查。
- `SensorLayers` / `MetricLayers` 的渲染數學歸 B；本報告只從 C 這一側確認 `SensorState` 讀取合約（NaN 語意、band 數、null）。
- `App.OnShutdownRequested` 的 `async void` 關機問題已列為 E‑01/E‑02；本報告只處理 `SensorService` 自身的 dispose 語意（C‑17）。
- magic strings 中 App 端 helper 路徑字串已列於 E‑12，這裡不重複。

**限制**
- NAudio.Wasapi 2.3.0 的內部行為（`WasapiCapture.Dispose()` 會 `Join` capture thread；capture thread 的例外會被捕捉並轉成 `RecordingStopped`；loopback 走 polling；`FastFourierTransform.FFT` forward 會做 1/n 正規化），以及 .NET 10 BCL 的行為（`NamedPipeClientStream.ConnectAsync(timeout)` 內部用 `SpinWait` 輪詢、`NamedPipeServerStream` 預設 DACL、`System.Text.Json` 遇到 NaN 會拋例外），都依據對公開原始碼的理解推論。本環境沒有反組譯驗證。用到這些前提的 finding 都標了「需實測」。
- 所有和音訊裝置有關的 finding（WASAPI / USB DAC）都是**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。使用者的音訊環境是 USB DAC + USB selective suspend。

---

## 1. Finding 總覽

| ID | 嚴重度 | 標題 | 位置 | 在初步線索中 |
| --- | --- | --- | --- | --- |
| C‑01 | **Medium** | Helper 沒有人監看、也不會被重新啟動；log 誤報 "started"；缺 .NET runtime 時靜默失效 | `SensorService.cs:28-55`、`NamedPipeSensorFeed.cs:19-46` | **是** |
| C‑02 | **Medium** | Helper 不存在時，client 每輪用 `SpinWait` 半忙碌輪詢 2 秒，常駐耗 CPU（README 支援的「未裝 runtime」設定會永久觸發） | `NamedPipeSensorFeed.cs:49-63,21-25` | 否 |
| C‑03 | **Medium** | `SensorState` 沒有過期機制：helper 掛掉、斷線或某項指標失效後，最後一筆值永久保留（音訊畫面凍結、metric 顯示舊值） | `SensorState.cs:20-46`、`SystemMetricsProvider.cs:48-51,61-67` | 否 |
| C‑04 | **Medium** | 音訊 NaN/Inf 會永久汙染 `_peaks`/`_smoothed`，使 JSON 序列化拋例外，整條 pipe（含 CPU/GPU）每約 1.5 秒斷線重連；mix format 沒有驗證 | `AudioProvider.cs:226-245,260-266,314-315,324-326`、`Program.cs:40-43,63` | 否 |
| C‑05 | **Medium** | 重建請求有 lost‑wakeup 競態：`_capturing = true` 會蓋掉同時間到達的 `RequestRestart`；1 Hz 健康檢查只比對 device ID，救不回同 ID 的殭屍 capture | `AudioProvider.cs:139-154,184-192,196-217` | 否（審查重點 #1） |
| C‑06 | **Medium** | 播放停止後 loopback 不再送資料，`_bands` 凍結在最後一幀而不是淡出 | `AudioProvider.cs:99-104,219-252,329-332` | 否 |
| C‑07 | **Medium** | 全域固定 pipe 名稱 + 預設 DACL + 不驗證對端：pipe squatting 可以餵假資料、跨使用者讀取、client 預設允許 server 以 SecurityImpersonation 模擬 | `Program.cs:49-51`、`NamedPipeSensorFeed.cs:51-52`、`CoreConstants.cs:46` | 否（審查重點 #4） |
| C‑08 | Low | 多 session 或殘留 helper：`maxInstances: 1`、helper 沒有 single‑instance，第二個 helper 靜默空轉，而且 capture 仍在跑 | `Program.cs:29-44,49-51` | 否（審查重點 #5） |
| C‑09 | Low | Pipe 輸入完全沒有驗證：`values: null` 會讓 pump 永久停止或讓 engine 每幀 NRE（每 2 秒重連）；沒有行長上限 | `NamedPipeSensorFeed.cs:67-91`、`SensorState.cs:27-42,74-82`、`SensorService.cs:62-78` | 否 |
| C‑10 | Low | 音訊重建、COM 呼叫與 `captureThread.Join()` 同步跑在串流迴圈內，任一處卡住就會凍結整個 helper 串流；app 端讀取沒有逾時 | `AudioProvider.cs:77-97,129-167,349-364`、`Program.cs:57-68` | 否 |
| C‑11 | Low | 持續性故障下的重建風暴：`RequestRestart` 每次都把 backoff 歸零 | `AudioProvider.cs:172-192,400-409` | 否（審查重點 #6） |
| C‑12 | Low | `TryStartCapture` 失敗路徑沒有釋放已建立的 `MMDevice` / `WasapiLoopbackCapture` | `AudioProvider.cs:144-165` | 否 |
| C‑13 | Low | 分析參數綁定在「FFT 幀」而非時間 / 頻率：48 kHz 下 band 0–3 完全相同；96/192 kHz 時低頻 7–8 欄相同，平滑與 AGC 時間常數縮短 2–4 倍 | `AudioProvider.cs:33-42,286-316,321-327` | 否（審查重點 #2） |
| C‑14 | Low | Parent watchdog 有漏洞：沒帶 PID 時永久運行；`GetProcessById` 失敗時選擇「繼續跑」，變成孤兒；provider 從未 Dispose | `Program.cs:24-27,71-83` | **是** |
| C‑15 | Low | 串流節奏與 back‑pressure：`Task.Delay(33)` 實際約 46.9 ms（約 21 Hz）；metrics 1 Hz 更新卻每 tick 重送；寫入沒有逾時 | `Program.cs:57-68` | **是** |
| C‑16 | Low | 可觀測性為零：helper 沒有任何 log，pipe feed 吞掉所有錯誤（裸 `catch` 分類見 §3.3） | `Program.cs:40,79`、`NamedPipeSensorFeed.cs:58,74,88` | 否（審查重點 #6） |
| C‑17 | Low | `SensorService.DisposeAsync` 不是冪等的：第二次呼叫時 `_cts.Cancel()` 拋 `ObjectDisposedException` | `SensorService.cs:101-121` | 否 |
| C‑18 | Low | NVML：DllImport 搜尋路徑沒有限制（DLL planting）、只取 GPU index 0、失效後不重新初始化、舊驅動路徑找不到 | `SystemMetricsProvider.cs:141-160,211-224` | 否（審查重點 #3） |
| C‑19 | Nit | `ReadCpu` 用 `ulong` 相減，`dIdle > dTotal` 時下溢，被夾成 100% | `SystemMetricsProvider.cs:97-105` | 否 |
| C‑20 | Nit | `OnDefaultDeviceChanged` 不分 role，Communications 預設裝置變更也會重建 capture | `AudioProvider.cs:391-398` | 否 |
| C‑21 | Nit | Schema 沒有版本：enum 以整數序列化、沒有版本欄位；`SensorKind.CpuTemp` 沒有 producer（舊 zone 的 CPU temp 永遠灰色） | `SensorContracts.cs:6-21,34-35`、`KeyboardController.cs:373-375` | 否（§8） |
| C‑22 | Nit | `LocateHelper` 的 dev fallback：`Replace` 會取代所有出現處，而且實際 bin 佈局帶 RID 子目錄，fallback 路徑永遠不存在（死碼） | `SensorService.cs:81-99` | **是** |
| C‑23 | Nit | 良性資料競爭：`ResetAnalysis()` 在 `StartRecording()` 之後執行 | `AudioProvider.cs:151-154,336-345` | 否 |
| C‑24 | Nit | 文件 / 註解漂移（csproj、SensorContracts、ARCHITECTURE、AudioProvider 摘要） | 多處（見內文） | 否 |
| C‑25 | Nit | 規則 3/4/7 小項：UI 執行緒同步 `Process.Start`；直接 `new NamedPipeSensorFeed()`；helper 沒有集中的常數檔 | `SensorService.cs:28-53`、`Program.cs:42,67`、`NamedPipeSensorFeed.cs:24,45,55` | 否 |

統計：Critical 0、High 0、Medium 7、Low 11、Nit 7（共 25 項）。

---

## 2. Findings 詳述

### C‑01 — Helper 沒有人監看、也不會被重新啟動；log 誤報 "started"；缺 .NET runtime 時靜默失效【Medium】

- **位置**：`src/RSS_II_RGB.App/SensorService.cs:28-55`（特別是 `:44`、`:54`）、`src/RSS_II_RGB.Windows/NamedPipeSensorFeed.cs:19-46`
- **在初步線索中**：**是**（「helper crash 後沒有人重新啟動 helper」— 查證屬實，而且範圍比線索描述的更大）

**觸發情境**
1. 使用者沒有安裝 .NET 10 Runtime（README:102-109 明確支援這個設定）：`sensorshost\RSS_II_RGB.SensorsHost.exe` 存在，`Process.Start` 成功（apphost 啟動後找不到 framework 就立刻結束）。
2. Helper 在執行期間結束：被使用者或防毒軟體結束、`Start()` 階段拋例外（`AudioProvider.cs:72` 的 `EnsureEnumerator()` 在 `try` 外面，`Program.cs:29-32` 也沒有保護）、NVML 在驅動更新時造成 native access violation（無法被 managed `catch` 捕捉）、OOM 等等。

**根因分析**
- `Start()` 只啟動一次 helper，`_helper` 沒有設 `EnableRaisingEvents`／`Exited`，也從不檢查 `HasExited` 或 exit code。
- `:54` 在 `Process.Start` 回傳後就無條件記下 `"SensorsHost started."`，即使 helper 下一毫秒就以「framework missing」結束。
- `NamedPipeSensorFeed.ReadAsync` 在 `ct` 取消前會無限重連（`:19-46`），而且完全不知道 helper 是否還活著；連線失敗全被 `:58` 吞掉，不會留下任何 log。
- 結果是 helper 一死，所有音訊與 metric 效果就永久失效（再加上 C‑03：畫面凍結在最後一筆值），直到 app 重新啟動；log 裡只有一行誤導的 "started"。

**建議修法**
- `_helper.EnableRaisingEvents = true; _helper.Exited += OnHelperExited;`，記錄 exit code（apphost 的 hostfxr「framework missing」錯誤碼可以對應到明確的訊息：「需要 .NET 10 Runtime」）。
- 依 exit 情況分流：在短時間內（例如 5 秒內）反覆失敗時，用指數 backoff（1 → 2 → 4 … 上限 60 秒）重啟，連續失敗 N 次後停止並記錄一筆 Warning；正常運行一段時間後才 crash，就立刻重啟。
- 讓 feed 的重連迴圈與 helper 存活綁在一起：helper 已結束時停止重連，等新 helper 啟動後再開始（同時解決 C‑02）。
- `"SensorsHost started."` 改成在第一次成功連上 pipe 時才記錄（例如在 `PumpAsync` 收到第一筆 sample 時）。
- 長期方案：把 pipe 的角色反過來（見 C‑07 建議 B），由 app 當 server，用 `WaitForConnectionAsync` 等待 helper 連入，同時加上連入逾時與重啟。

---

### C‑02 — Helper 不存在時，client 每輪用 `SpinWait` 半忙碌輪詢 2 秒，常駐耗 CPU【Medium】

- **位置**：`src/RSS_II_RGB.Windows/NamedPipeSensorFeed.cs:49-63`（`:55` `ConnectAsync(2000, ct)`）、`:21-25`（失敗後只 `Delay(1000)`）
- **在初步線索中**：否（是線索 1 的延伸後果）
- **驗證狀態**：依 .NET BCL 原始碼的理解推論，**需實測**（用 Process Explorer / `perfmon` 觀察常駐 CPU 與 context switch）

**觸發情境**：C‑01 的任一情境（特別是 README 支援的「未安裝 .NET Runtime」），也就是 pipe 根本不存在的時候。

**根因分析**
- `.NET` 的 `NamedPipeClientStream.ConnectAsync(int timeout, ct)` 會在 thread pool 上執行 `ConnectInternal`：每輪呼叫 `WaitNamedPipe(name, ≤50 ms)`。pipe **不存在**時，Win32 會立即回傳 `ERROR_FILE_NOT_FOUND`，BCL 接著只做 `SpinWait.SpinOnce()`（原始碼註解：*"do slightly smarter busy waiting"*），然後重試，直到 2 秒逾時。`SpinOnce` 大部分迭代只是 `Thread.Yield()` / `Sleep(0)`，每 20 次才 `Sleep(1)`。
- 所以 helper 不存在時，feed 每 3 秒中有約 2 秒在半忙碌地輪詢（大量 `WaitNamedPipe` + yield 系統呼叫），還佔住一個 thread‑pool thread。對一個「開機自啟、系統匣常駐」的 app 來說，這是永久的背景耗電。
- 這是 README 文件化、標明「功能只是不可用」的支援設定，使用者沒有理由察覺。

**建議修法**
- 短期：helper 已結束（C‑01）時不要呼叫 `ConnectAsync`；需要等待時改用短逾時（例如 `ConnectAsync(0)` 一次）加上較長的 `Task.Delay`（例如 2–5 秒，可指數成長）。
- 根治：反轉角色，由 app 建立 server，用 `WaitForConnectionAsync` 真正非同步地等待（沒有 spin），見 C‑07 建議 B。

---

### C‑03 — `SensorState` 沒有過期機制：最後一筆值永久保留【Medium】

- **位置**：`src/RSS_II_RGB.Core/Sensors/SensorState.cs:20-46`（`if (sample.Values.Length > 0)` 只更新、從不清除）、`SensorSample.TimestampMs`（`SensorContracts.cs:21`）沒有任何消費者；`SystemMetricsProvider.cs:48-51`（值為 NaN 時「不送」）、`:61-67`
- **在初步線索中**：否

**觸發情境**
1. Helper crash 或被 kill（C‑01）、pipe 斷線、helper 卡住（C‑10）。
2. NVML 在執行期間失效（驅動更新、TDR → `NVML_ERROR_GPU_IS_LOST`）：provider 端 `_gpuUtil/_gpuTemp` 變成 NaN，`Poll` 就**不再送**這兩種 kind。
3. 音訊 provider 進入重建（`RequestRestart` 會把 `_bands` 清成 0，這條路徑沒問題），但 helper 整個停住時不會清。

**根因分析**
- §8 合約裡沒有「沒有資料」的表達方式：JSON 不允許 NaN（C‑04），helper 端選擇「不送」，app 端選擇「保留上一筆」，兩者結合就變成**無限期顯示過時值**。
- `SensorState` 的 NaN 語意（「還沒有資料」，layers 會顯示暗灰色 `(40,40,40)`，見 `SensorLayers.cs:41-44`、`MetricLayers.cs:69-76`）只在啟動時成立，之後就再也回不去了。
- 影響：音訊條（`AudioBarsLayer` 是 `Over` 混合）在 helper 死掉時會**永久停在最後一幀的亮鍵**；GPU 溫度 / 使用率 bar 顯示假的舊值，使用者沒有辦法分辨。

**建議修法**
- `SensorState` 每個 kind 記錄 app 端的 `Environment.TickCount64` 更新時間；getter 在過期時回傳 NaN 或空陣列（建議 TTL：scalar 3 秒、音訊 250 ms）。`TickCount64` 是系統層級時鐘，helper 送來的 `TimestampMs` 也能直接拿來比對。
- 把空陣列 `values: []` 定義成「明確沒有資料」：`Apply` 收到 `Length == 0` 時把對應欄位設回 NaN / 空陣列（目前是忽略）；helper 端在 NaN 時改送空陣列，而不是不送。
- `SensorService` 在 feed EOF 或斷線時呼叫 `_state.Reset()`（需要 feed 提供斷線事件，或在 `PumpAsync` 內偵測）。
- 測試（見 §3.6）：過期後 getter 回 NaN、空陣列會清除。

---

### C‑04 — 音訊 NaN/Inf 會永久汙染分析狀態，整條 pipe 斷線迴圈；mix format 沒有驗證【Medium】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:226-245`（`:228` 假設 32‑bit float、`:242` `BitConverter.ToSingle`）、`:260-266`（gate）、`:314-315`（`_peaks`）、`:324-326`（`_smoothed`）、`:329-332`；`Program.cs:63`（序列化）、`:40-43`（裸 catch）
- **在初步線索中**：否（審查重點 #2「float vs PCM 格式、數值穩定性」）
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**（音訊環境：USB DAC）。

**觸發情境**
- 任何一個 sample 是 NaN 或 ±Inf：某個 app 送出 NaN 的 float buffer，Windows 混音器會以 float 運算傳遞下去；或某些 APO / 驅動的異常輸出。
- Mix format 不是 32‑bit IEEE float（例如 `WAVE_FORMAT_EXTENSIBLE` + PCM 16/24/32‑bit）。shared‑mode mix format 實務上幾乎都是 float32，但程式沒有檢查。如果是 **32‑bit 整數 PCM**，`ToSingle` 會把整數位元直接當 float 解讀，**小振幅的負整數（`0xFF800000`–`0xFFFFFFFF`）正好是 NaN/‑Inf 的位元型樣**，所以安靜的訊號幾乎立刻產生 NaN；16/24‑bit 則是讀到錯位的垃圾值。

**根因分析（傳遞鏈）**
1. `energy` 變成 NaN，`rms < SilenceRms` 對 NaN 永遠是 false，所以進入 FFT；Inf 乘上 Hann 窗的 0 係數也會產生 NaN。
2. `.NET Core 3.0+` 的 `Math.Max(double,double)` 遇到 NaN 會**回傳 NaN**，因此 `_peaks[b] = Math.Max(Math.Max(_peaks[b]*PeakDecay, mag), PeakFloor)` 會**永久**變成 NaN（NaN × 0.99 還是 NaN）。`Math.Clamp(NaN,0,1)` 回傳 NaN，`_smoothed[b]` 也永久變成 NaN。
3. 只有 `ResetAnalysis()`（capture 重建）會清掉這些狀態。在下一次裝置事件之前，`Poll` 每個 tick 都會吐出含 NaN 的 `AudioBands`。
4. `JsonSerializer.Serialize` 在預設（strict）number handling 下遇到 NaN 會拋 `ArgumentException`。例外逃出 `ServeOneClientAsync`，pipe 被關閉，`Program.cs:40` 吞掉例外後等 500 ms 重建 server，app 端約 1 秒後重連，再次失敗……
5. 因為 `Providers` 的順序是 metrics 在前、audio 在後，每輪只會送出一批 CPU/Mem/GPU 就斷線。結果：**音訊完全失效，metrics 退化成大約每 1.5 秒一筆，而且全程沒有任何 log**。

**建議修法**
- 建立 capture 時驗證格式：`Encoding == IeeeFloat`，或 `WaveFormatExtensible.SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT` 且 `BitsPerSample == 32`；否則依格式正確轉換（16/24/32‑bit PCM），或把它當成啟動失敗處理並記錄。
- 輸入消毒：`if (!float.IsFinite(s)) s = 0;`。
- `Compute` 結束時如果 `_peaks`/`_smoothed` 有任何非有限值，就呼叫 `ResetAnalysis()` 自我修復。
- 序列化防線：`ServeOneClientAsync` 以「每個 sample」為單位 try/catch，失敗就丟棄這一筆並 rate‑limited 記錄，不要讓單一 provider 拖垮整條 pipe。
- 測試：把 `Compute` 抽成純函式（§3.6），餵入 NaN/Inf/全 0/正弦波，斷言輸出都是有限值。

---

### C‑05 — 重建請求 lost‑wakeup；健康檢查只比對 ID，救不回同 ID 的殭屍 capture【Medium】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:139-154`（`TryStartCapture`：`:139` 的 `DisposeCapture` 把 `_capturing` 設為 false → `:144-151` 建立並啟動 → `:154` `_capturing = true`）、`:184-192`（`RequestRestart`）、`:196-217`（`VerifyStillOnDefaultDevice`）
- **在初步線索中**：否（審查重點 #1，針對 commit `a838070` 的情境）
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**（USB DAC selective suspend 情境）。

**觸發情境**
USB DAC 斷電再上電時，Windows 會連續送出一串 `OnDeviceStateChanged` / `OnDefaultDeviceChanged` / `OnPropertyValueChanged`（DAC 的每個 endpoint 各一組）。其中一個通知觸發重建，Poll thread 進入 `TryStartCapture`。在 `:139`–`:154` 之間（`GetDefaultAudioEndpoint` + `new WasapiLoopbackCapture` + `StartRecording`，對剛上電的 USB 裝置可能要數十毫秒），COM thread 又送來一個通知，或新 capture 的 thread 立即失敗並觸發 `RecordingStopped`。

**根因分析**
1. `RequestRestart` 只做 `_capturing = false; _nextRetryTick = 0`。Poll thread 隨後在 `:154` 無條件寫入 `_capturing = true`，**後到的重建請求就被覆蓋掉了**（典型的 lost wakeup）。
2. 被吃掉的請求如果正好代表「剛綁定的 endpoint 還沒就緒、會變成殭屍」（`a838070` commit 說明的情況：不報錯，也沒有資料），接下來就只剩 1 Hz 健康檢查。但 `VerifyStillOnDefaultDevice` **只比對預設 endpoint 的 ID**：同一台 DAC 重新上電後 ID 不變，所以檢查會通過，**capture 永久殭屍**，直到下一次剛好命中的裝置事件或 app 重啟。這正是 `a838070` 想修的症狀。
3. 鎖順序本身沒有問題：`_captureLock → _gate` 是唯一的巢狀順序，`RequestRestart`/`Compute` 只拿 `_gate`，所以沒有死結（見 §4 排除說明）。問題在於**旗標的語意**，不是鎖。

**建議修法**
- 加一個世代計數器：
  ```csharp
  private int _restartGen;
  // RequestRestart:  Interlocked.Increment(ref _restartGen); _capturing = false; ...
  // TryStartCapture: int gen = Volatile.Read(ref _restartGen); ...建立/啟動...
  //                  if (Volatile.Read(ref _restartGen) == gen) _capturing = true;  // 否則保持 false，下個 Poll 再重建
  ```
- 加資料存活度 watchdog：`OnDataAvailable` 更新 `_lastDataTick`。健康檢查時，如果超過約 3 秒沒有資料，**而且**綁定裝置的 `AudioMeterInformation.MasterPeakValue > 0`（endpoint 上確實有聲音在播），就判定為殭屍並重建。另一個常見做法是在同一 endpoint 開一條播放靜音的 render stream，讓 loopback 持續有封包，這樣「沒資料」就能直接當作殭屍訊號（同時解決 C‑06）。
- 驗證步驟：在 `RequestRestart`/`TryStartCapture` 加上帶世代編號的 log，讓螢幕關閉觸發 USB selective suspend，重複 20 次以上，觀察是否出現「已重建但之後沒有任何 `DataAvailable`」的情況。

---

### C‑06 — 播放停止後 loopback 不再送資料，`_bands` 凍結在最後一幀【Medium】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:99-104`（`Poll` 永遠回傳 `_bands` 的副本）、`:219-252`（只有 `DataAvailable` 會推進分析）、`:329-332`；類別摘要 `:12-13`（宣稱 *"Bands stay at zero when nothing is playing"*）
- **在初步線索中**：否
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**觸發情境**：正在播放音樂時，直接關掉播放器或瀏覽器分頁、遊戲結束、播放器 pause 後關閉 stream。

**根因分析**
- WASAPI loopback 在 endpoint 上**沒有任何 active render stream 時不會產生封包**（`GetNextPacketSize` 一直是 0），NAudio 也就不會觸發 `DataAvailable`。
- `Compute()`（包含 Release 淡出平滑與 silence gate）**只在收到資料時執行**。資料一停，`_bands` 就停在最後一個 `emit`：如果最後一幀是大聲的音樂，鍵盤會**一直亮著**（`AudioBarsLayer` 是 `Over` 混合、`AudioReactiveLayer` 是 Additive/Normal），直到下一次有聲音。
- Silence gate 只能處理「stream 還開著但送靜音」的情況，處理不了「stream 已關閉」。C‑05 的殭屍 capture 也會造成同樣的凍結。

**建議修法**
- `Poll` 裡檢查 `now - Volatile.Read(ref _lastDataTick)`：超過約 150 ms 沒有新資料時，在 `_gate` 內依經過時間對 `_bands` 套用 Release 衰減（`factor = Release^(elapsed / frameDuration)`），或直接衰減到 0。不要碰 capture thread 擁有的 `_smoothed`，或者在下次收到資料時同步一次。
- 或採用 C‑05 的「靜音 render stream」做法，讓 loopback 永遠有封包，自然走 silence gate。
- 修正類別摘要的描述。

---

### C‑07 — 全域固定 pipe 名稱 + 預設 DACL + 不驗證對端【Medium】

- **位置**：`src/RSS_II_RGB.SensorsHost/Program.cs:49-51`（`new NamedPipeServerStream(name, Out, 1, Byte, Asynchronous)`，沒有 `PipeSecurity`、沒有 `CurrentUserOnly`）、`src/RSS_II_RGB.Windows/NamedPipeSensorFeed.cs:51-52`（沒有 `CurrentUserOnly`，也沒有指定 `TokenImpersonationLevel`）、`src/RSS_II_RGB.Core/CoreConstants.cs:46`
- **在初步線索中**：否（審查重點 #4）

**觸發情境 / 根因分析**
1. **Pipe namespace 是全機共用的**（不分 session），名稱又是固定的 `RSS_II_RGB.sensors`。任何本機程序（任何使用者、任何 session）都可以搶先建立同名 server。這時真正的 helper 在 `:49` 會拋「All pipe instances are busy」，被 `:40` 吞掉後每 500 ms 靜默重試；主程式的 client 則**連到攻擊者的 server**，讀進任意 `SensorSample`，可以控制鍵盤顯示的溫度、使用率與音訊畫面（例如偽造 GPU 過熱的紅色警示），還可以觸發 C‑09 的 NRE 路徑讓鍵盤進入重連迴圈。
2. **Client 預設可以被模擬**：`NamedPipeClientStream` 在 `TokenImpersonationLevel.None`（預設值）時不會設定 `SECURITY_SQOS_PRESENT`，`CreateFile` 就使用預設的 **SecurityImpersonation**。如果 squatter 帶有 `SeImpersonatePrivilege`（例如被攻陷的服務帳號），就可以 `ImpersonateNamedPipeClient` 拿到互動使用者的 token。這是經典的 named‑pipe 權限提升前置條件。
3. **Server 的預設 DACL**（`CreateNamedPipe` 文件）會授予 *Everyone* 讀取權限，而 client 只需要 `GENERIC_READ`。因此**其他使用者 / session 的程序可以直接連上 helper**，讀取這個使用者的 24 頻段音訊頻譜（以約 21 Hz 的取樣率，足以判斷有沒有在說話或播放，算低度的 side channel），而且會佔住唯一的 instance（`maxInstances: 1`），讓主程式收不到資料（DoS）。
4. Server 端也不驗證連入的 client 是不是父程序（沒有用 `GetNamedPipeClientProcessId` 比對）。

**建議修法**
- **A（最小改動）**：server 與 client 都加上 `PipeOptions.CurrentUserOnly`。在 client 端，它會驗證 server 的擁有者 SID 是否等於目前使用者，可以擋住跨使用者的 squatting；在 server 端，ACL 只允許同一使用者。Client 加上 `TokenImpersonationLevel.Identification`（或 `Anonymous`）。這兩者都不依賴反射，AOT‑safe。
- **B（建議的根治）**：反轉角色，**由 app 當 server**，pipe 名稱每次啟動時隨機產生（例如 `RSS_II_RGB.sensors.<sessionId>.<guid>`），透過 argv 傳給 helper；server 使用 `CurrentUserOnly`，並在連入後用 `GetNamedPipeClientProcessId` 比對 helper 的 PID（Win32 呼叫要放在 Windows 專案、經 Core 介面，符合規則 4）。這樣可以同時解決 C‑02（不必 spin）、C‑08（多 session 衝突）與 C‑01（app 可以直接知道 helper 是否連入）。
- 搭配 C‑09 的輸入驗證作為縱深防禦。

---

### C‑08 — 多 session 或殘留 helper：第二個 helper 靜默空轉【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/Program.cs:29-44`（provider 在 pipe 迴圈之前就 `Start()`）、`:49-51`（`maxInstances: 1`）
- **在初步線索中**：否（審查重點 #5「殘留 helper 佔住 `maxInstances: 1` 的 pipe」）

**觸發情境**
- 快速使用者切換：兩個使用者都設定了開機自啟（E‑16：Mutex 以 session 為範圍，所以兩個 app 都會執行），各自啟動一個 helper，但 pipe 名稱全機只有一個。
- C‑14 造成的孤兒 helper 仍然在執行時，新的 app 啟動了新的 helper。

**根因分析**
- 後啟動的 helper 永遠拿不到 instance：`Program.cs:40` 吞掉例外、每 500 ms 重試，**完全沒有 log**；但它的 `AudioProvider` 早已在 `:31` 啟動 WASAPI capture 並持續做 FFT（白白消耗 CPU），而且 `Poll` 從不被呼叫，所以 audio watchdog 也不會運作。
- 兩個 app 的 client 都在搶同一個 helper（第一個 helper 在兩次連線之間的空檔也可能被第二個 helper 搶到 instance），**使用者 B 的鍵盤可能顯示使用者 A 的音訊頻譜**（C‑07 第 3 點的非惡意版本）。

**建議修法**：採用 C‑07 建議 B（每個實例使用唯一名稱）。如果保留固定名稱，pipe 名稱至少要加上 session ID，helper 也要有 single‑instance 保護（`Local\` Mutex），而且要「拿到 pipe 之後才啟動 provider」。

---

### C‑09 — Pipe 輸入完全沒有驗證【Low】

- **位置**：`src/RSS_II_RGB.Windows/NamedPipeSensorFeed.cs:67-91`（`:72` 沒有行長上限、`:86` 反序列化後沒有驗證）、`src/RSS_II_RGB.Core/Sensors/SensorState.cs:27-39`（`sample.Values.Length`）、`:42`（直接保存參考）、`:78`（`_audioBands.Length`）、`src/RSS_II_RGB.App/SensorService.cs:62-78`
- **在初步線索中**：否（§9「不受信任輸入：named pipe 資料」）
- **嚴重度說明**：正常的 helper 不會送出這類資料，觸發前提是 C‑07（惡意 server）或版本錯配，所以評為 Low；但影響範圍會擴散到 B/E。

**觸發情境與根因**
1. `{"kind":3}` 或 `{"kind":3,"values":null}`：source‑gen 反序列化 record struct 時，缺少的 constructor 參數會被給成預設值，`Values` 因此是 `null`。接著 `SensorState.Apply` 在 `:33` 拋 NRE，逃出 `PumpAsync` 的 `await foreach`，被 `:75` 的 catch 記成 "Sensor pump stopped."，**pump 永久停止**，因為沒有任何重啟機制。
2. `{"kind":2,"values":null}`（AudioBands）：`Apply` 只做 `_audioBands = null`，不會拋例外。之後 **engine thread** 上的 `CopyAudioBands` 在 `:78` 拋 NRE。`Compositor.cs:52` 的 `layer.Render` 和 `RenderEngine.cs:80` 的 `Compose` 都**沒有包 try**，例外逃出 `RunAsync`，`KeyboardController.cs:163-166` 把它當成「連線失敗」，拆除後每 2 秒重連；但 `SensorState` 裡的 null 還在，所以**無限重連迴圈**，鍵盤閃爍或熄滅。這違反了 §8 合約「engine 結束 = 裝置遺失」的語意。
3. 一行沒有 `\n` 的超長資料：`StreamReader.ReadLineAsync` 沒有上限，會在 AOT 主程式內累積成巨大字串，最終 OOM。`values` 陣列也沒有長度上限。

**建議修法**
- 在 feed（或 `SensorState.Apply`）驗證：`Values is not null`、長度在合理範圍（scalar 必須是 1，audio 不超過 `AudioBandCount` 或某個合理上限）、每個值都 `double.IsFinite`，而且在 0–100 / −50–150 °C 等範圍內，不符合就丟棄並 rate‑limited 記錄。
- `SensorState.Apply` 對音訊陣列做防禦性複製，或至少 `?? Array.Empty<double>()`。
- 讀取改用有上限的行讀取（例如 `PipeReader` + 最大 4 KB/行，超過就斷線）。
- `PumpAsync` 改成「單筆失敗不中斷」：`Apply` 包在 try 裡，而不是整個迴圈。
- B/E 可以考慮讓 `Compositor` 隔離單一 layer 的例外（屬 B 的範圍，這裡只提出跨區塊影響）。

---

### C‑10 — 音訊重建與 COM 呼叫同步跑在串流迴圈內，任一處卡住就凍結整個 helper【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:77-97`（`Poll` 內呼叫 `TryStartCapture` / `VerifyStillOnDefaultDevice`）、`:129-167`、`:349-364`（`capture.Dispose()` 內部會 `Join` capture thread，沒有逾時，而且是在持有 `_captureLock` 的狀態下）、`Program.cs:57-68`；app 端 `NamedPipeSensorFeed.cs:72`（`ReadLineAsync` 沒有逾時）
- **在初步線索中**：否
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**；NAudio 的 `Dispose → Join` 行為依原始碼理解推論，**需實測**。

**觸發情境**：USB 音訊驅動在斷電或上電過渡期間卡住某個 IAudioClient 呼叫（`Initialize`、`GetBuffer`、`Stop`），或 audiosrv 回應很慢。

**根因分析**
- `Poll` 是在 `ServeOneClientAsync` 的寫入迴圈中**同步**呼叫的。所以音訊重建期間，CPU/Mem/GPU 也停止送出；如果 COM 呼叫或 `Join()` 永遠不返回，**整個 helper 的串流就永久停止**。而 watchdog 本身也跑在同一條執行緒上，自然無法自救。
- App 端連線仍然開著，`ReadLineAsync` 會永遠等下去，不會觸發重連；加上 C‑03，所有 sensor 畫面都會凍結。

**建議修法**
- 音訊的 watchdog / 重建移到 provider 自己的背景執行緒（或 `Task.Run` 加上自己的 1 Hz 計時），`Poll` 只讀 `_bands`，不做 I/O。
- Teardown 移到背景 task 執行。如果超過 N 秒還沒完成，就放棄那個物件、記錄 log，再建立新的 capture（會洩漏一個卡住的 thread，但比整個停擺好）。
- App 端加讀取逾時：超過約 5 秒沒有任何一行就主動斷線重連（helper 正常時每秒會送出約 100 行，這個條件很容易判斷）。

---

### C‑11 — 持續性故障下的重建風暴【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:184-192`（`Volatile.Write(ref _nextRetryTick, 0)`）、`:172-179`、`:400-409`（`!_capturing` 時**任何**裝置的狀態變更都會觸發）
- **在初步線索中**：否（審查重點 #6「持續性故障是否變成靜默的忙碌迴圈」）
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**觸發情境**
- 裝置處於「`StartRecording` 成功，但 capture thread 一啟動就失敗」的狀態：capture thread 觸發 `RecordingStopped` → `RequestRestart` 把 backoff 歸零 → 下一個 Poll（約 47 ms 後）就重建 → 又失敗……
- 螢幕休眠時，HDMI/DP 音訊 endpoint 反覆變換狀態，或藍牙耳機不斷嘗試重連：在 dark 狀態下，每個通知都會把 backoff 歸零。

**根因分析**：設計的 1 秒 backoff 只套用在「建立階段拋例外」這一條路徑；另外兩條路徑都會把 backoff 歸零。只要故障持續，重建頻率就會跟著 Poll 跑到約 21 Hz（C‑15），每次都建立 COM 物件、thread 和 event handle，還會重設分析狀態。這雖然不是 100% CPU 的忙碌迴圈，但它是一個沒有上限、沒有 log 的高頻重試。

**建議修法**：用指數 backoff（1 秒 → 上限 30 秒），只有在 capture「實際收到資料並穩定運行 ≥ 5 秒」之後才重設；`RequestRestart` 只標記「需要重建」，再加上最小間隔（例如距離上次重建至少 250 ms）。

---

### C‑12 — `TryStartCapture` 失敗路徑沒有釋放已建立的物件【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:144-165`
- **在初步線索中**：否
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**。

**觸發情境**：裝置存在，但 `new WasapiLoopbackCapture(device)` 或 `StartRecording()` 失敗。典型例子：另一個程式以 **exclusive mode** 佔用 USB DAC（音樂播放軟體的 WASAPI exclusive 輸出；以 USB DAC 使用者來說這很常見），`IAudioClient::Initialize` 回傳 `AUDCLNT_E_DEVICE_IN_USE`。

**根因分析**：`catch` 只把欄位設成 null，區域變數 `device`（`MMDevice`）和 `capture`（含 `AudioClient` 的 COM RCW 與 event handle）都**沒有 Dispose**。exclusive 播放期間每秒重試一次，就每秒洩漏一組物件，只能等 GC finalizer 收回，COM 參考的釋放時間不確定。

**建議修法**：把 `device`/`capture` 宣告在 `try` 之外，在 `catch` 裡解除事件並依序 `Dispose`（參照 `DisposeCapture` 的寫法）。另外，對 `AUDCLNT_E_DEVICE_IN_USE` 可以拉長 backoff，並記錄一次「裝置被 exclusive 佔用」。

---

### C‑13 — 分析參數綁定「FFT 幀」：band 重複，高取樣率時行為劇變【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:33-42`（固定 `FftSize = 1024`、`Attack/Release/PeakDecay` 以每幀為單位）、`:286-316`（band 邊界）、`:321-327`
- **在初步線索中**：否（審查重點 #2「取樣率變更」）
- **硬體註記**：**僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**（USB DAC 常被設定成 96/192 kHz）。

**根因分析（數值推導）**
- band 的比例是 `(16000/30)^(1/24) ≈ 1.2990`；48 kHz 時 `binHz = 46.875`：
  - band 0（30–39 Hz）、1（39–51）、2（51–66）、3（66–85）全部算成 `lo = hi = 1`，**4 欄讀的是同一個 bin**，數值完全相同；band 4 也包含 bin 1；bin 3 同時被 band 5、6、7 使用。
  - 96 kHz（`binHz = 93.75`）時 band 0–6 都只讀 bin 1（7 欄相同）；192 kHz（`binHz = 187.5`）時 band 0–7 都只讀 bin 1（8 欄相同）。`AudioBarsLayer` 的低音區（band 0–7）因此退化成單一 bin（中心 187.5 Hz），50–90 Hz 的大鼓幾乎反映不出來。
- 時間常數：`Compute` 的頻率是 `sampleRate / 1024`。48 kHz 時約 47 Hz，Release 衰減到 10% 約需 0.47 秒（符合註解的 "~0.45s"），`PeakDecay` 半衰期約 1.5 秒；192 kHz 時約 187.5 Hz，分別變成 **0.12 秒**與 **0.37 秒**。也就是說，平滑與 AGC 的手感會隨使用者在「聲音設定」裡選的取樣率改變 4 倍。
- 相鄰 band 共用邊界 bin（`hi` 和下一個 band 的 `lo` 是同一個值），會重複計算。

**建議修法**
- 依 `_sampleRate` 選擇 FFT 大小（例如讓 `binHz ≈ 11–23 Hz`：48 kHz → 2048–4096，192 kHz → 8192–16384），或先降取樣到 48 kHz 再分析；hop 以時間固定（例如約 21 ms），可以搭配 overlap。
- 平滑與衰減改用每秒常數：`factor = Math.Pow(perSecond, hopSeconds)`。
- 低頻 band 用 bin 內插或 zero‑padding，並確保每個 band 至少有一個獨占 bin。
- 補上 44.1/48/96/192 kHz 的單元測試（§3.6）。

---

### C‑14 — Parent watchdog 漏洞【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/Program.cs:24-27`、`:71-83`（`:75` `GetProcessById`、`:79-82` catch 之後「keep running」）
- **在初步線索中**：**是**（「沒帶 PID 參數時會永久運行」— 查證屬實）

**根因分析**
1. `args` 為空或不是整數時，完全不監看父程序。正常流程一定會帶 PID，所以這只在手動執行時發生，影響小。
2. **比較重要的漏洞**：`Process.GetProcessById` 在父程序**已經結束**時會拋 `ArgumentException`，`:79` 的 catch 卻選擇「keep running」。如果 app 在 `Process.Start` 之後、helper 執行到 `:75` 之前就 crash（啟動早期例外、E‑03 那類設定檔崩潰），helper 就變成**永久孤兒**，持續佔用 pipe 並執行 WASAPI capture（接著觸發 C‑08）。這和 ARCHITECTURE.md:127 的「never orphans」不一致。
3. PID 重用：父程序結束後 PID 被其他程序拿去用，helper 就會監看錯的程序（機率低）。
4. 結束時呼叫 `Environment.Exit(0)`，`ISensorProvider.Dispose()` 從來不會執行（`Program` 沒有任何 dispose 路徑），所以 `UnregisterEndpointNotificationCallback`、`nvmlShutdown` 都沒有被呼叫。由 OS 回收即可，影響小，但擁有權在程式碼上看不出來（§9 資源釋放）。

**建議修法**
- 「無法確認父程序」時應該**結束**（fail closed），而不是繼續執行；沒帶參數時也一樣（或只在 `#if DEBUG` 允許）。
- 更穩健的做法：app 用 **Job Object** 搭配 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 收納 helper（P/Invoke 放在 Windows 專案、經 Core 介面，符合規則 4）。這樣 app 不論怎麼結束，OS 都會一併終止 helper，也不會有 PID 重用的問題。
- 在 `Environment.Exit` 之前呼叫 provider 的 `Dispose`，或在註解中明確寫「交給 OS 回收」。

---

### C‑15 — 串流節奏與 back‑pressure【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/Program.cs:57-68`（`:63-64` 每個 sample 序列化一次 + `WriteLineAsync`，`AutoFlush = true`；`:67` `Task.Delay(33)`）
- **在初步線索中**：**是**（「每 33 ms 對每個 sample 各做一次 serialize + `WriteLineAsync`，client 很慢時的 back‑pressure」— 部分屬實，見 §4 的排除說明）

**根因分析**
1. **實際頻率約 21 Hz，不是註解的 30 Hz**：helper 沒有提高 timer 解析度（Windows 10 2004 之後解析度以程序為單位，預設 15.625 ms）。迴圈由 timer tick 驅動，喚醒時間會鎖在 tick 剛過之後，所以 `Delay(33)` 會落在第 3 個 tick，也就是約 46.9 ms，換算約 21 Hz。音訊在 48 kHz 時每 21 ms 就有一幀新資料，等於一半以上被丟掉，視覺上較不跟拍。
2. **冗餘傳輸**：metrics 每秒才更新一次（`SystemMetricsProvider.cs:71`），卻每個 tick 都重送 4 行，大約佔 80% 的行數與 `WriteFile` 系統呼叫（每秒約 100 次）。
3. **寫入沒有逾時**：如果 client 連上後不讀（C‑07 的 squatter、或 app 卡住），pipe 緩衝填滿後 `WriteLineAsync` 會永遠等待，helper 停住，唯一的 instance 也被佔住。沒有記憶體無限成長的問題（見 §4）。

**建議修法**
- 改成**推送式**：音訊在 `Compute` 產生新幀時才送（可以限速到 30–60 Hz）；metrics 只在 1 Hz 更新時送。
- 如果維持輪詢，改用 `Stopwatch` 目標時間排程（`Delay(nextDue - now)`），讓平均頻率正確。
- 寫入加上 `CancellationTokenSource(TimeSpan.FromSeconds(2))`，逾時就斷開該 client。
- 也可以把同一個 tick 的多個 sample 合併成一次 `Write` + 一次 flush。

---

### C‑16 — 可觀測性為零：helper 沒有 log，feed 吞掉所有錯誤【Low】

- **位置**：`Program.cs:40-43,79-82`、`NamedPipeSensorFeed.cs:58-62,74-77,88-91`（完整的 catch 分類見 §3.3）
- **在初步線索中**：否（審查重點 #6）

**根因分析**：C‑01、C‑04、C‑05、C‑08、C‑11、C‑12 這些故障，**沒有一個會留下任何紀錄**。helper 沒有 log sink（規則 6 的 `%LOCALAPPDATA%\RSS_II_RGB\Logs\` 下沒有 helper 子目錄）；`NamedPipeSensorFeed` 拿不到 `ILogSink`；JSON 反序列化失敗被當成「略過壞行」靜默丟棄。所以版本錯配（C‑21）會讓所有資料被靜默丟掉。使用者回報「音訊不動了」時，沒有任何線索可以查。

**建議修法**
- Helper 加一個輕量的 rotating file log，寫到 `Logs\SensorsHost\`（和 E‑11 建議的 `Logs\<元件>\` 結構一致），或把診斷行經由 pipe 傳給 app（例如 `kind = Diagnostic`），由 app 統一寫 log。
- 每類失敗**只記第一次**，加上計數，並 rate‑limit。
- Feed 接收 `ILogSink`（介面在 Core，不違反規則 4），記錄連線失敗、壞行與 EOF（rate‑limited）。

---

### C‑17 — `SensorService.DisposeAsync` 不是冪等的【Low】

- **位置**：`src/RSS_II_RGB.App/SensorService.cs:101-121`（`:103` `_cts?.Cancel()`、`:120` `_cts?.Dispose()`）
- **在初步線索中**：否

**觸發情境**：`ShutdownRequested` 被觸發兩次。例如 E‑01 的情境：OS 關機被取消，之後使用者再從系統匣按「結束」，`App.OnShutdownRequested`（`App.axaml.cs:50-53`）就會第二次呼叫 `DisposeAsync`。

**根因分析**：第二次呼叫時，`_cts` 已經被 Dispose，`Cancel()` 會拋 `ObjectDisposedException`。這個例外在第一個 `await` 之前同步拋出，從 `async void` 處理常式逃出，造成**程序層級的未處理例外**，`_controller.DisposeAsync()` 也因此不會執行。另外，`_helper` 已 Dispose 後再讀 `HasExited` 會拋 `InvalidOperationException`，雖然會被 catch 吞掉。

**建議修法**：開頭加上 `if (Interlocked.Exchange(ref _disposed, 1) != 0) return;`。`Start()` 也要防止重複呼叫。

---

### C‑18 — NVML 載入與生命週期【Low】

- **位置**：`src/RSS_II_RGB.SensorsHost/SystemMetricsProvider.cs:141-160`（`:149` 寫死 index 0）、`:114-139`、`:211-224`（`[DllImport("nvml.dll")]`，沒有 `DefaultDllImportSearchPaths`）
- **在初步線索中**：否（審查重點 #3）

**根因分析**
1. **DLL 搜尋路徑**：沒有 NVIDIA GPU 時，系統目錄裡沒有 `nvml.dll`，`DllImport` 會繼續搜尋應用程式目錄與 `PATH`（以及繼承的 CWD），可能載入使用者可寫目錄裡被植入的 `nvml.dll`，在 helper 內以使用者權限執行任意程式碼。這不會提權，但屬於可以輕易加固的面。
2. **舊版驅動**：舊版 NVIDIA 驅動把 `nvml.dll` 放在 `C:\Program Files\NVIDIA Corporation\NVSMI\`，不在預設搜尋路徑內，GPU 指標會靜默缺失。
3. **只取 index 0**：多 GPU（例如運算卡 + 顯示卡）時可能讀錯卡。
4. **失效後不會重新初始化**：`_nvmlReady` 一旦是 true 就不會再檢查。驅動更新或 TDR 之後，`nvmlDeviceGet*` 會持續回傳錯誤（例如 `GPU_IS_LOST`），GPU 指標就永久消失；加上 C‑03，app 端會一直顯示舊值。
5. 已確認沒問題的部分：`nvmlUtilization_t` 與 `MEMORYSTATUSEX` 的佈局正確；`nvmlInit` 失敗或缺 DLL 時 `catch` 會設 `_nvmlReady = false`，符合預期（見 §4）。

**建議修法**：加上 `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`，或用 `NativeLibrary.TryLoad` 依序嘗試 System32 與 NVSMI 的絕對路徑；連續失敗 N 次時執行 `nvmlShutdown` 再 `nvmlInit` 重新取得 handle；GPU 選擇可以改成列舉並優先挑有顯示輸出的卡（或在設定中開放選擇）。

---

### C‑19 — `ReadCpu` 的 `ulong` 下溢【Nit】

- **位置**：`src/RSS_II_RGB.SensorsHost/SystemMetricsProvider.cs:97-105`
- **在初步線索中**：否

`dTotal - dIdle` 是 `ulong` 運算。`GetSystemTimes` 的各個值是跨 CPU 的累加，取樣並非原子；如果某次 `dIdle` 略大於 `dTotal`，結果會下溢成極大值，再被 `Math.Clamp` 夾成 **100%**，CPU bar 瞬間滿格。**建議**：改用 `long`/`double` 運算，再 `Math.Clamp(…, 0, 100)`；或在 `dIdle > dTotal` 時把這次當成 0%。首次取樣回傳 NaN（`:89-95`）的處理正確。

---

### C‑20 — `OnDefaultDeviceChanged` 不分 role【Nit】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:391-398`
- **在初步線索中**：否

Capture 綁定的是 `Role.Console`（`:144`），但只要是 Render 的任何 role（包括 `Communications`）變更就會重建。例如 Teams 或 Zoom 把預設通訊裝置換成耳機時，capture 會被無謂地拆掉再重建，分析狀態也被重設，造成一瞬間的 AGC 跳動。**建議**：只在 `role == Role.Console`（或與綁定時相同的 role）時呼叫 `RequestRestart`。

---

### C‑21 — Schema 沒有版本；`CpuTemp` 沒有 producer【Nit】

- **位置**：`src/RSS_II_RGB.Core/Ipc/SensorContracts.cs:6-14,21,34-35`、`src/RSS_II_RGB.App/KeyboardController.cs:373-375`
- **在初步線索中**：否（§8「schema 版本相容」）

- `SensorKind` 以**整數**序列化（`JsonSourceGenerationOptions` 只設定 property naming），而且列舉值是隱含的。日後如果在中間插入新的 kind，舊的 helper 和新的 app 之間會**靜默錯位**（例如 `AudioBands = 2` 被解讀成別的 kind）。整個合約沒有版本欄位，也沒有握手。
- `SensorKind.CpuTemp` 在 helper 端沒有任何 producer（`SystemMetricsProvider` 只送 CpuUtil/MemUtil/GpuUtil/GpuTemp）。全域效果的設定遷移（`MainViewModel.cs:171-173`）已經處理掉這個選項，但 `KeyboardController.cs:373-375` 仍會為 `settings.json` 裡**舊的 zone** 建立 `TempIndicatorLayer(gpu:false)`，而它**永遠是暗灰色**。
- **建議**：列舉加上明確的數值（並註明「只能新增、不可重排」），或使用 AOT‑safe 的 `JsonStringEnumConverter<SensorKind>`；連線後的第一行送一個 `{ "protocol": 1 }` 握手；zone 的設定遷移補上 CpuTemp/GpuTemp（屬 E），或者乾脆移除 `CpuTemp`。

---

### C‑22 — `LocateHelper` 的 dev fallback 是死碼，而且寫法脆弱【Nit】

- **位置**：`src/RSS_II_RGB.App/SensorService.cs:81-99`（`:89`）；`GifImportService.cs:236` 寫法相同（屬 D）
- **在初步線索中**：**是**（「`Replace` 字串替換，路徑中出現多次會出錯」— 查證屬實，但實際影響很小）

- `string.Replace` 會取代**所有**出現的 `"RSS_II_RGB.App"`，而且比對時區分大小寫（Windows 路徑不區分）。
- 更關鍵的是：實際的 App 輸出目錄是 `src\RSS_II_RGB.App\bin\Release\net10.0-windows\win-x64\`（帶 RID），而 helper 的建置輸出是 `src\RSS_II_RGB.SensorsHost\bin\Release\net10.0-windows\`（`App.csproj:53` 把 `RuntimeIdentifier` 移除了，所以沒有 RID 子目錄）。替換後的路徑因此**永遠不存在**，`:88` 註解說的「share the bin/<cfg>/<tfm> layout」並不成立。好在 `App.csproj:57-59` 一定會把 helper 複製到 `sensorshost\`，第一個候選路徑永遠會先命中，所以功能上沒有問題。
- 這段 fallback 也會進入 Release 版本，等於在發佈版裡留下一個「到安裝目錄的兄弟目錄找 exe 來執行」的搜尋路徑（例如安裝在 `...\RSS_II_RGB.App\` 時，會去找 `...\RSS_II_RGB.SensorsHost\`）。
- **建議**：直接刪除 fallback，或包在 `#if DEBUG` 裡並改用「往上找到 `src\` 再組路徑」的明確寫法。

---

### C‑23 — 良性資料競爭：`ResetAnalysis()` 在 `StartRecording()` 之後【Nit】

- **位置**：`src/RSS_II_RGB.SensorsHost/AudioProvider.cs:151-154`、`:336-345`
- **在初步線索中**：否

新 capture thread 啟動後，可能在 Poll thread 執行 `ResetAnalysis()` 的同時進入 `OnDataAvailable`，造成 `_accum`、`_accumPos`、`_peaks`、`_smoothed` 同時被兩條執行緒讀寫。已確認**不會越界**（只有 capture thread 會遞增 `_accumPos`，另一邊只會寫 0），最壞只是第一幀的數值混雜；實務上第一筆資料要約 50 ms 後才到。**建議**：把 `ResetAnalysis()` 移到 `StartRecording()` 之前，順序就自然正確。

---

### C‑24 — 文件 / 註解漂移【Nit】

- **位置與內容**
  - `RSS_II_RGB.SensorsHost.csproj:3-8`：還寫著「Future non‑AOT helper」、「LibreHardwareMonitor」、「Milestone 1 ships only a stub」，規則編號也寫成「rule 5/6」（規則 6 是 log 路徑）；另外只設了 `<Platforms>x64</Platforms>`，沒有 `<PlatformTarget>`（實際上是 AnyCPU，與 App 的 x64 不一致，在 ARM64 上會以 native ARM64 執行）。
  - `SensorContracts.cs:17,24-26`：寫著「(future) … SensorsHost」、「Milestone 1 ships only this contract」，已經過時。
  - `docs/ARCHITECTURE.md:134-139`：只描述 `RecordingStopped` 自癒，沒有提到 `a838070` 加入的 `IMMNotificationClient` 與 1 Hz endpoint poll。
  - `AudioProvider.cs:12-13`：寫著「Bands stay at zero when nothing is playing」，與 C‑06 的實際行為相反。
  - `Program.cs:67` 的「~30 Hz」實際約 21 Hz（C‑15）。
  - `CoreConstants.cs:4` 的規則編號錯誤，已列於 E‑12。
- **建議**：一併更新。

---

### C‑25 — 規則 3/4/7 小項【Nit】

- **位置**：`SensorService.cs:28-53`、`:53`、`Program.cs:42,67`、`NamedPipeSensorFeed.cs:24,45,55`、`SystemMetricsProvider.cs:71,165`
- **在初步線索中**：否

- **規則 3**：`SensorService.Start()` 在 UI 執行緒（`App.axaml.cs:41`）同步執行 `File.Exists` 與 `Process.Start`（`CreateProcess` 約數十毫秒，影響小）；`SystemMetricsProvider.Dispose` 用 `_loop?.Wait(1500)` 同步等待非同步工作（不過它是死碼，見 C‑14）。
- **規則 4**：`SensorService` 直接 `new NamedPipeSensorFeed()`（Windows 具體型別），沒有經由 `ISensorFeed` 注入，所以 `PumpAsync` 無法用 fake feed 測試（和 E‑13 同一個模式）。
- **規則 7**：pipe 名稱已集中到 `CoreConstants`，很好。但 helper 專案沒有自己的常數檔，計時值（33/500/1000/2000 ms）散落在 `Program` 與 feed 中，`"nvml.dll"`/`"kernel32.dll"` 寫在屬性上（屬性需要 const，可以集中成 `const string`）。App 端 helper 路徑字串已列於 E‑12。
- **建議**：建立 `SensorsHostConstants.cs`；`SensorService` 接受 `Func<ISensorFeed>` 或 `ISensorFeed`，在組成根注入。

---

## 3. 橫切審查（§9）與跨區塊合約（§8）

### 3.1 CLAUDE.md 規則 1–8

| 規則 | 結論 |
| --- | --- |
| 1 語言 | ✅ 程式碼、註解、log 字串全是英文；區塊 C 沒有 UI 字串。 |
| 2 Single instance | ⚠️ App 有 Mutex（E 審查），但 **helper 沒有**單一實例保護 → C‑08。 |
| 3 Async | ⚠️ 小項 → C‑25；helper 內 `Poll` 同步執行 COM 呼叫 → C‑10（屬設計問題）。 |
| 4 平台抽象 | ✅ `Core/Ipc`、`Core/Sensors` 是純邏輯；pipe 實作在 Windows 專案。⚠️ `SensorService` 直接 new 具體型別 → C‑25。建議的 Job Object 與 `GetNamedPipeClientProcessId` 要放在 Windows 專案並經 Core 介面。 |
| 5 AOT‑safe | ✅ App 端只用 source‑gen `SensorJsonContext.Default.SensorSample`、`IAsyncEnumerable`；沒有反射。Helper 刻意不做 AOT（`DllImport`、NAudio COM interop）是文件化的取捨。建議的 `PipeOptions.CurrentUserOnly`、`JsonStringEnumConverter<T>` 都是 AOT‑safe 的。 |
| 6 Logs | ⚠️ Helper 完全沒有 log → C‑16；App 端透過共用 sink（根目錄問題歸 E‑11）。 |
| 7 Magic strings | ✅ pipe 名稱已集中；⚠️ 其餘 → C‑25 / E‑12。 |
| 8 Vendor | ✅ 區塊 C 不依賴 `vendor/`，NAudio 來自 NuGet。 |

### 3.2 執行緒模型（區塊 C 相關的 7 種情境）

| 執行緒 | 所在 | 觸碰的狀態 | 同步 | 結論 |
| --- | --- | --- | --- | --- |
| Helper main | `Program.Main` → `provider.Start()` | `_enumerator`、`_capture` | `_captureLock` | ✅（MTA，沒有 `[STAThread]`，NAudio COM 可跨執行緒使用） |
| Helper serve loop（thread pool，依序執行） | `ServeOneClientAsync` → `Poll` | 重建、`_nextHealthCheckTick`、讀 `_bands` | `_captureLock`、`_gate` | ⚠️ 重建 / COM 卡住會凍結串流 → C‑10；lost wakeup → C‑05 |
| NAudio capture thread | `OnDataAvailable`/`Compute`/`OnRecordingStopped` | `_accum`、`_peaks`、`_smoothed`、寫 `_bands` | `_gate`（只有 publish） | ✅ teardown 時有 `Join`；⚠️ C‑23 的良性競爭 |
| COM notification thread（MTA） | `DeviceNotificationClient` | `_capturing`、`_nextRetryTick`、`_bands` | `_gate` | ✅ 不拿 `_captureLock`、不碰 COM，不會死結；⚠️ 語意競態 → C‑05 |
| Metrics loop（thread pool） | `PollLoopAsync` | `_cpu…`、NVML | `_gate` | ✅ |
| App pump（thread pool） | `SensorService.PumpAsync` → `SensorState.Apply` | `SensorState` | `SensorState._gate` | ✅；⚠️ 輸入驗證 → C‑09 |
| App engine thread | Sensor/Metric layer → `SensorState` getter | 讀 | `SensorState._gate` | ✅；⚠️ null 陣列會讓 engine 結束 → C‑09 |

鎖順序：唯一的巢狀順序是 `_captureLock → _gate`（`ResetAnalysis` 在 `TryStartCapture` 內）；沒有任何路徑反向取得，**沒有死結風險**。

### 3.3 例外處理（裸 `catch` 分類）

| 位置 | 類型 | 評估 |
| --- | --- | --- |
| `Program.cs:40` | 吞掉的錯誤 | ⚠️ pipe busy、NaN 序列化、`Poll` 例外都會變成靜默的 2 Hz 重試 → C‑04/C‑08/C‑16（不是 CPU 忙碌迴圈，但會永久靜默失效） |
| `Program.cs:79` | 錯誤的預設值 | ⚠️ 父程序找不到時繼續執行 → C‑14 |
| `AudioProvider.cs:121` | 刻意的盡力而為 | ✅ 通知註冊失敗時還有兩條後備路徑 |
| `AudioProvider.cs:156` | 盡力而為 + backoff | ⚠️ 洩漏 → C‑12；沒有 log → C‑16 |
| `AudioProvider.cs:213` | 盡力而為 | ✅（觸發重建） |
| `AudioProvider.cs:360,361,363,373,377` | teardown 盡力而為 | ✅ |
| `SystemMetricsProvider.cs:73` | 取消 | ✅（可以縮小成 `OperationCanceledException`） |
| `SystemMetricsProvider.cs:134` | 盡力而為 | ⚠️ 不會重新初始化 → C‑18 |
| `SystemMetricsProvider.cs:156` | 刻意的盡力而為 | ✅ 沒有 NVIDIA GPU / 沒有 DLL |
| `SystemMetricsProvider.cs:165,168` | dispose | ✅（死碼） |
| `NamedPipeSensorFeed.cs:58` | 吞掉的錯誤 | ⚠️ 沒有 log；pipe 不存在時造成 spin → C‑02/C‑16 |
| `NamedPipeSensorFeed.cs:74` | 視為 EOF | ✅ |
| `NamedPipeSensorFeed.cs:88` | 略過壞行 | ⚠️ 沒有 log；版本錯配時所有資料被靜默丟棄 → C‑16/C‑21 |
| `NamedPipeSensorFeed.cs:101` | 取消 | ✅ |
| `SensorService.cs:106,115` | 關機 | ✅ |

### 3.4 資源釋放 / 擁有權

| 資源 | 擁有者 | 釋放點 | 結論 |
| --- | --- | --- | --- |
| Helper `Process` | `SensorService` | `DisposeAsync`（Kill + Dispose） | ⚠️ 不是冪等的 → C‑17；依賴 E‑02 的關機路徑；沒有 Job Object → C‑14 |
| `_cts`/`_pump` | `SensorService` | `DisposeAsync` | ⚠️ C‑17 |
| `NamedPipeClientStream`/`StreamReader` | feed 迴圈 | `using` | ✅ |
| `NamedPipeServerStream`/`StreamWriter` | serve loop | `using` | ✅ |
| `WasapiLoopbackCapture`/`MMDevice` | `AudioProvider` | `DisposeCapture` | ⚠️ 失敗路徑洩漏 → C‑12 |
| `MMDeviceEnumerator`/通知註冊 | `AudioProvider` | `Dispose` | ⚠️ `Dispose` 從未被呼叫（交給 OS）→ C‑14 |
| NVML | `SystemMetricsProvider` | `Dispose` | ⚠️ 同上 |

沒有發現重複 dispose（`Win32` 層不在本區塊範圍）。`SensorState` 由 `App` 建立並共用，不需要釋放。

### 3.5 跨區塊合約（§8 中與 C 相關的檢查點）

| 合約 | 檢查點 | 結論 |
| --- | --- | --- |
| `SensorSample` JSON / pipe（C → C → B） | schema 版本相容 | ❌ 沒有版本或握手；enum 以隱含整數序列化 → C‑21 |
| 〃 | `NaN` | ⚠️ 傳輸層（strict JSON）**無法**傳遞 NaN/Inf：反序列化端的 `TryGetDouble` 會拒絕非有限值，所以 NaN 不會進入 app ✅；但 helper 的音訊端沒有過濾，結果是整條 pipe 斷線 → C‑04；「沒有資料」無法表達 → C‑03 |
| 〃 | band 數量 | ✅ 兩端都使用 `CoreConstants.AudioBandCount = 24`；`AudioReactiveLayer`/`AudioVolumeLayer` 的緩衝是 64，`AudioBarsLayer` 是 24，都能處理 `n ≤ 緩衝`。⚠️ 隱含假設「n 個 band 平均分布在 30–16k Hz 的對數軸上」沒有寫在合約中 |
| 〃 | 未知 kind | ✅ `SensorState.Apply` 的 `switch` 沒有 default，會直接忽略 |
| `SensorState` 讀取（C → B） | 執行緒安全 | ✅ 每個 getter 都用 lock |
| 〃 | NaN 語意 | ✅ Temp/Metric layer 把 NaN 當成「沒有資料」（`SensorLayers.cs:41`、`MetricLayers.cs:69`）；⚠️ 只在啟動時成立 → C‑03 |
| 〃 | null / 長度 | ❌ 沒有驗證 → C‑09 |
| 〃 | `CpuTemp` | ⚠️ 有 consumer 但沒有 producer → C‑21 |
| Helper argv = 父 PID | | ✅ `SensorService.cs:39` 有傳；⚠️ 無法 attach 時繼續執行 → C‑14 |
| Pipe 名稱 | | ✅ 集中在 `CoreConstants.SensorPipeName`；⚠️ 全域固定 → C‑07/C‑08 |
| A → B → E「engine 結束 = 裝置遺失」 | | ⚠️ sensor 資料造成的 layer 例外也會被當成裝置遺失 → C‑09（`Compositor.cs:52` 沒有隔離例外，屬 B） |

### 3.6 測試缺口（不動架構即可補測的純邏輯）

> 計畫書把 C 的測試寫成「**無**」，但 `AudioBarsLayerTests.cs:24-27` 其實已經**間接**用到 `SensorState.Apply(AudioBands)` 與 `CopyAudioBands`，這部分應更正為「間接、部分覆蓋」。

1. **`SensorState`**（Core，可以直接測）：每種 kind 的 `Apply`；空陣列 / null（修正後）；`CopyAudioBands` 的 dest 比來源短或長；C‑03 修正後的 TTL 過期行為。
2. **`SensorJsonContext` 合約測試**（Core）：camelCase 欄位名稱、kind 以整數序列化（記錄現狀，防止日後被無意改動）、NaN 序列化會拋例外（記錄 C‑04 的前提）、`"values"` 缺少時反序列化成 null（記錄 C‑09 的危險）、未知 kind 能容忍。
3. **行解析**：把 `NamedPipeSensorFeed.ReadLineAsync` 的解析抽成 Core 的 `static bool TryParseSensorLine(string, out SensorSample)`（含 C‑09 的驗證），用表格驅動的測試覆蓋壞行、超長行、null 與超出範圍的值。
4. **音訊分析**：把 `AudioProvider` 的 `OnDataAvailable` / `Compute` 抽成不依賴 NAudio 的 `AudioBandAnalyzer`（輸入 `ReadOnlySpan<float>`、channels、sampleRate），放在 Core 或可測的共用程式庫（FFT 需要自帶實作或注入）。測試：靜音輸出 0；f Hz 正弦波讓對應 band 最大；NaN/Inf 輸入時輸出仍是有限值（C‑04）；44.1/48/96/192 kHz 的 band 對應與時間常數（C‑13）；沒有資料時會衰減（C‑06）。
5. **CPU 使用率計算**：把 `ReadCpu` 的差值計算抽成純函式，測首次取樣、`dTotal == 0`、`dIdle > dTotal`（C‑19）。
6. **`LocateHelper`**：改成接受 `baseDir` 參數，測 `Replace` 的邊界情況（或在 C‑22 刪除 fallback 後就不需要了）。
7. **重建狀態機**：把 `RequestRestart` / `TryStartCapture` 的旗標邏輯（世代、backoff）抽成小型狀態類別，用假時鐘測 C‑05 的 lost wakeup 與 C‑11 的 backoff。

---

## 4. 初步線索查證結果與排除說明

### 4.1 計畫書「初步線索」逐條查證

| # | 線索 | 結論 | 對應 |
| --- | --- | --- | --- |
| 1 | `SensorService` 只在 `Start()` 啟動一次 helper，crash 後沒有人重啟 | **屬實**。而且範圍更大：缺 runtime 時 log 會誤報 "started"，feed 會無限重連並造成 spin。 | C‑01、C‑02、C‑03 |
| 2 | `LocateHelper` 用 `Replace` 字串替換，路徑出現多次會出錯 | **屬實，但實際影響可以忽略**：第一個候選路徑一定會先命中；而且依實際 bin 佈局（App 帶 `win-x64` RID 子目錄、helper 沒有），fallback 路徑**永遠不存在**，是死碼。降為 Nit。 | C‑22 |
| 3 | SensorsHost 沒帶 PID 參數時會永久運行 | **屬實，但正常流程一定會帶 PID**。查證時另外發現更實際的孤兒路徑：父程序已結束時 `GetProcessById` 拋例外，catch 選擇繼續執行。 | C‑14 |
| 4 | `ServeOneClientAsync` 每 33 ms 對每個 sample serialize + `WriteLineAsync`（AutoFlush），client 很慢時的 back‑pressure | **部分排除**：pipe 寫入在緩衝填滿時會自然阻塞 writer，helper 內**沒有任何無界佇列**，app 端的 `Apply` 也很輕量，所以**不會有記憶體成長或延遲無限累積**，最大延遲受 pipe 緩衝大小限制。**仍成立的部分**：寫入沒有逾時（不讀的 client 會讓 helper 永久停住）、實際頻率約 21 Hz、metrics 冗餘重送。 | C‑15 |

### 4.2 審查重點中查證後無誤的項目（排除）

- **鎖順序與重入（重點 #1）**：`_captureLock → _gate` 是唯一的巢狀順序；`RequestRestart`、`Compute`、COM 回呼都只拿 `_gate`，而且不呼叫 COM；`DisposeCapture` 先解除事件再 `StopRecording`/`Dispose`，所以 teardown 不會重入 `OnRecordingStopped`；`Dispose → Join` 的時候，capture thread 只可能在等 `_gate`，而 `_gate` 不會被持有 `_captureLock` 的執行緒長時間占用，**不會死結**。`OnRecordingStopped` 不在自己的執行緒上 dispose，這一點的註解（`:169-171`）是正確的。問題只在旗標語意（C‑05）。
- **mono / stereo / 多聲道（重點 #2）**：`sum / channels` 的平均對 1–8 聲道都正確；`frameSize == 0` 有保護。
- **Silence gate 與 AGC 的數值範圍（重點 #2）**：NAudio 的 forward FFT 有 1/n 正規化（依原始碼理解），滿刻度正弦波的 bin 幅值約 0.25，所以 `PeakFloor = 0.02`（約 −22 dB）是有意義的增益上限，**不會**把極微弱的 band 放大到滿亮。`mag / _peaks[b]` 的分母至少是 0.02，不會除以零。在輸入是有限值的前提下，數值穩定。
- **`GetSystemTimes` 首次取樣（重點 #3）**：`_haveCpuBaseline` 讓第一次回傳 NaN，而 NaN 不會被送出，app 端就顯示「沒有資料」。正確。
- **NVML 載入失敗 / 沒有 NVIDIA GPU（重點 #3）**：`DllNotFoundException`/`EntryPointNotFoundException` 會被 `:156` 捕捉並設 `_nvmlReady = false`；GPU 指標是 NaN 所以不送，layer 顯示暗灰色。符合 README:110-112 的描述。
- **P/Invoke 結構佈局**：`FILETIME`（2×int）、`MEMORYSTATUSEX`（64 bytes，`dwLength` 用 `Marshal.SizeOf` 設定）、`nvmlUtilization_t`（2×uint）與 C 定義一致；`nvmlDeviceGetTemperature` 的 sensorType 0 = `NVML_TEMPERATURE_GPU`。
- **NaN 進入 app 的路徑**：strict JSON 讓 NaN/Inf 無法經過 pipe 傳進 app（反序列化端的 `TryGetDouble` 會拒絕非有限值，那一行被當成壞行略過），所以 layer 不會在 app 端遇到 NaN 以外的非有限值。
- **App 端 AOT 安全性**：`NamedPipeSensorFeed`/`SensorService`/`SensorState` 沒有反射；`FirstOrDefault` 在 AOT 下安全。
- **取消語意**：`ConnectAsync(2000, ct)`、`ReadLineAsync(ct)`、`Task.Delay(…, ct)` 都會傳遞 `ct`，`SensorService.DisposeAsync` 的 `await _pump` 會在合理時間內結束（不包含 E‑02 的關機路徑問題）。
- **未知 `SensorKind`**：`SensorState.Apply` 會忽略，不會拋例外。
- **Back‑pressure 的記憶體面**：見 4.1 #4。

---

## 5. 建議修正優先序（僅供規劃，本階段未實作）

1. **C‑07 + C‑02 + C‑08**（同一個改動）：反轉 pipe 角色或加上 `CurrentUserOnly`，pipe 名稱改成每個實例唯一。
2. **C‑01 + C‑03 + C‑14**：helper 生命週期監看與重啟、Job Object、`SensorState` TTL。
3. **C‑04 + C‑05 + C‑06**：音訊路徑的數值消毒、世代計數器、資料存活度與淡出。這三項直接對應 `a838070` 想解決的「USB DAC 恢復」可靠性，修正後需要在實機（USB DAC + selective suspend）重複驗證。
4. 其餘 Low/Nit 可以排進一般的重構，同時補上 §3.6 的測試。

依 CLAUDE.md Workflow rules，以上修正實作後，都要完整 rebuild 並檢查建置輸出（包含 `BuildAndCopySensorsHost` 的複製結果與 AOT 警告），才算完成。
