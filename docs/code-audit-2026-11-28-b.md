# Code Audit — 區塊 B：渲染引擎與效果合成

> 依據：[`docs/code-audit-2026-11-28-plan.md`](code-audit-2026-11-28-plan.md) §3、§8、§9、§10。
> 基準：`dev` 分支 HEAD **`a838070`**（所有行號以此為準；`src/` 與 `tests/` 工作樹無未提交變更）。
> 方法：**純靜態審查**。本回合沒有修改任何程式碼，沒有派發 subagent，也沒有讀取 `vendor/`。
> 審查日期：2026-11-28。
>
> ⚠️ **硬體聲明**：區塊 B 本身是純邏輯（`Core`），不直接碰硬體。不過有些 finding 的觸發條件或可見症狀牽涉鍵盤 hook 行為或 LED 的實際顯示效果（B‑05、B‑06），這些都是**僅靜態推論，尚未在實機（Scope II RX、fw 01.00.13）重現驗證**，各條目會再個別標註。

## 0. 範圍與限制

**已逐檔審查（區塊 B 檔案範圍）**

| 類別 | 檔案 |
| --- | --- |
| Engine | `src/RSS_II_RGB.Core/Engine/RenderEngine.cs` |
| 合成 | `Core/Effects/Compositor.cs`、`Core/Effects/IEffectLayer.cs`、`Core/Effects/EffectPrimitives.cs` |
| 效果層 | `Core/Effects/Layers/BaseLayers.cs`、`ReactiveLayers.cs`、`StarlightLayer.cs`、`SensorLayers.cs`、`MetricLayers.cs`、`GifLayer.cs` |
| 基礎型別 | `Core/Rendering/LedFrame.cs`、`Core/Rendering/Rgb.cs` |
| 測試 | `tests/RSS_II_RGB.Core.Tests/CompositorTests.cs`、`EffectLayerTests.cs`、`AudioBarsLayerTests.cs`、`RgbTests.cs`（另外也看了 `KbAnimTests.cs` 裡的兩個 `GifLayer_*` 測試） |

**為確認跨區塊合約而唯讀參照（不在本區塊下結論）**：`App/KeyboardController.cs`（`Rebuild` / z‑band / engine 生命週期，屬 E）、`App/MainViewModel.cs:144-402`（`Apply` 與 GIF 載入路徑，屬 D/E）、`App/MetricLayouts.cs`、`App/AudioBarRows.cs`、`App/Zone.cs`、`App/EffectChoice.cs`、`Core/Animation/KbAnim.cs`（屬 D）、`Core/Sensors/SensorState.cs`（屬 C）、`Core/Input/KeyEvent.cs`、`Core/Layout/KeyboardProfile.cs`、`Core/CoreConstants.cs`（屬 A）、`Windows/Win32KeyboardDevice.cs:283-287`（確認 `DisposeAsync` 是否冪等）、`docs/ARCHITECTURE.md`、`README.md`，以及已完成的 `docs/code-audit-2026-11-28-{a,c,e}.md`（避免重複，重疊處互相標註）。

**分工邊界（MainViewModel GIF 部分 vs GifLayer）**：
- `MainViewModel.ImportGifAsync` / `LoadGifAnimation`（`MainViewModel.cs:235-287`）的狀態、執行緒、例外處理歸 E；`.kbanim` 格式與 `KbAnim.Load` 的健壯性歸 D。**本報告不對這兩部分下結論。**
- 本報告只審查**播放端**：`GifLayer.Render` 如何把 `KbAnim` 的 grid 對應到 LED、`KbAnim.FrameAt` 在每一幀熱路徑上的行為（時間 → frame 的計算），以及 `KbAnim` 物件被多個 `GifLayer` 共用時的執行緒安全。`KbAnim` 建構子裡的時長累加只從「播放結果」的角度提出（B‑14），格式驗證的修法留給 D。

**限制**：
- 沒有執行程式、沒有 profiling。熱路徑配置量、FPS 與 timer 解析度的結論都是依 .NET runtime 行為推論。
- 「NaN / 超出範圍的浮點數 → 整數轉換」的結論依據 .NET 9 起 x86/x64 的**飽和轉換**語意（NaN → 0、超出範圍則夾到上下限）。專案目標是 .NET 10，所以適用。

---

## 1. Finding 總覽

| ID | 嚴重度 | 標題 | 位置 | 在初步線索中 |
| --- | --- | --- | --- | --- |
| B‑01 | **Medium** | `ApplyPendingLayers` 的「先讀、再設 null」不是原子操作，新的 layer set 可能遺失（lost update） | `RenderEngine.cs:33,60,117-131` | 否（審查重點 #1；E 報告 §4 交由 B 定案） |
| B‑02 | **Medium** | `Compose` / `layer.Render` 的例外沒有被隔離：engine 會 faulted，被當成「連線失敗」→ 每 2 秒無限重連（目前已有可觸發路徑） | `RenderEngine.cs:76-80`、`Compositor.cs:49-63` | 否（§8；可觸發路徑見 C‑09） |
| B‑03 | **Medium** | `KeyMask.FromIndices` 依「最大 index」配置陣列且沒有上限：`int.MaxValue` → `OverflowException`；大數值 → 每次 Rebuild 都配置數百 MB | `EffectPrimitives.cs:74-96` | 否（審查重點 #6；與 E‑04 同根） |
| B‑04 | Low | 每次 UI 變更都重建 layer：Starlight 星空瞬間全滅、需要約 3 秒才補滿；進行中的 Reactive 光暈 / 漣漪被截斷 | `StarlightLayer.cs:65-69,102-107`、`ReactiveLayers.cs:19,77`；觸發端 `KeyboardController.cs:255-345` | 否（審查重點 #7；E‑22 同源） |
| B‑05 | Low | `Over` 是「非黑即不透明」的二元判斷：Starlight overlay 的淡入 / 淡出是從**黑色**開始而不是從底色開始，亮底上會出現暗閃；多處註解仍寫 Additive | `Compositor.cs:78`、`StarlightLayer.cs:111-118`、`SensorLayers.cs:57-62,95-102,208` | 否（審查重點 #2） |
| B‑06 | Low | `_heldKeys` 遺失 key‑up 後沒有任何復原機制：該鍵的**下一次**按壓會被當成 auto‑repeat 吞掉 | `RenderEngine.cs:30,143-157` | 否（審查重點 #5） |
| B‑07 | Low | `RenderEngine.DisposeAsync` 會 dispose 外部傳入的 device：擁有權有歧義（目前沒有實際的重複 dispose） | `RenderEngine.cs:19,161` | **是** |
| B‑08 | Low | 尺寸不變量（scratch 長度 = frame 長度 = `profile.LedCount`）只靠呼叫端「剛好」一致，沒有任何檢查 | `Compositor.cs:19-23,46-60`、`RenderEngine.cs:35-45`、`IEffectLayer.cs:28` | 否（審查重點 #6） |
| B‑09 | Low | `MetricOverlayLayer` 對 cell index 與門檻陣列長度都沒有檢查，跟其他 layer 的防禦風格不一致（潛在問題，會掉進 B‑02） | `MetricLayers.cs:34-50,73,84,99-105` | 否 |
| B‑10 | Low | Audio band 數量的假設不一致：`new double[64]` magic number vs `AudioBandCount = 24`；`AudioBarsLayer` 收到超過 24 個 band 時會截斷，頻率對應也會錯 | `SensorLayers.cs:66,117,173,205,237-252` | 否（§8 band 數量） |
| B‑11 | Nit | 每次連線時，engine 在第一次 `SetEffectLayers` 之前就開始寫 frame：鍵盤會先閃一幀全黑 | `RenderEngine.cs:70-84`；觸發端 `KeyboardController.cs:149-153` | 否 |
| B‑12 | Nit | `List.Sort` 不穩定：相同 `ZOrder` 的 layer 合成順序不保證是加入順序 | `Compositor.cs:39-43` | 否 |
| B‑13 | Nit | 熱路徑上還有少量每幀配置（介面列舉器、`Task.Delay`）；不會造成掉幀，但和「allocates nothing」的宣稱不一致 | `MetricLayers.cs:60`、`RenderEngine.cs:105`、`StarlightLayer.cs:212`、`LedFrame.cs:8` | 否（審查重點 #3） |
| B‑14 | Nit | `GifLayer` 每幀用 `FrameAt` 線性掃描；`KbAnim` 總時長以 `int` 累加會溢位，播放端會靜默凍結在第一幀 | `GifLayer.cs:34`、`KbAnim.cs:38-49,77-92` | 否（播放端；格式驗證屬 D） |
| B‑15 | Nit | Starlight 加權抽籤的 fallback `keys[^1]` 在浮點誤差下可能選到權重為 0 的鍵（違反「不相鄰」規則） | `StarlightLayer.cs:190-202` | 否 |
| B‑16 | Nit | `Rgb.FromHsv` 沒有夾住 s/v，`Lerp` 用截斷：正確性完全依賴 .NET 9+ 的飽和轉換 | `Rgb.cs:13-20,23-42` | 否 |
| B‑17 | Nit | 文件 / 註解漂移（blend 模式、LED 數、「no log spam」） | 多處（見內文） | 否 |

> 嚴重度分布：Critical 0、High 0、Medium 3、Low 7、Nit 7。

---

## 2. Findings

### B‑01 — `ApplyPendingLayers` 不是原子交換，新的 layer set 可能遺失【Medium】

- **位置**：`src/RSS_II_RGB.Core/Engine/RenderEngine.cs:33`（`volatile _pendingLayers`）、`:60`（`SetEffectLayers` 直接寫入）、`:117-131`（`:119` 讀取、`:124` 設成 null）
- **是否在初步線索中**：否（屬審查重點 #1；E 報告 §4 已發現並交給 B 定案）

**觸發情境**：
1. Engine 執行緒在 `:119` 讀到 `pending = L1`。
2. 同一時間，UI 執行緒（`MainViewModel.Apply` → `KeyboardController.Rebuild` → `SetEffectLayers`）或 lifecycle 執行緒（`KeyboardController.cs:153`）寫入 `_pendingLayers = L2`。
3. Engine 執行緒在 `:124` 執行 `_pendingLayers = null`，**L2 被覆寫成 null**。

結果是 engine 套用 L1。L2（使用者最新的設定）永遠不會生效，鍵盤會停在舊效果，直到下一次 UI 變更才會恢復。這時 UI 與 `settings.json` 顯示的是新設定，鍵盤上卻是舊的，而且沒有任何 log。

**根因**：`volatile` 只保證可見性與排序，不保證「讀 + 寫」的原子性。這段程式的語意是「取出並清空」（take），必須用一次原子交換完成。

**發生機率**：每次交接的競態窗口只有幾奈秒，但拖曳 slider 時 `Apply` 每個 tick 都會呼叫 `Rebuild`（E‑22），而 engine 每秒檢查約 32 次，長期常駐下累積的機率不能忽略。最後一次寫入剛好被吞掉時，使用者會看到「放開 slider 後鍵盤不是最後的值」。

**建議修法**（本階段不實作）：
```csharp
IReadOnlyList<IEffectLayer>? pending = Interlocked.Exchange(ref _pendingLayers, null);
```
`SetEffectLayers` 可以保持 `Volatile.Write`，或為了防禦呼叫端在交接後改動 list，改成存 `layers.ToArray()` 的快照（目前 `KeyboardController` 每次都新建 `List`，交接後也不再碰它，所以這點只是防禦性建議）。補一個單元測試：用 fake device 讓 engine 跑起來，從另一條執行緒連續 `SetEffectLayers` N 次，驗證最後套用的一定是最後一次寫入的 set。

---

### B‑02 — Layer 例外沒有被隔離：engine faulted，被當成連線失敗並無限重連【Medium】

- **位置**：`src/RSS_II_RGB.Core/Engine/RenderEngine.cs:76-80`（`ApplyPendingLayers` / `DrainKeyEvents` / `Compose` 都在 `try` 之外）、`Compositor.cs:49-63`（`layer.Render` 沒有保護）；消費端 `KeyboardController.cs:158,163-166`
- **是否在初步線索中**：否（§8「寫入例外 = 裝置遺失；engine 結束 = 重連」；E 報告 §4 交由 B 確認；可觸發路徑見 C‑09）

**觸發情境**（目前就能觸發）：
- C‑09：pipe 送進 `{"kind":2,"values":null}` → `SensorState._audioBands = null` → engine 執行緒上的 `AudioReactiveLayer` / `AudioVolumeLayer` / `AudioBarsLayer.Render` 呼叫 `CopyAudioBands` 時拋出 NRE（`SensorState.cs:78`）。這可以來自 helper 的 bug，也可以來自 C‑07 的 pipe squatting。
- 潛在路徑：B‑08 的尺寸不一致、B‑09 的 `MetricOverlayLayer` 越界、以後新加的 layer 有 bug。

**後果鏈**：
1. 例外逃出 `RunAsync`，`_engineTask` faulted。
2. `KeyboardController.cs:158` 的 `await _engineTask` 拋出，`:163-166` 記一筆 **Error「Keyboard connection failed」**（含完整 stack），然後 teardown（關閉 HID handle、卸載 hook）。
3. 2 秒後重新偵測 → 重新連線 → `Rebuild` 建出同一組 layer → 同一個例外再拋一次。
4. **無限循環**：鍵盤每 2 秒閃一次（每次連線都先寫一幀黑色，見 B‑11），log 每 2 秒多一筆 stack trace，Reactive 每 2 秒失效一次。這也違反 `docs/ARCHITECTURE.md:90-91`「self‑heals without a restart or log spam」的宣稱。

**根因**：`RunAsync` 只把 `WriteFrameAsync` 包進 `try`，用來表達「寫入失敗 = 裝置遺失」。但「engine 結束」這個訊號同時承載了「render 邏輯錯誤」，兩種完全不同的故障被混在同一條通道上。E 端無從分辨，也沒有理由對 render 錯誤重開裝置。

**建議修法**：
- 在 `Compositor.Compose` 內對每個 `layer.Render` 各自 try/catch：出錯時把該 layer 標記為停用（從 `_layers` 移除，或之後一律輸出黑色 / 透明），並透過一個回呼（例如建構時傳入的 `Action<IEffectLayer, Exception>? onLayerFault`）通知 engine。Engine 端以 rate limit 記**一次** Warning（例如「layer 'audio' disabled: NullReferenceException」）。
- `RunAsync` 的 `Compose` 外層再包一層保險：非寫入類的例外不要結束迴圈；連續失敗時改成輸出最後一張成功的 frame 或全黑 frame，並記 log。
- 根本修法還是要在 C 端驗證輸入（C‑09），以及 B‑08 / B‑09 的參數檢查；這裡的隔離是縱深防禦。
- 測試：用一個會拋例外的 fake layer 加一個正常 layer，驗證 `Compose` 不會拋出、正常 layer 仍然輸出、faulty layer 被移除，而且回呼只被呼叫一次。

---

### B‑03 — `KeyMask.FromIndices` 依最大 index 配置、沒有上限【Medium】

- **位置**：`src/RSS_II_RGB.Core/Effects/EffectPrimitives.cs:74-96`（`:87` 的 `new bool[max + 1]`）；觸發端 `KeyboardController.cs:321`、`Zone.cs:27-28`（`settings.json` 的 `KeyIndices` 原封不動傳進來）
- **是否在初步線索中**：否（屬審查重點 #6 mask 長度邊界；與 E‑04 同根，E 報告建議「B 端也應拒絕超出範圍的 index」）

**觸發情境**（`settings.json` 位於使用者可寫入的 `%LOCALAPPDATA%`，屬不受信任輸入）：
- `"KeyIndices": [2147483647]`：`max + 1` 在 unchecked 下溢位成 `int.MinValue` → `new bool[負數]` 拋 **`OverflowException`**。啟動時 engine 還是 null，`Rebuild` 直接 return，所以看不出問題；一連上鍵盤，lifecycle 執行緒的 `Rebuild`（`KeyboardController.cs:153`）就會拋出 → 被當成連線失敗 → **每 2 秒無限重連**（症狀與 B‑02 相同，路徑在 `Rebuild` 而不在 engine）。已連線時 UI 執行緒上的 `Apply` 也會拋出（E‑04）。
- `"KeyIndices": [500000000]`：每次 `Rebuild` 都配置一個 **500 MB** 的 `bool[]`（LOH）。拖曳 slider 時每個 tick 都重建一次（E‑22），工作集會劇烈膨脹，GC 壓力極大，可能 OOM。
- 負數 index 會被 `:90` 的檢查忽略，這部分是正確的。

**根因**：註解（`:76-77`）說「Self-size to the highest index so the mask is device-independent」，用意是不依賴裝置的 LED 數，但這等於把陣列大小交給輸入資料決定。`Contains` 本來就只會查詢 `i < frame length`，超過 `LedCount` 的 index 完全沒有用處。

**建議修法**：
- 改成 `FromIndices(ReadOnlySpan<int> indices, int ledCount)`：陣列大小固定為 `ledCount`，忽略 `< 0` 或 `>= ledCount` 的 index（必要時回傳被丟棄的數量，讓呼叫端記 log）。呼叫端有 `_profile.LedCount` 可以傳。
- 如果要保留「device‑independent」的版本，至少要設上限（例如 `max >= 4096` 就拋 `ArgumentOutOfRangeException`），讓 `Rebuild` 能在一個明確的地方 catch。
- E 端在載入設定時驗證 zone（E‑04），兩邊都要做。
- 測試：`FromIndices([int.MaxValue])` 不拋例外、不配置大陣列；`FromIndices([-1, 5, 200], 107)` 只包含 5。

---

### B‑04 — 每次 Rebuild 都會重置有狀態的 layer【Low】

- **位置**：`src/RSS_II_RGB.Core/Effects/Layers/StarlightLayer.cs:65-69`（`_stars`、`_spawnCooldown` 都是實例狀態）、`:102-107`（一次只生一顆星，間隔 0.06–0.45 s）、`ReactiveLayers.cs:19,77`（`_active` 清單）；觸發端 `KeyboardController.cs:255-345`（每次都 `new` 全部 layer）、`MainViewModel.cs:289-357`（幾乎每個屬性變更都 `Apply`）
- **是否在初步線索中**：否（屬審查重點 #7；E‑22 從 E 端提出同一個現象）

**逐層確認**（審查重點 #7 要求確認哪些層真的會重置）：

| Layer | 狀態來源 | Rebuild 後 | 結論 |
| --- | --- | --- | --- |
| `BreathingLayer` | `ctx.Elapsed`（engine 時鐘） | 相位連續 | ✅ 不受影響 |
| `RainbowLayer` / `WaveLayer` | `ctx.Elapsed` | 連續 | ✅ 不受影響 |
| `GifLayer` | `_anim.FrameAt(ctx.Elapsed)` | 播放位置連續 | ✅ **不受影響**（E‑22 寫「`GifLayer`（動畫從頭播放）」不正確：新的 `GifLayer` 仍讀同一個 engine 時鐘，所以會接著播。只有重新連線、engine 重建時才會從頭播。） |
| `StarlightLayer`（base 或 overlay） | `_stars`、`_spawnCooldown`、`_keys` | **全部清空** | ⚠️ 星空瞬間全滅 |
| `KeypressFadeLayer` / `RippleLayer` | `_active` | **全部清空** | ⚠️ 進行中的光暈 / 漣漪被截斷 |
| Sensor / Metric / Solid | 無狀態 | — | ✅ |

**觸發情境**：開啟 Starlight overlay，拖曳亮度 slider（這正是 `docs/ARCHITECTURE.md:58-60` 推薦的「暗底加星空」用法），或調整任何不相關的設定（門檻、音訊靈敏度）：
- 所有星星**硬切消失**，沒有淡出。
- 補滿需要 `TargetCount = round(107 × 0.12) = 13` 顆 × 平均約 0.255 s ≈ **3.3 秒**；拖曳期間每個 tick 都重置，所以畫面上最多只有 1 顆星。
- Reactive 的影響較小（使用者操作 UI 時通常沒在打字）。

**根因**：layer 同時是「設定」也是「狀態容器」，而 E 的組合策略是每次整組重建。

**建議修法**（B 端可以提供的機制）：
- 在 `ApplyPendingLayers` 做狀態移轉：新舊 layer 的 `Id` 與型別相同時，呼叫一個選擇性的介面，例如 `IStatefulLayer.AdoptStateFrom(IEffectLayer previous)`。`StarlightLayer` 只在 mask 相同時接手 `_stars` / `_spawnCooldown`；`KeypressFadeLayer` / `RippleLayer` 接手 `_active`。這只在 engine 執行緒上執行，不需要額外同步。
- 或者採用 E‑22 的建議：E 端以 Id 重用 layer，參數沒變就不替換。
- 測試：對同一個 Id 建兩個 `StarlightLayer`，第一個 render 若干幀後移轉，驗證第二個的第一幀亮著的鍵與第一個相同。

---

### B‑05 — `Over` 的「非黑即不透明」造成暗閃；Additive / Over 註解不一致【Low】

- **位置**：`src/RSS_II_RGB.Core/Effects/Compositor.cs:78`（`(src.R | src.G | src.B) == 0 ? dst : src`）、`StarlightLayer.cs:111-118`（`s.Color.Scale(intensity)`）、`SensorLayers.cs:95-102`（`FromHsv(hue, 1, magnitude)`）；註解：`SensorLayers.cs:57-62`、`:208`；E 端註解 `KeyboardController.cs:288-289`
- **是否在初步線索中**：否（屬審查重點 #2「Over 時黑色視為透明」在所有層是否一致）
- ⚠️ **僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）目視驗證**（實際可見程度取決於 LED 的低亮度響應）。

**一致性檢查結果**：
- 所有用 `Over` 的層（Starlight overlay `KeyboardController.cs:284-285`、AudioBars `:301`、AudioReactive 全域 overlay `:307`）都依賴「scratch 預先清成黑色 = 透明」，這部分是一致的 ✅。
- Additive（Reactive）、Multiply（亮度）的使用也與 `docs/ARCHITECTURE.md:37-60` 一致 ✅。
- ⚠️ 問題在於 `Over` 是**二元**的：只要任一通道 ≥ 1 就完全取代底色。對於「強度連續變化」的 overlay，這個規則會產生不連續。

**觸發情境（Starlight overlay）**：一顆星誕生時 `env = Smooth(age01 / 0.12)` 從 0 平滑上升。`intensity × 255 ≥ 0.5` 時（約 `intensity ≥ 0.002`），`Scale` 會輸出 `(1,1,1)` 這類極暗但非零的顏色 → `Over` 直接**取代**底色。所以：
- 在亮底（例如 100% Rainbow）上，星星的鍵會先從底色**跳成幾乎全黑**，再慢慢亮起來；死亡時則是從星色淡到近黑，最後一幀才跳回底色。每顆星的生命頭尾都有一段「比底色還暗」的暗閃（淡入佔壽命的 12%，約 0.3–0.72 s；淡出佔 30%，約 0.75–1.8 s，其中強度低於底色的那一段）。
- 在文件推薦的 20% 暗底（底色約 51）上，現象較輕微，但仍然存在。

**觸發情境（全域 Spectrum overlay）**：音訊播放時，幾乎所有欄位的 `magnitude` 都大於約 0.002，所以整片鍵盤都會被頻譜取代（低能量欄位顯示為近黑色），底色完全看不到。依 `docs/ARCHITECTURE.md:50-51`，這是刻意設計（「stay legible even on bright effects」）。但 `SensorLayers.cs:61`（「a global overlay uses Additive so silent frames let the base show through」）和 `KeyboardController.cs:288`（「Additive so silent frames are transparent」）仍然描述 Additive，與實際的 `Over` 不符，容易誤導維護者。

**根因**：`Over` 沒有 alpha / coverage 的概念，layer 只能用「黑色」表達透明，無法表達「部分覆蓋」。

**建議修法**：
- 引入 coverage：例如新增 `BlendMode.Alpha`，讓 layer 額外填一個 `Span<byte>` alpha（或另開一個可選介面 `IAlphaEffectLayer`），由 compositor 計算 `dst × (1 − a) + src × a`。Starlight 寫入星星的**原始色**，並以 `intensity` 作為 alpha，淡入淡出就會從底色平滑過渡到星色。
- 低成本的替代方案：Starlight overlay 改用 `Max`（星星永遠不會比底色暗；缺點是暗星在亮底上看不見），或在 `Over` 中把亮度低於某個門檻的像素視為透明（只是把斷點移位，不能根治）。
- 修正 `SensorLayers.cs:57-62,208` 與 `KeyboardController.cs:288-289` 的註解。
- 測試：`Blend(dst=(200,0,0), src=(1,1,1), Over)` 目前回傳 `(1,1,1)`；修正後應有一個 coverage 測試鎖定新語意。

---

### B‑06 — `_heldKeys` 遺失 key‑up 後沒有復原機制【Low】

- **位置**：`src/RSS_II_RGB.Core/Engine/RenderEngine.cs:30,43`（per‑LED 狀態）、`:143-157`（down 時檢查、up 時清除）
- **是否在初步線索中**：否（屬審查重點 #5）
- ⚠️ **僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證**（key‑up 是否遺失取決於 `WH_KEYBOARD_LL` 在各情境下的實際行為，屬 A 的領域）。

**觸發情境**：`WH_KEYBOARD_LL` 收到某鍵的 key‑down，但沒有收到對應的 key‑up：
- `Win+L` / `Ctrl+Alt+Del` / UAC 提示：桌面切換到安全桌面後，放開按鍵的事件不會送到使用者桌面的 hook。
- Hook 因 `LowLevelHooksTimeout` 被 Windows 靜默移除（A‑03），之後又重新收到事件。
- 前景視窗屬於較高完整性等級的程序時，非提升權限的 LL hook 是否收得到事件（UIPI 行為，未實測）。

**後果**：`_heldKeys[k]` 停在 `true`。使用者**下一次**按下這個鍵時，key‑down 被當成 auto‑repeat 丟棄（沒有 Reactive 光暈 / 漣漪）；放開時清除，之後恢復正常。所以每遺失一次 key‑up 就會少一次反應，會自我修復，但沒有任何重設路徑（`_heldKeys` 只在 engine 重建時歸零）。最常見的情境是解鎖後第一次按 `L`，或按 `Delete` 沒有反應。

**根因**：auto‑repeat 判斷完全依賴「down/up 成對」。`KBDLLHOOKSTRUCT` 沒有 repeat 旗標，所以只能自己追蹤狀態，但沒有逾時保護。

**建議修法**：
- 每個鍵另外記錄「最後一次 down 事件的時間」。OS 的 auto‑repeat 事件間隔不會超過「初始延遲（最長約 1 s）」，之後每次最長約 400 ms。如果某鍵已標記為 held，但距離上一次 down 已超過約 1.1 s，就把這次 down 視為新的按壓。這可以涵蓋所有 key‑up 遺失的情境，而且不需要任何 OS 通知。
- 選擇性：在 session unlock 或 hook 重新安裝時清空 `_heldKeys`（需要 A/E 透過介面通知）。
- 測試：fake device 加上 `EnqueueKeyEvent(down k)`、`(down k)`（間隔超過 1.1 s 的模擬時間）時應產生兩個 hit；間隔 30 ms 時只產生一個 hit。目前 `RenderEngine` 直接使用 `Stopwatch`，要測試的話需要注入一個時鐘（例如 `TimeProvider`）。

---

### B‑07 — `RenderEngine.DisposeAsync` 會 dispose 不屬於它的 device【Low】

- **位置**：`src/RSS_II_RGB.Core/Engine/RenderEngine.cs:19`（`: IAsyncDisposable`）、`:161`（`DisposeAsync() => _device.DisposeAsync()`）；對照 `KeyboardController.cs:143,189-213`、`Win32KeyboardDevice.cs:283-287`
- **是否在初步線索中**：**是**（「`RenderEngine.DisposeAsync` 會 dispose 外部傳入的 device，與 `KeyboardController.TeardownConnectionAsync` 的 dispose 責任重疊」）

**查證結果**：
- 線索描述的「責任重疊」**在設計上屬實**：device 由 factory 建立，E 持有並在 `TeardownConnectionAsync`（`KeyboardController.cs:208-212`）dispose；`RenderEngine` 只是接收參數，卻宣稱擁有它。
- **目前沒有實際的重複 dispose**：全專案沒有任何地方呼叫 `RenderEngine.DisposeAsync`（E 只把 `_engine` 設成 null）。即使重複呼叫，`Win32KeyboardDevice.DisposeAsync` 只是 `SafeHandle.Dispose()`，本身就是冪等的。

**潛在風險**：
1. 日後有人「補上」`await engine.DisposeAsync()`，或改成 `await using var engine = ...`，device 就會在 E 還要使用它的時候被關閉。
2. `DisposeAsync` 不會停止 `RunAsync`。如果在 engine 還在跑時 dispose，下一次 `WriteFrameAsync` 會拋 `ObjectDisposedException`，被 `:91-97` 誤記成「device likely disconnected」。
3. 實作了 `IAsyncDisposable` 卻從來沒被 dispose，靜態分析器（CA2000 類）會產生誤導。

**建議修法**：把擁有權寫清楚，二選一：
- (a) engine 不擁有 device：移除 `IAsyncDisposable`（engine 本身沒有 unmanaged 資源，`ConcurrentQueue` / `List` 不需要釋放），並在 XML doc 註明「device is owned by the caller」。
- (b) engine 擁有 device：`DisposeAsync` 先取消並等待自己的 run loop（engine 內部需要保存 run task 與 CTS），再 dispose device；E 端就不要再 dispose。

建議採用 (a)，比較符合目前 E 的 lifecycle 結構。

---

### B‑08 — 尺寸不變量沒有被檢查【Low】

- **位置**：`src/RSS_II_RGB.Core/Effects/Compositor.cs:19-23`（無參數建構子預設為 Scope II 的 107；`Compositor(int ledCount)`）、`:46-60`（以 `framePixels.Length` 為迴圈上限，卻索引 `scratch[i]`）；`RenderEngine.cs:35-45`（接受任意大小的 `Compositor`，frame 卻依 `profile.LedCount` 建立）；各 layer 以 `target.Length` 為上限呼叫 `ctx.Layout.ByIndex(i)`（`BaseLayers.cs:116-121`、`ReactiveLayers.cs:125-127`、`SensorLayers.cs:95-97`、`GifLayer.cs:39-41`）；`IEffectLayer.cs:28` 的文件寫死「107 pixels」
- **是否在初步線索中**：否（屬審查重點 #6「mask 長度與 `LedCount` 不一致」）

**觸發情境**：系統隱含要求三個長度一致：`Compositor._scratch.Length`、`LedFrame.Length`、`ctx.Layout.LedCount`。目前唯一的呼叫端 `KeyboardController.cs:143` 剛好都用 `_profile.LedCount`，所以正確。但只要有任何一處不一致：
- frame 比 scratch 長：`Compositor.cs:60` 的 `scratch[i]` 每幀拋 `IndexOutOfRangeException` → B‑02 的無限重連。
- scratch 比 profile 長：所有用 `ctx.Layout.ByIndex(i)` 的 layer 越界。
- 典型的出錯方式：日後支援第二種鍵盤（A‑04 提到 ISO 版）時，有人沿用 `new Compositor()`（預設 107），或測試裡用預設的 `EffectContext` 建構子（固定為 `ScopeIILayout.Profile`），搭配別的 profile。

**mask 長度部分查證**：`KeyMask.Contains` 對超出陣列的 index 回傳 false（`EffectPrimitives.cs:98-99`），mask 比 frame 短或長都安全 ✅。問題只在 scratch / frame / profile 三者之間。

**建議修法**：
- `RenderEngine` 建構子驗證 `compositor.LedCount == profile.LedCount`（`Compositor` 需要公開 `LedCount`），不一致就拋 `ArgumentException`；或者乾脆由 engine 自己依 profile 建立 compositor。
- `Compositor.Compose` 開頭加 `if (frame.Length != _scratch.Length) throw ...`（只在交接時檢查一次也可以）。
- 修正 `IEffectLayer.cs:28` 的文件：改成「`LedCount` pixels of the connected profile」。

---

### B‑09 — `MetricOverlayLayer` 沒有任何邊界檢查【Low】

- **位置**：`src/RSS_II_RGB.Core/Effects/Layers/MetricLayers.cs:34-50`（建構子不驗證 thresholds）、`:73`、`:84`（`target[cell]` 沒有檢查）、`:99-105`（`thresholds[0..2]` 沒有檢查長度）
- **是否在初步線索中**：否

**觸發情境 / 查證**：
- 目前的呼叫端是安全的：`MetricLayouts.Build` 已過濾掉 `-1`（`MetricLayouts.cs:51-55`），所以 cell 一定小於 `LedCount`；`MainViewModel.Apply` 每次都新建長度為 3 的門檻陣列（`MainViewModel.cs:366-367`），`KeyboardController` 的預設值長度也是 3（`:88-89`）。
- 但這個 layer 是 `public` 的 Core API，與同檔、同層級的其他 layer 不一致：`AudioBarsLayer`（`SensorLayers.cs:229`）、`KeypressFadeLayer`（`ReactiveLayers.cs:41`）、`RippleLayer`（`:104`）都有做 `(uint)idx < (uint)target.Length` 的檢查。只要有一個呼叫端傳入長度 < 3 的門檻陣列，或 cell index 超出範圍，就會在 engine 執行緒上每幀拋例外，進入 B‑02 的重連迴圈。
- 門檻沒有驗證是否遞增（例如 `{90, 60, 30}`）：不會崩潰，但 bar 的格數會不符合直覺。E 的 UI 端也沒有限制（E‑03 範疇）。

**建議修法**：建構子驗證 `thresholds.Length >= 3`（不足就拋例外，或補上預設值），必要時先排序；`Render` 對 cell 做 `(uint)cell < (uint)target.Length` 檢查，與其他 layer 一致。補上 `MetricOverlayLayer` 的單元測試（目前完全沒有）。

---

### B‑10 — Audio band 數量的假設不一致【Low】

- **位置**：`src/RSS_II_RGB.Core/Effects/Layers/SensorLayers.cs:66`、`:117`（`new double[64]`）、`:173`（`new double[CoreConstants.AudioBandCount]` = 24）、`:205`（`n = CopyAudioBands(_bands)`，最多 24）、`:237-252`（`RegionLevel` 假設這 n 個 band 等比涵蓋 `AudioMinHz..AudioMaxHz`）
- **是否在初步線索中**：否（§8「`SensorSample` … band 數量」）

**觸發情境**：band 數量由 helper 決定（目前是 `AudioBandCount = 24`），但 app 端沒有任何握手或驗證（C‑21：schema 沒有版本）。如果 helper 與 app 的版本不一致，或 pipe 被冒充：
- helper 送 32 個 band：`AudioBarsLayer` 只複製前 24 個，卻把它們當成涵蓋完整的 30 Hz–16 kHz 來計算 `centre`，所以 bass / mid / treble 的分界全部錯位（treble 那排會反映中頻）。`AudioReactiveLayer` 能正確處理 32 個（≤ 64）。
- helper 送 100 個 band：`AudioReactiveLayer` / `AudioVolumeLayer` 只取前 64 個，再把它們當成全頻段，頻譜右側會缺高頻。

**根因**：三個 layer 各自假設緩衝區大小，而且 `64` 是 magic number（規則 7 的精神是集中管理常數；這裡是數字，不是字串，所以列為 Low 而不算違規）。

**建議修法**：三個 layer 統一使用一個具名常數（例如 `CoreConstants.MaxAudioBands`）；`SensorState` 增加 `AudioBandCount` 屬性，讓 layer 知道來源的真實數量，必要時重新取樣成 `AudioBandCount`。協定面的修法（band 數量寫進 schema、握手）屬 C（C‑21）。

---

### B‑11 — 連線時先寫出一幀全黑【Nit】

- **位置**：`src/RSS_II_RGB.Core/Engine/RenderEngine.cs:70-84`；觸發端 `KeyboardController.cs:149`（先 `Task.Run(RunAsync)`）→ `:153`（後 `Rebuild()`）
- **是否在初步線索中**：否

**情境**：engine 在 `Rebuild` 交出第一組 layer 之前就開始跑，第一輪 `Compose` 的 `_layers` 是空的 → `frame.Clear()` 之後全黑 → 寫入裝置。每次連線（包括 B‑02 / E‑19 的重連迴圈）鍵盤都會閃一下黑色，持續約 1 幀（約 31 ms），通常很難察覺。

**建議修法**：E 端調整順序（先設定 `_engine`、`Rebuild()`，再 `Task.Run`）；或者 engine 在「從未收到 layer set」時跳過寫入。

---

### B‑12 — `List.Sort` 不穩定【Nit】

- **位置**：`src/RSS_II_RGB.Core/Effects/Compositor.cs:39-43`
- **是否在初步線索中**：否

`List<T>.Sort` 是 introsort，不保證穩定。兩個 `ZOrder` 相同的 layer，合成順序不一定是加入順序。目前 `KeyboardController` 的 z‑band 都不重複（`ZBase = 0`、`250`、`500`、`1000`、zone 每個 +10、Reactive `30000` / `30010`、`500000`），所以實際上不會觸發。但 `IEffectLayer` 是公開介面，測試或日後的呼叫端很容易踩到（E‑26 提到 zone 超過 1000 個時 z 會重疊）。

**建議修法**：`Add` 時記錄遞增序號，排序鍵改成 `(ZOrder, seq)`；或在 XML doc 明確寫出「相同 ZOrder 的順序未定義」。

---

### B‑13 — 熱路徑上仍有少量每幀配置【Nit】

- **位置 / 是否在初步線索中**：否（審查重點 #3）

**逐項檢查結果**：

| 位置 | 每幀配置？ | 說明 |
| --- | --- | --- |
| `RenderEngine.cs:79` `EffectContext` | 否 | `ref struct`，`_hits` 透過 `CollectionsMarshal.AsSpan` 傳遞 ✅ |
| `Compositor.cs:41,65,67` | 否 | 都是 `static` lambda，沒有 closure；`foreach` 在 `List<T>` 上使用 struct enumerator ✅ |
| `RenderEngine.cs:127` `foreach (… in pending)` | 只在交接時 | 對 `IReadOnlyList` 列舉會配置 boxed enumerator，但只在 `SetEffectLayers` 後發生一次 ✅ |
| **`MetricLayers.cs:60`** `foreach (MetricBar bar in _bars)` | **是** | `_bars` 是 `IReadOnlyList<MetricBar>`（實際是陣列），透過介面列舉會**每幀**配置一個 enumerator（約 32–40 B） |
| **`RenderEngine.cs:105`** `Task.Delay(…, ct)` | **是** | 每幀配置 delay promise、timer 與 CT registration（約 200 B 等級） |
| `StarlightLayer.cs:212` `new Star` | 每次生星 | `class`，每秒約 2–16 次，每個約 100 B |
| `StarlightLayer.cs:152` `stackalloc` | 否 | 最多 107 × 8 B，在 stack 上 ✅ |
| `ReactiveLayers.cs:43,107` `_active.Add` | 攤銷 | 容量成長後就不會再配置 ✅ |
| LINQ | 無 | 熱路徑上沒有 LINQ ✅ |

**結論**：每秒總量約 10 KB 等級的 gen0 配置，不會造成掉幀（workstation concurrent GC 的 gen0 暫停遠小於 1 ms）。但這與 `LedFrame.cs:8`「the render loop allocates nothing on the hot path」的宣稱不一致。

**建議修法**：`MetricOverlayLayer` 把 `_bars` 存成 `MetricBar[]`；engine 改用 `PeriodicTimer`（一次配置、每 tick 重複使用），或接受現況並修正註解。

---

### B‑14 — `GifLayer` / `KbAnim.FrameAt` 的播放端問題【Nit】

- **位置**：`src/RSS_II_RGB.Core/Effects/Layers/GifLayer.cs:34`；`Core/Animation/KbAnim.cs:38-49`（`int acc` 累加）、`:77-92`（`FrameAt` 線性掃描）
- **是否在初步線索中**：否（播放端；`.kbanim` 的格式驗證屬 D）

**查證**：
1. **Grid 對應** ✅：`KbAnim` 建構子保證 `Pixels.Length == cols * rows`；`GifLayer.cs:42` 檢查 `key.Col < cols && key.Row < rows` 後才索引 `pixels[key.Row * cols + key.Col]`，不會越界。grid 比 matrix 小時，多出來的 LED 保持黑色（與文件一致）；grid 比 matrix 大時直接裁切，不會縮放（§8：沒有尺寸驗證，但不會崩潰）。
2. **共用安全** ✅：同一個 `KbAnim` 會被全域與各 zone 的多個 `GifLayer` 共用，但它在建構後就不可變（`Frame.Pixels` 是公開的 `Rgb[]`，但沒有任何人寫入），只在 engine 執行緒上讀取。
3. ⚠️ **總時長溢位**：`acc` 是 `int`，最大可能值為 65,535 frames × 65,535 ms ≈ 4.29 × 10⁹，超過 `int.MaxValue`（約 24.8 天）。惡意或損壞的 `.kbanim` 會讓 `TotalDurationMs` 變成負數 → `FrameAt` 的 `TotalDurationMs <= 0` 分支 → **永遠停在第一幀**，而且沒有任何 log。不會崩潰，所以列為 Nit；修法（`long` + 上限驗證，或 `checked` 後拒絕）屬 D。
4. ⚠️ **線性掃描**：每幀、每個 `GifLayer` 都做 O(frames) 的掃描，最多 65,535 次比較。實際約數十 µs，但可以用 `Array.BinarySearch(_frameEndMs, t)` 改成 O(log n)。
5. 時間計算 `(long)elapsed.TotalMilliseconds % TotalDurationMs` 不會溢位 ✅。

---

### B‑15 — Starlight 加權抽籤的 fallback【Nit】

- **位置**：`src/RSS_II_RGB.Core/Effects/Layers/StarlightLayer.cs:190-202`
- **是否在初步線索中**：否

`pick = NextDouble() × total`，接著逐一減去 `weights[k]`。由於浮點累加誤差，減完所有權重後 `pick` 理論上可能仍然稍大於 0，這時會落到 `chosen = keys[^1]`，而最後一個鍵的權重可能是 0（已有星星，或與星星相鄰）。結果可能是兩顆星落在同一個 LED，或彼此相鄰，違反類別註解（`:12-15`）的不變量。機率極低（約 10⁻¹⁶ 量級），`Starlight_NeverLightsAdjacentKeysSimultaneously` 測試也不會抓到。

**建議修法**：fallback 改成「最後一個權重大於 0 的鍵」。

---

### B‑16 — `Rgb` 的數值邊界依賴執行期語意【Nit】

- **位置**：`src/RSS_II_RGB.Core/Rendering/Rgb.cs:13-20`（`Lerp`）、`:23-42`（`FromHsv`）
- **是否在初步線索中**：否

- `FromHsv` 的 XML doc 寫「all components 0..1」，但沒有夾住 `s` / `v`。`v > 1` 時 `(byte)(r × 255)` 超過 255，`s > 1` 時 `p` 為負數。.NET 9+ 的飽和轉換會分別夾成 255 / 0，結果「剛好正確」；如果在舊 runtime 或其他平台上，就會 wrap‑around 成錯誤的顏色。`h = NaN / ∞` 時 `i = 0`，各通道為 NaN → 0，不會崩潰。
- `Lerp(NaN)`：`Math.Clamp(NaN, 0, 1)` 回傳 NaN（不會夾住），經飽和轉換後輸出黑色。
- `Lerp` 用截斷而不是四捨五入：在遞減方向上有最多 1 個單位的偏差，視覺上可以忽略。
- 目前所有呼叫端傳入的值都已在範圍內（`AudioReactiveLayer` 先夾住 magnitude，Starlight 的 sat 為 0.35–0.95），所以沒有實際的 bug。

**建議修法**：`FromHsv` 對 `s` / `v` 做 `Math.Clamp`，並以 `double.IsFinite` 防禦 NaN；`RgbTests` 補上 NaN 與超出範圍的案例，鎖定行為。

---

### B‑17 — 文件 / 註解漂移【Nit】

| 位置 | 寫的是 | 實際 |
| --- | --- | --- |
| `SensorLayers.cs:60-61` | 「a global overlay uses Additive so silent frames let the base show through」 | 全域 overlay 傳入的是 `BlendMode.Over`（`KeyboardController.cs:307`） |
| `SensorLayers.cs:208` | 「silent — additive black, base shows through」 | `AudioBarsLayer` 預設是 `Over`（`:177`） |
| `KeyboardController.cs:288-289`（E 的檔案） | 「Additive so silent frames are transparent」 | `Over` |
| `docs/ARCHITECTURE.md:24` | blend mode 只列出 Normal / Additive / Multiply / Max | 還有 `Over`（同一份文件 `:50` 有提到） |
| `IEffectLayer.cs:28` | 「107 pixels」 | `profile.LedCount`（見 B‑08） |
| `LedFrame.cs:8` | 「allocates nothing on the hot path」 | 少量配置（見 B‑13） |
| `docs/ARCHITECTURE.md:90-91` | 「self‑heals without a restart or log spam」 | B‑02 / B‑03 的情境下每 2 秒記一筆 Error |

---

## 3. §8 跨區塊合約（B 這一側的確認）

| 合約 | 檢查點 | 結論 |
| --- | --- | --- |
| `IKeyboardDevice` / 寫入失敗語意（A → B → E） | 寫入例外 = 裝置遺失；engine 結束 = 重連 | ✅ `WriteFrameAsync` 的一般例外會記一次 Warning 並結束迴圈（`RenderEngine.cs:91-97`），OCE 則直接結束（`:87-90`）。⚠️ 非寫入類例外（`Compose`）也會讓 engine 結束，被 E 誤判為連線失敗 → **B‑02**。⚠️ `WriteFrameAsync` 同步阻塞、沒有逾時（A‑01）時，engine 會卡在 `:84`，cancel 也無效；這部分屬 A。 |
| `KeyEvent` 經 `ConcurrentQueue`（A → B） | `KeyIndex = -1` 的處理、時間戳來源 | ✅ `RenderEngine.cs:138` 用 `(uint)ke.KeyIndex >= (uint)_heldKeys.Length` 同時過濾 −1 與越界值。✅ `KeyEvent.TimestampMs`（hook 的 `GetTickCount` 時鐘域）**沒有被使用**；hit 一律以 drain 當下的 engine `Stopwatch` 時間標記（`:151`）。這個選擇是正確的（避免混用兩個時鐘域），代價是最多 1 幀（約 31 ms）的量化誤差，視覺上可以忽略。ℹ️ engine 卡住時（A‑01）佇列會無限成長，但打字速率很低，可以忽略。⚠️ key‑up 遺失 → **B‑06**。 |
| `KeyboardProfile`（A → B、E） | `LedCount`、matrix 尺寸、key 表順序 | ✅ `LedFrame`、`_heldKeys` 都依 `profile.LedCount` 建立；`ctx.Layout` 就是 engine 的 profile。⚠️ compositor 的 scratch 大小由外部決定，三者一致只是剛好成立 → **B‑08**。ℹ️ `WaveLayer` / `AudioReactiveLayer` 用 `Layout.Cols` 當除數，假設它大於 0（`ScopeIILayout` 為 24）。 |
| `SensorSample` / `SensorState`（C → B） | schema、`NaN`、band 數量 | ✅ **NaN**：`TempIndicatorLayer`（`SensorLayers.cs:41`）與 `MetricOverlayLayer`（`MetricLayers.cs:69`）有明確處理；音訊層的 NaN 經 `Math.Clamp`（NaN 原樣傳回）→ 飽和轉換 → 黑色，不會崩潰；而且 `SensorJsonContext` 沒有開啟 `AllowNamedFloatingPointLiterals`，pipe 上本來就無法傳入 NaN / Infinity 字面值。✅ `±Infinity` 會被 `Clamp` 處理。⚠️ `values: null` → engine NRE → **B‑02**（根因 C‑09）。⚠️ band 數量 → **B‑10**。ℹ️ 值不會過期 → C‑03（B 端的 layer 無法自行判斷）。ℹ️ `SensorKind.CpuTemp` 沒有 producer，舊 zone 的 `TempIndicatorLayer(gpu:false)` 永遠是灰色 → C‑21。 |
| `.kbanim` v1（D → B） | grid 尺寸 vs matrix、版本欄位 | ✅ `GifLayer` 不會越界，也能在多個 layer 間共用；grid 尺寸不一致時會裁切或留黑，不會縮放。版本欄位由 `KbAnim.Load` 處理（D）。⚠️ 總時長溢位會凍結在第一幀 → **B‑14**。 |
| z‑band 優先序（E → B） | 與 `docs/ARCHITECTURE.md`、README 一致 | ✅ `KeyboardController.cs:246-253` 與 `ARCHITECTURE.md:37-46` 完全一致，blend 模式也一致（Brightness = Multiply，Starlight / Audio = Over，Reactive = Additive，Metrics = Normal 在最上層）。✅ `ZBrightness = 250` 的 Multiply 只會壓暗 z < 250 的 base，符合「base‑only brightness」的設計。⚠️ 排序不穩定 → **B‑12**（目前 z 都不重複，所以不會觸發）。 |

---

## 4. §9 橫切審查面向

### 4.1 CLAUDE.md 規則 1–8

| 規則 | 區塊 B 結論 |
| --- | --- |
| 1 語言 | ✅ 程式碼、註解、log 字串全部是英文；B 沒有 UI 字串。 |
| 2 Single instance | N/A |
| 3 Async everywhere | ✅ `RunAsync` 是 async，裝置 I/O 走 `WriteFrameAsync` + `ConfigureAwait(false)`；`Compose` 是純 CPU 計算，同步執行是合理的。ℹ️ 實際的 I/O 是同步阻塞的（A‑01），只是外面包了一層 async 簽章，這屬 A。 |
| 4 平台抽象 | ✅ `Core/Engine`、`Core/Effects`、`Core/Rendering` 沒有任何 P/Invoke、registry 或 OS 呼叫；只使用 BCL 的 `Stopwatch` / `Task.Delay`。 |
| 5 AOT‑safe | ✅ 沒有反射、`dynamic`、`Activator`、`Type.GetType`；lambda 都是 `static`；`(Twinkle)_rng.Next(4)` 是單純的整數轉型。 |
| 6 Logs | ✅ 只透過 `ILogSink` 輸出，不直接碰路徑。 |
| 7 Magic strings | ✅ B 沒有需要集中管理的字串（layer Id 由 E 指定）。ℹ️ magic number：`new double[64]`（B‑10）、`NoData = (40,40,40)` 在 `SensorLayers.cs:43` 與 `MetricLayers.cs:27` 重複定義、`Math.Clamp(targetFps, 1, 240)`。依規則字面意義不算違規，建議一併收進常數。 |
| 8 Vendor | N/A（本回合沒有讀取 `vendor/`）。 |

### 4.2 執行緒模型（區塊 B 的進入點）

| 執行緒 | 進入 B 的點 | 存取的狀態 | 同步機制 | 結論 |
| --- | --- | --- | --- | --- |
| UI（Avalonia） | `SetEffectLayers`（經 `Rebuild`）；在這條執行緒上**建構** layer | 寫入 `_pendingLayers` | `volatile` 寫入（release），讓 layer 的建構結果對 engine 可見 ✅ | ⚠️ lost update → **B‑01** |
| Lifecycle（thread pool） | 連線時的 `SetEffectLayers` | 同上 | 同上 | ⚠️ 與 UI 競爭寫入：B‑01（B 端）、E‑09（E 端的 torn state） |
| Hook | `EnqueueKeyEvent` | `_keyQueue` | `ConcurrentQueue` ✅ | ✅ |
| Engine（`RunAsync`） | `ApplyPendingLayers`、`DrainKeyEvents`、`Compose`、所有 `layer.Render` | `_compositor._layers`、`_hits`、`_heldKeys`、各 layer 的內部狀態（`_stars`、`_active`、`_rng`） | 單一執行緒獨佔 ✅ | ✅ compositor 只在 engine 上被修改。ℹ️ `RenderEngine.Compositor` / `Compositor.Layers` 公開了可變物件，從其他執行緒呼叫 `Add` / `Remove` 就會破壞這個保證（目前沒有人這樣做；建議改成 internal，或在文件中註明）。ℹ️ `FramesRendered` 是非 atomic 的 `long`，目前沒有跨執行緒的讀者。 |
| Pipe pump（C） | — | `SensorState`（engine 端讀取） | `SensorState._gate` 鎖 ✅ | ⚠️ null 陣列 → B‑02 / C‑09 |
| NAudio / COM | 不會進入 B | — | — | — |

**共用物件盤點**：`KbAnim`（建構後不可變 ✅）、門檻 `double[]`（每次 `Apply` 都新建 ✅）、`AudioBarRows` / `MetricLayouts` 的 `int[]`（每次 `Rebuild` 都新建 ✅）、zone 的 `KeyIndices`（已複製進 `KeyMask` ✅）、`SensorState`（有鎖 ✅）。**沒有發現 layer 物件同時被 UI 與 engine 執行緒存取**（審查重點 #1 的後半段）：layer 交給 engine 之後，E 不再保留任何參考。

### 4.3 例外處理

區塊 B 的檔案中**沒有裸 `catch { }`**。

| 位置 | 類型 | 判定 |
| --- | --- | --- |
| `RenderEngine.cs:87-90` `catch (OperationCanceledException) { break; }` | 刻意 | ✅ 正常關機路徑。ℹ️ 如果 `ct` 沒有取消，OCE 卻來自 device 內部，迴圈也會**靜默**結束（不記 log），E 會當成遺失。目前 `Win32KeyboardDevice` 不會這樣拋，屬於可接受的情況。 |
| `RenderEngine.cs:91-98` `catch (Exception ex)` | 刻意，有記 log | ✅ 符合「寫入失敗 = 裝置遺失」的合約。 |
| `RenderEngine.cs:107-110` | 刻意 | ✅ |
| `Compose` / `Render` | **完全沒有保護** | ⚠️ B‑02 |

### 4.4 `IAsyncDisposable` 擁有權

| 物件 | 建立者 | 宣稱擁有者 | 實際 dispose 者 | 結論 |
| --- | --- | --- | --- | --- |
| `IKeyboardDevice` | `Win32KeyboardDeviceFactory`（E 呼叫） | `RenderEngine`（`:161`）**與** `KeyboardController` | 只有 `KeyboardController.TeardownConnectionAsync` | ⚠️ 擁有權有歧義 → **B‑07**；沒有實際的重複 dispose |
| `RenderEngine` | `KeyboardController` | — | 沒有人 | 實作了 `IAsyncDisposable` 卻沒人呼叫（B‑07） |
| `Compositor` / layers / `LedFrame` | E / engine | — | 不需要 | ✅ 沒有 unmanaged 資源 |

### 4.5 不受信任輸入

| 來源 | 進入 B 的路徑 | 結論 |
| --- | --- | --- |
| `settings.json` → zone `KeyIndices` | `KeyMask.FromIndices` | ⚠️ **B‑03** |
| `settings.json` → 門檻 / 亮度 / 倍率 | `MetricOverlayLayer` / `SolidLayer` / `AudioBarsLayer` | ✅ 亮度在 E 端夾住（`KeyboardController.cs:274`）；倍率經 `Math.Clamp` 處理（`SensorLayers.cs:218`）；門檻目前由 E 端重建成長度 3 的陣列（B‑09 是潛在問題） |
| named pipe → `SensorState` | 音訊層 / 溫度層 / metric 層 | ✅ NaN / Inf 已確認安全；⚠️ null → B‑02；band 數量 → B‑10 |
| `.kbanim` → `KbAnim` | `GifLayer` / `FrameAt` | ✅ 不會越界；⚠️ 時長溢位 → B‑14 |

### 4.6 測試缺口與補測建議（不需更動架構）

既有測試涵蓋：5 種 blend 的單點運算、compositor 的 mask / z‑order / IsComplete、各基礎層的代表性輸出、Starlight 的三個不變量、AudioBars 的 5 個情境、Rgb 的基本運算、GifLayer 的 grid 對應與換幀。

| 缺口 | 建議的測試（全部是 Core，可直接測） |
| --- | --- |
| **`RenderEngine` 完全沒有測試** | 用 fake `IKeyboardDevice`（記錄 frame、可設定在第 N 次寫入時拋例外）驗證：(1) 寫入例外 → `RunAsync` 正常結束；(2) cancel → 結束；(3) `SetEffectLayers` 會在下一幀生效，並發寫入時最後一次一定生效（B‑01）；(4) auto‑repeat 過濾（down、down、up、down → 2 個 hit）；(5) `KeyIndex = -1` 或越界值會被忽略；(6) layer 拋例外時 engine 不會結束（B‑02 修正後） |
| Compositor 邊界 | 相同 ZOrder 的順序（B‑12）、frame 與 scratch 長度不一致（B‑08）、`Over` 的近黑像素（B‑05）、faulty layer 隔離（B‑02） |
| `KeyMask.FromIndices` | 空集合、負數、`int.MaxValue`、超過 `LedCount`（B‑03） |
| `MetricOverlayLayer` | 沒有任何測試：NaN → NoData、門檻分桶 1–4、cell 數小於 lit、門檻陣列太短（B‑09） |
| `TempIndicatorLayer` / `AudioReactiveLayer` / `AudioVolumeLayer` | 沒有任何測試：NaN、n = 0、n 大於緩衝區、sensitivity 為 0 |
| 有狀態層的狀態移轉 | B‑04 修正後再補 |
| `Rgb.FromHsv` | NaN、`v > 1`、`s > 1`（B‑16） |
| `KbAnim.FrameAt` | 總時長接近 / 超過 `int.MaxValue`、單幀 delay = 0、大量幀的二分搜尋（B‑14） |

> 註：`RenderEngine` 直接使用 `Stopwatch` 與 `Task.Delay`，所以需要時間的測試（例如 B‑06 的逾時）比較難寫。建議讓建構子接受一個可選的 `TimeProvider`（.NET 8+ BCL 內建，AOT‑safe），這是讓 engine 可以測試的最小改動。

---

## 5. 審查重點逐項結論

| # | 審查重點 | 結論 |
| --- | --- | --- |
| 1 | `volatile _pendingLayers` 的 swap 語意；layer 是否被 UI 與 engine 同時存取 | ⚠️ swap 不是原子操作 → **B‑01**。✅ layer 物件交接後只被 engine 存取，共用的 `KbAnim` / `SensorState` / 陣列都是安全的（§4.2）。 |
| 2 | Blend 數學正確性與飽和；Over 黑色透明一致性 | ✅ Additive 用 `int` 計算後 `Math.Min(255)`；Multiply `a*b/255` 在 255 時精確（只有截斷的微小偏暗，可忽略）；Max 正確；Normal 依約定由 layer 填滿 mask。✅ 「黑色 = 透明」在所有使用 `Over` 的層一致。⚠️ 二元判斷造成淡入淡出的暗閃，註解漂移 → **B‑05**。 |
| 3 | 熱路徑配置 | ✅ 沒有 LINQ、沒有 closure，核心迴圈沒有配置。ℹ️ 少量每幀配置 → **B‑13**（不影響幀率）。 |
| 4 | 長時間運行的時間精度 / 溢位 | ✅ 見 §6 排除說明 #2。只有 `KbAnim` 的 `int` 時長累加有溢位（B‑14），這是格式資料問題，與運行天數無關。 |
| 5 | `_heldKeys` 在 key‑up 遺失時卡住 | ⚠️ 會卡住，但只吞掉一次按壓就會自我修復 → **B‑06**。 |
| 6 | mask 長度、KbAnim grid、感測 NaN 邊界 | ✅ mask 比 frame 短或長都安全；✅ KbAnim grid 不會越界；✅ NaN 安全。⚠️ `FromIndices` 沒有上限 → **B‑03**；⚠️ 尺寸不變量沒有被檢查 → **B‑08**；⚠️ `MetricOverlayLayer` 沒有檢查 → **B‑09**。 |
| 7 | Rebuild 重置有狀態層、閃爍 | ⚠️ Starlight 與 Reactive 會重置 → **B‑04**；✅ Breathing / Rainbow / Wave / Gif 不受影響（並更正 E‑22 關於 Gif 的敘述）。 |

---

## 6. 初步線索查證與排除說明

### 線索 1：「`RenderEngine.DisposeAsync` 會 dispose 外部傳入的 device，與 `KeyboardController.TeardownConnectionAsync` 的 dispose 責任重疊」

**部分成立 → 列為 B‑07（Low）**。
- **成立的部分**：擁有權在設計上確實重疊、有歧義（`RenderEngine.cs:161` vs `KeyboardController.cs:208-212`）。
- **不成立的部分（排除）**：目前**不會發生實際的重複 dispose**。全專案沒有任何地方呼叫 `RenderEngine.DisposeAsync`（E 只是把 `_engine = null`）；就算重複呼叫，`Win32KeyboardDevice.DisposeAsync`（`:283-287`）也只是冪等的 `SafeHandle.Dispose()`。dispose 順序也是正確的：E 先 cancel 並 await engine task（`KeyboardController.cs:191-196`），才 dispose device（`:208-212`），所以不會有「engine 還在寫入時 device 已被關閉」的競態。

### 線索 2：「`Task.Delay` 受 Windows timer 解析度（~15.6 ms）限制，README 已記錄實際 ~32 FPS — 確認沒有累積漂移」

**查證無誤 → 排除（不構成 finding）**。理由：
1. **動畫時間不會漂移**：所有 layer 都從 `ctx.Elapsed = clock.Elapsed`（`RenderEngine.cs:72`，單一 `Stopwatch` 的絕對時間）計算相位，包括 `BreathingLayer.cs:53`、`RainbowLayer:82`、`WaveLayer:115`、`GifLayer`→`FrameAt`、Reactive 的 age 與 Starlight 的 `now`。幀與幀之間的排程誤差只會改變「取樣點」，不會累積到動畫時間上。唯一使用 `Delta` 的是 Starlight 的生星冷卻（`StarlightLayer.cs:91,103`），而且已經用 `MaxStep = 0.1 s` 夾住。
2. **排程本身也不會累積**：每一幀都以 `period - spent` 重新計算（`:100-105`），是相對延遲，沒有「追趕」的邏輯，所以誤差不會跨幀累加。結果只是穩定地低於目標 FPS：period = 25 ms（`DefaultTargetFps = 40`），扣掉寫入時間約 3–5 ms 後 `Task.Delay(約 20 ms)`，被 15.625 ms 的 timer 進位成約 31.25 ms，所以約 29–32 FPS，與 README.md:124-125 一致。
3. ℹ️ 補充（不列 finding）：如果其他程序（瀏覽器、遊戲）呼叫 `timeBeginPeriod(1)` 提高系統 timer 解析度，本程式的 FPS 會跟著跳到接近 40。這是「FPS 隨外部狀態變動」，不是漂移，對效果的時間正確性沒有影響。如果想要穩定的幀率，可以考慮 `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)`，但必須依規則 4 放到 `Windows` 專案、透過 Core 介面注入，成本與效益要另外評估。

### 審查重點中查證後排除的疑點

| 疑點 | 排除理由 |
| --- | --- |
| 長時間運行的 `int` 毫秒溢位（重點 #4） | B 的熱路徑上沒有 `int` 毫秒。`TimeSpan` 以 `long` tick 計算（約 29,000 年才溢位）；所有 layer 都用 `double TotalSeconds`：運行 30 天（約 2.6 × 10⁶ s）時 double 的精度約 5 × 10⁻¹⁰ s，`Math.Sin` 的大引數 range reduction 在 .NET 上是精確的；`KbAnim.FrameAt` 先轉成 `long` 再取模。沒有使用 `float` 存時間（`float` 在約 10 天後的 ulp 會超過 1 幀，那才會是問題）。 |
| 系統睡眠 / 恢復造成的時間跳躍（重點 #4） | 不管 QPC 在睡眠期間是否繼續前進，layer 都只使用 `Elapsed` 的差值或取模，大幅跳躍只會讓過期的 Reactive / Starlight 項目被正常剔除；`Delta` 已被 Starlight 夾住。恢復後裝置通常會重新列舉 → 寫入失敗 → engine 重建 → 時鐘歸零，這是預期行為。 |
| 感測值 `NaN` 會讓 layer 崩潰或顯示錯誤（重點 #6） | 見 §3 `SensorSample` 列：明確處理或經飽和轉換變成黑色；而且 pipe 的 JSON 根本無法傳入 NaN / Infinity 字面值。 |
| Breathing 相位因 Rebuild 重置（重點 #7） | 相位由 engine 時鐘決定，與 layer 實例無關（見 B‑04 的表格）。 |
| Mask 長度與 `LedCount` 不一致（重點 #6） | `KeyMask.Contains` 對越界 index 回傳 false，所以 mask 比 frame 長或短都安全。真正的風險在 scratch / frame / profile 三者之間（B‑08）與 `FromIndices` 的配置大小（B‑03），已另列 finding。 |
| 熱路徑 GC 壓力造成掉幀（重點 #3） | 每秒約 10 KB 的 gen0 配置，遠低於會影響 32 FPS 的程度（B‑13 只列 Nit，修正的是文件宣稱）。 |
| E‑22「`GifLayer`（動畫從頭播放）」 | **更正**：`GifLayer` 每幀用 `_anim.FrameAt(ctx.Elapsed)` 取 frame，而 `Elapsed` 是 engine 的時鐘，與 layer 實例無關，所以 Rebuild 後會接著原本的位置繼續播放。只有 engine 重建（重新連線）時才會從頭播放。 |
