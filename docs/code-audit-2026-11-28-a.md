# Code Audit — 區塊 A：裝置通訊與鍵盤輸入

> 依據：[`docs/code-audit-2026-11-28-plan.md`](code-audit-2026-11-28-plan.md) §2、§8、§9、§10。
> 基準：`dev` 分支 HEAD **`a838070`**（所有行號以此為準）。
> 方法：**純靜態審查**。本回合未修改任何程式碼、未派發 subagent。`vendor/` 只唯讀對照 `vendor/openrgb` 的 TUF 鍵盤協定與佈局表（計畫書允許區塊 A 這樣做），沒有審查 vendor 程式碼本身。
> 審查日期：2026-11-28。
>
> ⚠️ **硬體聲明**：本報告所有涉及鍵盤裝置 / HID I/O / 鍵盤 hook 行為的 finding 都是**僅靜態推論，尚未在實機（Scope II RX、fw 01.00.13）重現驗證**。各條目會再個別標註。

## 0. 範圍與限制

**已逐檔審查（區塊 A 檔案範圍）**

| 層 | 檔案 |
| --- | --- |
| Core 介面 / 資料 | `Core/Device/IKeyboardDevice.cs`、`Core/Device/DirectProtocol.cs`、`Core/Layout/KeyboardProfile.cs`、`Core/Layout/ScopeIILayout.cs`、`Core/Input/IKeyboardHook.cs`、`Core/Input/KeyEvent.cs`、`Core/Input/ScancodeMap.cs`、`Core/Input/ScancodeResolver.cs`、`Core/CoreConstants.cs`（協定 / 幾何常數部分） |
| Win32 實作 | `Windows/Win32KeyboardDevice.cs`、`Windows/Win32KeyboardHook.cs`、`Windows/Interop/NativeMethods.cs`、`Windows/Interop/NativeMethods.Hook.cs`、`Windows/WindowsConstants.cs` |
| POC（參考用） | `tools/ScopeIIProbe/Program.cs`、`tools/ScopeIIProbe/ScopeIIProbe.csproj` |
| 測試 | `tests/RSS_II_RGB.Core.Tests/DirectProtocolTests.cs`、`ScancodeMapTests.cs`、`ScopeIILayoutTests.cs` |

**為確認跨區塊合約而唯讀參照（不在本區塊下結論）**：`App/KeyboardController.cs`（消費 A 的 device / hook）、`Core/Engine/RenderEngine.cs`（`WriteFrameAsync` 失敗語意、`KeyEvent` 消化）、`Core/Effects/Layers/ReactiveLayers.cs`（`KeyHit` 的使用）、`App/ZoneEditorViewModel.cs`（`Profile` 的使用）、`docs/ARCHITECTURE.md`、`README.md`、`docs/code-audit-2026-11-28-e.md`（避免和區塊 E 重複，重疊處會互相標註）。

**唯讀對照的 vendor 檔案（只看協定格式）**：
- `vendor/openrgb/Controllers/AsusAuraUSBController/AsusAuraTUFKeyboardController/AsusAuraTUFKeyboardController.cpp`（`GetVersion` 78‑153、`GetLayout` 155‑190、`SaveMode` 213‑225、`UpdateLeds` 277‑311、`AwaitResponse` / `ClearResponses` 718‑733）
- `.../AsusAuraTUFKeyboardLayouts.h`（`AsusROGStrixScopeIILayouts` 1117‑1400，含 UK/ISO 與 US/ANSI 兩組表）
- `.../RGBController_AsusAuraTUFKeyboard.cpp`（依 layout id 選表的邏輯 494‑506）

**分工邊界**：`MainViewModel` 的 GIF 部分（`ImportGifAsync` / `LoadGifAnimation`）歸 D（格式）與 E（狀態 / 執行緒）；`GifLayer` 的渲染歸 B、格式假設歸 D。**這兩者都不在區塊 A 的範圍內**，本報告沒有審查，也不下結論。區塊 A 與 GIF 管線唯一的交集是 `CoreConstants.MatrixRows/MatrixCols`（24×6 grid），只在 §3 的 `KeyboardProfile` 合約裡提到。

**限制**：
- 無法在本環境驅動實機，所有 HID 時序、韌體回應格式、hook 被 OS 移除等行為都依 Win32 文件與 vendor 原始碼推論。
- scan code 的結論（A‑02）依據 Microsoft「Keystroke Message Flags / Extended‑Key Flag」文件，以及 `WH_KEYBOARD_LL` 回報 Pause / NumLock 的已知行為推論，需實機按鍵確認（§7 有驗證步驟）。

---

## 1. Finding 總覽

| ID | 嚴重度 | 標題 | 位置 | 在初步線索中 |
| --- | --- | --- | --- | --- |
| A‑01 | **Medium** | HID I/O 是同步、非 overlapped、沒有逾時：裝置不回應時 lifecycle / engine 執行緒會永久卡住，而且無法從外部取消 | `Win32KeyboardDevice.cs:30-34,246-281,289-307` | **是** |
| A‑02 | **Medium** | NumLock / Pause 的 scan code 對應錯誤：按 Pause 會亮 NumLock，按 NumLock 不會亮，Pause 永遠不會反應 | `ScancodeResolver.cs:14-16,127` | 否（審查重點 #7） |
| A‑03 | **Medium** | `WH_KEYBOARD_LL` hook 逾時後會被 Windows 靜默移除，程式無法偵測也不會重裝；`IsInstalled` 會繼續回報 true | `Win32KeyboardHook.cs:34,72-104` | 否 |
| A‑04 | **Medium** | 讀到的 layout id 完全沒用：ISO 版 Scope II 會被套用 ANSI profile（兩顆鍵永遠不亮），PID→profile 寫死 | `Win32KeyboardDevice.cs:42-43,267-278`、`KeyboardController.cs:139-141` | **是** |
| A‑05 | Low | `SetWindowsHookExW` 失敗時 `StartAsync` 仍然成功返回，也沒有保留錯誤碼；呼叫端不檢查 | `Win32KeyboardHook.cs:36-48,76-85`、`KeyboardController.cs:144-146` | **是**（與 E‑18 重疊） |
| A‑06 | Low | `[UnmanagedCallersOnly] HookProc` 完全沒有例外防護，任何 subscriber 拋例外都會讓程序直接 FailFast（潛在問題） | `Win32KeyboardHook.cs:96-123` | 否（審查重點 #4） |
| A‑07 | Low | Hook 執行緒生命週期：`_installed` 從不 Reset、取消路徑有競態會洩漏執行緒和全域 hook、`PostThreadMessageW` 的回傳值被忽略；洩漏時 static `_instance` 會讓事件重複派送 | `Win32KeyboardHook.cs:16,36-64,74-80` | **部分**（static `_instance`） |
| A‑08 | Low | `HidD_*` 回傳的是 1‑byte `BOOLEAN`，卻以 4‑byte `UnmanagedType.Bool` marshal | `NativeMethods.cs:81-98` | 否（審查重點 #1） |
| A‑09 | Low | `ReadInfoAsync` 不驗證回應是不是對應的命令，也不檢查讀到的長度 | `Win32KeyboardDevice.cs:255-278,298-307` | 否（審查重點 #3） |
| A‑10 | Low | 裝置找得到但開不起來（被 Armoury Crate 獨佔）時沒有任何診斷，UI 只會一直「搜尋中」 | `Win32KeyboardDevice.cs:24-40,98-139` | 否 |
| A‑11 | Low | Hook 不過濾 injected 事件，而且即使 Reactive 關閉也常駐一個全域 hook | `Win32KeyboardHook.cs:106-123`、`KeyboardController.cs:144-146` | 否 |
| A‑12 | Low | 規則 3：device / hook 的 async API 其實是同步阻塞（`Wait`、`Join(2000)`、`Task.FromResult` 包同步 I/O） | `Win32KeyboardDevice.cs:20-44,196-281`、`Win32KeyboardHook.cs:46,57` | 否 |
| A‑13 | Low | 規則 7：`WindowsConstants` 定義的 DLL 名稱與 VID/PID 常數沒人用，`NativeMethods` 重複寫字面值；VID/PID 有兩個來源 | `WindowsConstants.cs:4,10-13,19-21,27,30`、`NativeMethods.cs:56-108`、`NativeMethods.Hook.cs:30-51` | 否 |
| A‑14 | Nit | `KeyboardProfile` 建構子沒有驗證（重複 KeyId、`Index` 與位置不符、Row/Col 越界、空表） | `KeyboardProfile.cs:18-32`、`ScopeIILayout.cs:7` | 否 |
| A‑15 | Nit | 沒有被使用的 API：`ApplyHardwareEffectAsync` / `SaveToFlashAsync` / `IsOpen` / `HidD_GetAttributes`；之後接上時缺少與 frame 串流的序列化 | `Win32KeyboardDevice.cs:192,208-244`、`NativeMethods.cs:38-45,81-83` | 否 |
| A‑16 | Nit | Scope II 專屬常數（`LedCount`、`PacketsPerFrame`）和 profile 推導值並存，兩個來源可能漂移 | `CoreConstants.cs:9-18`、`DirectProtocol.cs:19-24` | 否 |
| A‑17 | Nit | `KeyEvent.KeyId` 對沒有 LED 的鍵填 0，和 ESCAPE 的 key id 相同；`TimestampMs` 沒人用 | `Win32KeyboardHook.cs:120-122`、`KeyEvent.cs:8` | 否 |
| A‑18 | Nit | 與 vendor 的時序不同：Direct 串流不消費 ack、不檢查實際寫入位元組數（目前實機可用，僅記錄差異） | `Win32KeyboardDevice.cs:196-206,289-296` | 否（審查重點 #2） |

統計：Critical 0、High 0、Medium 4、Low 9、Nit 5（共 18 項）。

---

## 2. Finding 詳述

### A‑01 · Medium · HID I/O 同步、非 overlapped、沒有逾時

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:30-34`（`CreateFileW(..., flagsAndAttributes: 0, ...)`，沒有 `FILE_FLAG_OVERLAPPED`）、`:246-281`（`ReadInfoAsync`）、`:289-296`（`WriteReport`）、`:298-307`（`ReadReport`）；連帶影響 `App/KeyboardController.cs:139,158,416-418`。
- **是否已在初步線索中**：**是**（查證屬實，並補充了兩個線索沒提到的面向：無法從外部解除阻塞、以及關機鏈）。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證。

**觸發情境**
1. **`ReadInfoAsync` 永久阻塞**：`HidD_FlushQueue` → `WriteReport(12 00)` → `ReadReport` 是同步的 `ReadFile`。HID 的 `ReadFile` 會一直等到下一份 input report 才返回。只要韌體不回應（bootloader / 韌體更新模式、PID 相符但韌體版本不回 0x12 query、或 vendor collection 剛好沒有送 report），lifecycle 執行緒就會永遠卡在 `KeyboardController.cs:139`。`ct` 只在 `:248` 檢查一次。
   - 對照：POC 用 `hid_read_timeout(..., 300)`（`tools/ScopeIIProbe/Program.cs:343,357`），vendor 雖然用阻塞的 `hid_read`（`AsusAuraTUFKeyboardController.cpp:94,170`），但它只在偵測時執行一次。產品改寫時把 POC 的 300 ms 逾時拿掉了。
2. **`WriteFrameAsync` 永久阻塞**：同步的 `WriteFile` 會等到裝置接受 interrupt OUT 傳輸（或 control SET_REPORT）才返回。拔線時 pending I/O 會以 `ERROR_DEVICE_NOT_CONNECTED` 失敗，這個情況沒問題；但「裝置還在、只是不收資料」時（韌體當機、端點持續 NAK），engine 執行緒會卡在 `RenderEngine.cs:84`，`RunAsync` 不會結束，所以也不會觸發「engine 結束 = 裝置遺失 → 重連」的合約（§8）。
3. **無法從外部解除阻塞**：
   - `ct` 只在進入方法時檢查。
   - `TeardownConnectionAsync` 呼叫 `_device.DisposeAsync()` → `SafeFileHandle.Dispose()` 也**救不了**：`[LibraryImport]` 對 `SafeHandle` 參數在呼叫期間會 `DangerousAddRef`，`CloseHandle` 會延到 native 呼叫返回後才真的執行。
   - 何況 teardown 本身排在 `await _engineTask`（`KeyboardController.cs:158,192-194`）後面，根本不會執行到。
   - 補充：同步 handle 上的 I/O 由 I/O manager 依 file object 序列化，所以未來如果想從另一條執行緒在同一個 handle 上讀寫，也會被卡住的那個呼叫擋住。
4. **後果**：UI 永遠顯示「已連線」（`_connected` 不會被清掉）、不會重連，拔插也無效，只能重啟程式。關機時 `KeyboardController.DisposeAsync` 會無限 `await _lifecycleTask`（`:416-418`）。最終程序會不會掛住，取決於區塊 E 的關機流程（E‑02 指出 `async void` 沒有被等待，所以程序可能直接結束、殺掉背景執行緒）。

**根因**：直接把 hidapi POC 移植成同步 Win32 呼叫，卻沒把 `hid_read_timeout` 的逾時語意一起搬過來；介面回傳 `Task` 但實作是同步完成（另見 A‑12）。

**建議修法**（本階段不改碼）
- 以 `FILE_FLAG_OVERLAPPED`（`0x40000000`）開啟 handle，改用 `RandomAccess.ReadAsync/WriteAsync(handle, buffer, 0, ct)` 或 `new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true)`。.NET 對非 seekable handle 的支援需要確認；如果不支援，就自己寫 `NativeOverlapped` + `ThreadPoolBoundHandle`。取消時呼叫 `CancelIoEx`。
- Query 套用 POC 的 300 ms 逾時（`.WaitAsync(TimeSpan, ct)`），逾時就視為「沒有回應」（`version = "unknown"`），不要讓整個連線卡住。
- Frame write 給一個寬鬆的逾時（例如 500 ms–1 s），逾時就拋出 `TimeoutException`，讓 engine 依既有合約視為裝置遺失、進入重連。
- 區塊 E 那邊要讓 engine CTS 連結 lifecycle token（E‑08），關機才能真的取消。

---

### A‑02 · Medium · NumLock / Pause 的 scan code 對應錯誤

- **位置**：`src/RSS_II_RGB.Core/Input/ScancodeResolver.cs:127`（`new(0x45, false, 0x99) // Num Lock`）、`:14-16`（文件註解說 Pause 沒有 scan code）、測試 `tests/.../ScancodeMapTests.cs:62-63`（註解把同樣的錯誤假設寫成測試）。
- **是否已在初步線索中**：否（屬於審查重點 #7「Pause/PrtSc 等特殊鍵」）。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證。

**觸發情境**：開啟 Reactive，按 NumLock 或 Pause。

**根因**
- 依 Microsoft「Keystroke Message Flags」文件，**NUM LOCK 屬於 extended key**。在 `WH_KEYBOARD_LL` 中，NumLock 回報 `scanCode = 0x45` 且 `flags` 帶 `LLKHF_EXTENDED`。
- **Pause** 的實體序列是 `E1 1D 45`，在 LL hook 中回報 `scanCode = 0x45`、**不帶** extended。AutoHotkey 的命名也是同一個慣例：NumLock = `SC145`、Pause = `SC045`。
- 現在的表把 `(0x45, non‑ext)` 對應到 NumLock（0x99），而且沒有任何 Pause（0x90）的條目，所以：
  - 按 **Pause** → 亮的是 **NumLock** 的 LED（亮錯鍵）。
  - 按 **NumLock** → `(0x45, ext)` 不在 extended 表裡 → `-1` → 不反應。
  - **PAUSE_BREAK**（key id 0x90，`ScopeIILayout.cs:112`）永遠不會反應。
- 文件註解（`:14`）與測試註解（`ScancodeMapTests.cs:62-63`）都寫「Pause 沒有 scan code」，這個前提本身就不對。

**建議修法**
- 改成 `new(0x45, true, 0x99) // Num Lock (extended in LL hook)`，再新增 `new(0x45, false, 0x90) // Pause`。
- Ctrl+Pause（Break）回報的是 `(0x46, ext)`，可以選擇性對應到 0x90；不對應也只是不反應，影響不大。
- 修正 `:14-16` 的文件註解；在 `ScancodeMapTests` 加上 NumLock / Pause 的 `InlineData`，再加一個「profile 中無法被任何 scan code 觸及的鍵 = {RIGHT_FUNCTION、Logo、SPACE 0x2D、SPACE 0x3D}」的白名單測試（見 §4.6）。修正後現有的 `NoTwoScanCodesMapToTheSameKey` 仍然會通過。
- 修完一定要在實機上逐一按 NumLock / Pause / PrtSc / Numpad Enter / 右 Shift 驗證（§7）。

---

### A‑03 · Medium · LL hook 被 Windows 靜默移除後無法偵測、不會重裝

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardHook.cs:34`（`IsInstalled => _hook != 0`）、`:72-94`（安裝一次後就只 pump 訊息）、`:96-104`（`HookProc`）。
- **是否已在初步線索中**：否。
- **硬體**：屬於 OS 行為，與鍵盤型號無關；僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證。

**觸發情境**
- `LowLevelKeyboardProc` 文件寫明：hook procedure 超過 `LowLevelHooksTimeout`（Windows 10 1709 之後上限 1000 ms）時，系統會跳過它；「**on Windows 7 and later, the hook is silently removed without being called. There is no way for the application to know whether the hook is removed.**」
- 會讓這個 AOT 程序的 hook 執行緒延遲回應的情況包括：
  - 系統高負載。這把鍵盤的目標族群正是遊戲玩家，全螢幕遊戲把 CPU 吃滿是常態。
  - 程序被暫停（除錯器、效能 profiler）。
  - GC suspension：reverse P/Invoke 要等 GC 結束才能進入 managed code。
  - 睡眠 / 喚醒過程中的排程延遲。
- 被移除之後，Reactive（KeypressFade / Ripple）就**永久靜默失效**，直到下次 USB 拔插觸發重連，或重啟程式為止；`IsInstalled` 仍然回報 true。

**根因**：hook 只在連線時安裝一次，沒有健康檢查。

**建議修法**（擇一或並用）
- **改用 Raw Input**：在 hook 執行緒建立 message‑only window，以 `RegisterRawInputDevices(RIDEV_INPUTSINK)` 接收 `WM_INPUT`。Raw Input 沒有逾時移除機制、不會增加整個系統的輸入延遲，而且帶有 `hDevice`，可以只接受 Scope II 本身的按鍵（也一併解決 README 記載的「任何鍵盤都會觸發」以及 A‑11 的 injected 問題）。
- **watchdog 重裝**：用 `GetLastInputInfo` 比對。如果系統輸入時間戳持續前進，hook 卻超過 N 秒沒收到任何事件，就在 hook 執行緒上 `UnhookWindowsHookEx` + 重新 `SetWindowsHookExW`。另外在 `WM_POWERBROADCAST`（resume）或 session unlock 時也主動重裝。
- hook proc 本身要維持極短（目前只有 enqueue，已經符合）；不要在 hook 執行緒做任何 I/O / log（另見 A‑06）。

---

### A‑04 · Medium · Layout id 讀了不用：ISO 版會被套用 ANSI profile；PID→profile 寫死

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:42-43`（兩個 PID 一律 `ScopeIILayout.Profile`）、`:267-278`（讀出 layout id）、`App/KeyboardController.cs:139-141`（只存到 `LayoutId` 給 UI 顯示）、`WindowsConstants.cs:30`。
- **是否已在初步線索中**：**是**（線索只寫到「PID→profile 寫死」；查證後發現實際影響是 ISO 變體會被錯誤驅動）。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證；作者的 US/ANSI 實機**不受影響**。

**觸發情境**：使用者的 Scope II RX / NX 是 ISO 配列（UK / DE / FR / 北歐等），PID 相同。

**根因**
- vendor 依 `GetLayout()` 的 `layout % 100` 選表；找不到時以 `layout / 100 == 2` 決定 UK(ISO) 或 US(ANSI)（`RGBController_AsusAuraTUFKeyboard.cpp:494-506`）。
- vendor 的 `AsusROGStrixScopeIILayouts` 同時有 UK/ISO（108 LEDs，`AsusAuraTUFKeyboardLayouts.h:1120-1259`）和 US/ANSI（107 LEDs，`:1261-`）兩組表。
- 本專案在 factory 建構 device 時就固定用 ANSI profile（`:43`），之後才讀 layout id，讀到也沒拿來用。
- 結果是：ISO 鍵盤上的 **ISO `\`（key id 0x0C，`Layouts.h:1135`）** 和 **`#`/POUND（0x6B，`:1212`）** 兩顆鍵**在任何效果下都不亮**；送出的 0x7A（ANSI `\`）在 ISO 上沒有對應的 LED。Reactive 那邊，scan `0x56`（ISO `\`）沒有對應，scan `0x2B` 對到不存在的 0x7A，所以也看不到反應。
- 程式也沒有任何警告，使用者無從得知原因。README 只寫「RX verified (ANSI/US)」，沒有寫 ISO 不支援。

**建議修法**
- **最低限度**：`LayoutId % 100 != 17`（`ASUS_TUF_K7_LAYOUT_US`）時記一筆 Warning 並在 UI 標示「未支援的配列」；README 註明只支援 ANSI。
- **完整修法**：
  1. 調整流程為「開啟 handle → 讀 info → 依 layout id 選 profile → 建構 device」。`Profile` 目前在建構子固定，需要改成由 factory 在讀完 info 之後決定。
  2. 新增 `ScopeIIIsoLayout`（從 vendor UK 表生成，與現有 ANSI 表一樣 baked 成 C#，規則 8）。
  3. `ScancodeResolver` 依 profile 補 ISO 條目（`0x56 → 0x0C`、`0x2B → 0x6B`）。
- 注意 zone 是以 LED index 持久化（E‑26），profile 一變，舊設定的 index 就會錯位；需要改成以 KeyId 持久化，或依 profile 分開存。

---

### A‑05 · Low · Hook 安裝失敗時 `StartAsync` 仍然成功返回

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardHook.cs:36-48`、`:76-85`；呼叫端 `App/KeyboardController.cs:144-146`。
- **是否已在初步線索中**：**是**（查證屬實；區塊 E 的 E‑18 從呼叫端角度已列出，這裡只補 A 側的修法）。
- **硬體**：與鍵盤無關（OS API）；僅靜態推論，未實測。

**觸發情境**：`SetWindowsHookExW` 回傳 0。例如防毒 / 反作弊軟體阻擋全域 hook、桌面切換到 secure desktop、或 session 資源用盡。

**根因**
- `MessageLoop` 在 `_hook == 0` 時直接 `return`（`:82-85`），`_installed.Set()` 照樣執行，`StartAsync` 回傳 `Task.CompletedTask`。
- `GetLastWin32Error()` 沒有被讀取（`SetLastError = true` 有宣告，`NativeMethods.Hook.cs:30`，但值沒人讀）。
- `IsInstalled` 不在 `IKeyboardHook` 介面上，呼叫端也不檢查。
- 結果是 Reactive 靜默失效，log 也沒有任何紀錄。

**建議修法**
- 在 hook 執行緒捕捉 `Marshal.GetLastWin32Error()`。`StartAsync` 改用 `TaskCompletionSource`，安裝失敗就以 `Win32Exception` fault，讓 lifecycle 記一筆 Warning（不要讓整個連線失敗，鍵盤仍然可以亮）。
- 或把 `bool IsInstalled` 提升到 `IKeyboardHook` 介面，由呼叫端記錄 / 顯示。

---

### A‑06 · Low · `HookProc` 沒有例外防護（潛在問題）

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardHook.cs:96-104`（`HookProc`）、`:106-123`（`Dispatch` → `KeyChanged?.Invoke`）。
- **是否已在初步線索中**：否（審查重點 #4）。
- **硬體**：與鍵盤無關；僅靜態推論。

**觸發情境**：任何例外從 `[UnmanagedCallersOnly]` 方法逃出時，runtime 會直接 FailFast，程序消失，也不會走 `AppDomain.UnhandledException`。

**現況查證**
- 目前的呼叫鏈是 `Dispatch` → `KeyChanged` → `KeyboardController.OnKey` → `RenderEngine.EnqueueKeyEvent` → `ConcurrentQueue.Enqueue`。
- `Marshal.ReadInt32` 讀的是 OS 保證有效的指標；`_profile.ByIndex(index)` 的 `index` 來自 resolver，一定在範圍內。
- 所以**目前沒有實際可觸發的路徑**，只剩 OOM。

**根因 / 風險**
- `KeyChanged` 是 public event，任何未來加上的 subscriber（例如 UI 的按鍵預覽、統計、log）只要拋出例外，就會讓整個程序崩潰。
- 這個 callback 在全域 hook 中執行，這類 bug 很難重現。

**建議修法**
- `HookProc` 內以 `try { ... } catch { /* 刻意吞掉：絕不能讓例外逃出 unmanaged callback */ }` 包住 `Dispatch`，並且**一定要**呼叫 `CallNextHookEx`。
- 可以用一個 `static int` 計數錯誤次數，交給 engine / lifecycle 執行緒去記 log，不要在 hook 執行緒做 I/O。

---

### A‑07 · Low · Hook 執行緒生命週期的競態與洩漏

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardHook.cs:16`（static `_instance`）、`:18`（`_installed`）、`:36-48`（`StartAsync`）、`:50-64`（`StopAsync`）、`:74-80`。
- **是否已在初步線索中**：**部分**（線索提到 static `_instance` 的新舊實例交替；其餘是審查重點 #5）。
- **硬體**：與鍵盤無關；僅靜態推論。

**觸發情境與根因**
1. **`_installed` 從不 Reset**：同一個實例 `StartAsync → StopAsync → StartAsync` 時，第二次 `_installed.Wait` 會立刻返回（事件仍是 set 狀態），這時新執行緒可能還沒寫入 `_threadId`、還沒安裝 hook，`IsInstalled` 和後續的 `StopAsync` 讀到的都是不一致的狀態。目前 `KeyboardController` 每次連線都 `new` 一個新實例（`KeyboardController.cs:144`），所以沒有觸發；但 `IKeyboardHook` 介面允許重複 start/stop。
2. **取消路徑的競態**：`StartAsync` 傳入已取消的 `ct` 時（關機剛好發生在連線過程中），`_installed.Wait(ct)` 會立刻拋出 OCE，但執行緒已經 `Start()` 了。`KeyboardController` 接著 teardown → `StopAsync`：`_threadId` 很可能還是 0（執行緒剛啟動，`:74` 還沒執行）→ 不送 `WM_QUIT` → `Join(2000)` 逾時 → `_thread = null`、`_instance = null`。那條執行緒隨後裝好全域 hook，`GetMessage` 永遠不會收到 `WM_QUIT`，**執行緒和全域 hook 一起洩漏到程序結束為止**。目前只會在關機時發生，影響是關機多等 2 秒。
3. **`PostThreadMessageW` 的回傳值被忽略**（`:54`）：如果目標執行緒的 message queue 還沒建立，或執行緒已經不在，就會失敗，接著同樣進入 `Join` 逾時的洩漏狀態。一般路徑下 `SetWindowsHookExW` 會讓執行緒成為 GUI thread、建立 queue，所以機率很低，但程式碼沒有強制保證（慣例做法是先呼叫一次 `PeekMessage(PM_NOREMOVE)` 再發出 ready 訊號）。
4. **static `_instance`**：查證後，在目前的使用方式下（同一時間只有一個 controller，lifecycle 執行緒上依序「Stop 舊的 → 建新的」）是**安全的**。只有在上面 2、3 的洩漏發生後、又建立了新實例時，舊 hook 和新 hook 都會呼叫同一個 static `HookProc` → 路由到新的 `_instance` → **每個按鍵派送兩次**。重複的 key‑down 會被 `RenderEngine._heldKeys` 過濾（`RenderEngine.cs:148`），所以目前肉眼看不出影響。
5. 欄位可見性：`_threadId`、`_hook` 是一般欄位，跨執行緒讀寫。正常路徑靠 `ManualResetEventSlim.Set/Wait` 提供 happens‑before，沒有問題；取消路徑（第 2 點）則沒有同步保證。

**建議修法**
- 讓類別明確只能使用一次（`StartAsync` 第二次呼叫就拋出 `InvalidOperationException`），或在每次 start 時 `Reset` 並建立新的同步物件。
- `MessageLoop` 一開始先 `PeekMessage(PM_NOREMOVE)` 建立 queue，再 `Volatile.Write(ref _threadId, ...)`，然後才發出 ready 訊號；`StopAsync` 必須先等執行緒「已啟動」的訊號（不受 `ct` 影響），再讀 `_threadId` 並送 `WM_QUIT`。
- 檢查 `PostThreadMessageW` 的結果；`Join` 逾時要記 Warning，並且**不要**清掉 `_instance`（否則洩漏的 hook 會失去路由，而且無從追蹤）。
- static `_instance` 用 `Interlocked.CompareExchange` 設定，拒絕同時存在第二個實例。

---

### A‑08 · Low · `HidD_*` 的 `BOOLEAN` 回傳值被當成 4‑byte `BOOL` marshal

- **位置**：`src/RSS_II_RGB.Windows/Interop/NativeMethods.cs:81-83`（`HidD_GetAttributes`）、`:85-87`（`HidD_GetPreparsedData`）、`:89-91`（`HidD_FreePreparsedData`）、`:96-98`（`HidD_FlushQueue`），全部標了 `[return: MarshalAs(UnmanagedType.Bool)]`。
- **是否已在初步線索中**：否（審查重點 #1）。
- **硬體**：與鍵盤無關；僅靜態推論。

**根因**：`hidsdi.h` 中 `HidD_*` 的回傳型別是 `BOOLEAN`（`unsigned char`，1 byte），不是 `BOOL`（`int`，4 byte）。`UnmanagedType.Bool` 會讀取整個 `EAX`，只要被呼叫端只設定 `AL`、高位殘留非零值，FALSE 就會被當成 TRUE。

**觸發情境 / 影響**
- 最可能受影響的是 `HidD_GetPreparsedData` 失敗被誤判成成功。不過 `Win32KeyboardDevice.cs:136` 還有 `preparsed == 0` 的檢查擋著；另外三個函式的回傳值根本沒被使用。
- 所以目前**實際影響很低**，但這是一個錯誤的 interop 簽章。審查重點 #1 要求簽章與 Win32 定義一致，這裡不一致。

**建議修法**：這四個函式改成 `[return: MarshalAs(UnmanagedType.U1)]`。其餘簽章已逐一核對，沒有問題（見 §5 #1）。

---

### A‑09 · Low · `ReadInfoAsync` 不驗證回應內容與長度

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:255-265`（version）、`:268-278`（layout）、`:298-307`（`ReadReport` 只檢查 `read > 0`）。
- **是否已在初步線索中**：否（審查重點 #3 的延伸）。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證。

**觸發情境**：vendor control collection 在 flush 之後、回應之前送出了其他 input report。例如 Armoury Crate 的服務共用同一個介面（`FILE_SHARE_READ|WRITE` 允許共用）並送出自己的 query，或韌體送出非請求的事件 report。這時 `ReadReport` 會把第一份 report 當成回應來解析。如果讀到的長度不足，buffer 已經先 `Clear()`，解析結果就是 `00.00.00` / `0`。

**根因**
- 沒有檢查 `resp[1] == 0x12 && resp[2] == query`（假設韌體會回顯命令位元組，**需實機確認**；vendor 也沒有檢查）。
- 沒有檢查 `read` 是否等於 `HIDP_CAPS.InputReportByteLength`。
- 目前影響只限於顯示錯誤的韌體版本；但 A‑04 修好之後，layout id 會拿來決定 profile，錯誤的值就會選錯 profile。

**建議修法**
- 讀到不相符的 report 時重讀（最多 N 次，總時長受 A‑01 的逾時限制）。
- 把解析抽成 Core 的純函式（例如 `DeviceInfoParser.Parse(ReadOnlySpan<byte>)`），連同 `+1` 偏移一起寫單元測試（§4.6）。
- `MatchesControlUsage` 已經取得 `HIDP_CAPS`，可以順便驗證 `Input/OutputReportByteLength == 65`，不符就拒絕這個裝置，避免把 65 寫死。

---

### A‑10 · Low · 裝置開啟失敗沒有任何診斷

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:24-28`、`:36-40`（`handle.IsInvalid` → 回傳 null，註解寫「likely held by Armoury Crate」）、`:101-116`、`:131-139`（各個失敗都靜默回傳 null / false）。
- **是否已在初步線索中**：否。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證。

**觸發情境**：鍵盤插著，但 Armoury Crate / OpenRGB 用不允許共用的方式開啟了 control interface（`ERROR_SHARING_VIOLATION` = 32），或權限不足（`ERROR_ACCESS_DENIED` = 5）。

**根因**：`FindAsync` 對「找不到裝置」和「找到了但開不起來」都回傳 `null`，`GetLastWin32Error` 沒有被讀取。`KeyboardController` 每 2 秒靜默重試（`KeyboardController.cs:128-131`），UI 一直顯示「搜尋中」，使用者不知道要去關 Armoury Crate。README 雖然有提醒，但程式本身完全沒有提示。

**建議修法**
- `FindAsync` 回傳區分結果的型別（例如 `NotFound` / `InUse(errorCode)` / `Opened(device)`），或者至少在 Windows 層透過注入的 `ILogSink` 記錄，並做速率限制（同一個錯誤碼只記一次，狀態改變才再記）。
- UI 依結果顯示「找到鍵盤但被其他程式佔用」。

---

### A‑11 · Low · Hook 不過濾 injected 事件，而且 Reactive 關閉時也常駐

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardHook.cs:106-123`（沒有檢查 `LLKHF_INJECTED`）、`App/KeyboardController.cs:144-146`（每次連線都無條件安裝 hook，不管 `EnableReactive`）。
- **是否已在初步線索中**：否（「任何鍵盤都會觸發」已記載在 README:120-123，屬於已知限制，不另列）。
- **硬體**：與鍵盤無關；僅靜態推論。

**觸發情境**
1. **Injected 輸入**：密碼管理器的 auto‑type、AutoHotkey 的重新對應、遠端桌面、螢幕小鍵盤都會用 `SendInput` 產生事件（`flags & 0x10`）。它們會讓鍵盤上對應的鍵依序亮起。auto‑type 輸入密碼時，**旁觀者可以從 LED 亮起的順序看出密碼**（fade 0.6 s，足以被看到或錄影）。
2. **常駐全域 hook**：即使使用者從來沒開過 Reactive，整個系統的每一次按鍵仍然會經過這個程序的 hook。這帶來額外的輸入延遲、A‑03 的靜默移除風險、A‑06 的崩潰面，也擴大了「全域鍵盤監聽」的隱私足跡。實際上消費按鍵事件的只有 `KeypressFadeLayer` / `RippleLayer`（`ReactiveLayers.cs`）。

**建議修法**
- `Dispatch` 預設忽略 `LLKHF_INJECTED`（`0x10`）的事件，必要時提供設定開關（無障礙使用者可能需要螢幕小鍵盤的反應）。
- 只在有 key‑reactive layer 時才安裝 hook（這要靠區塊 E 在 `Rebuild()` 時決定）；A 側需要先解決 A‑07，讓 `StartAsync/StopAsync` 可以安全地重複呼叫。
- 長期方向同 A‑03：改用 Raw Input + `hDevice` 過濾。

---

### A‑12 · Low · 規則 3：async API 其實是同步阻塞

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:20-44`（`FindAsync` 整段同步執行 SetupAPI 列舉 + `CreateFileW`）、`:196-281`（四個 I/O 方法都是同步執行後回傳 `Task.CompletedTask` / `Task.FromResult`）、`Win32KeyboardHook.cs:46`（`_installed.Wait(ct)` 同步等待）、`:57`（`_thread?.Join(2000)` 同步阻塞最多 2 秒）。
- **是否已在初步線索中**：否。
- **硬體**：與鍵盤無關。

**觸發情境**
- `KeyboardController.DisposeAsync` 是由 App 關機流程在 **UI 執行緒**呼叫的（E‑02）→ `TeardownConnectionAsync` → `_hook.StopAsync()` → `Join(2000)`，UI 執行緒可能被同步阻塞最多 2 秒。
- `Win32KeyboardDevice` 的類別註解說「Synchronous Win32 calls run on the engine's background thread」，但 `ReadInfoAsync` / `FindAsync` 其實跑在 lifecycle 執行緒上，而且 `IKeyboardDevice` 介面完全沒有說明「呼叫端必須在背景執行緒呼叫」這個前提。

**根因**：CLAUDE.md 規則 3 要求「all I/O ... are async」，這裡只做到了「簽章是 async」。

**建議修法**
- I/O 部分併入 A‑01 的 overlapped 改寫。
- hook 的 start/stop 改用 `TaskCompletionSource`（hook 執行緒在安裝完成 / 迴圈結束時 `TrySetResult`），`StopAsync` 用 `await tcs.Task.WaitAsync(TimeSpan.FromSeconds(2))` 取代 `Join`。
- 改寫完成之前，至少在 `IKeyboardDevice` / `IKeyboardHook` 的 XML doc 註明「同步完成，呼叫端不得在 UI 執行緒呼叫」。

---

### A‑13 · Low · 規則 7：常數定義了沒用、字面值重複、VID/PID 有兩個來源

- **位置**：
  - `src/RSS_II_RGB.Windows/WindowsConstants.cs:10-13`：`Hid` / `SetupApi` / `User32` / `Kernel32` 沒有被任何程式碼引用（已 grep 確認）。
  - `NativeMethods.cs:56,59,62,67,73,77,81,85,89,93,96,100,105` 與 `NativeMethods.Hook.cs:30,33,37,40,43,47,50`：各自重複寫 `"hid.dll"`、`"setupapi.dll"`、`"kernel32.dll"`、`"user32.dll"` 字面值。
  - `WindowsConstants.cs:19-21`：`AsusVendorId` / `ScopeIIRxProductId` / `ScopeIIProductId` 沒有被引用；實際比對用的是另外手寫的字串 token `"vid_0b05"`（`:27`）和 `{ "pid_1ab5", "pid_1ab3" }`（`:30`），數值和字串是兩個來源。
  - `:30`：`ProductIdTokens` 是 `static readonly string[]`，元素可以被同一組件內任意修改。
  - `:4`：註解寫「CLAUDE.md rule 8」，實際是規則 7（區塊 E 的 E‑12 已指出，這裡只標註位置）。
- **是否已在初步線索中**：否（E 的規則 7 線索只涵蓋 App 端的路徑 / 檔名）。
- **硬體**：與鍵盤無關。

**觸發情境**：日後新增 PID（例如 Scope II 96 系列）時，只改了數值常數或只改了 token，比對就會靜默失效；DLL 名稱也有「常數檔一份、實際使用一份」的漂移風險。

**建議修法**
- `[LibraryImport(WindowsConstants.Hid)]`，`const string` 可以直接用在 attribute 上。
- 從數值產生 token（`$"pid_{pid:x4}"`），或在開啟後以 `HidD_GetAttributes` 讀出 VID/PID 再和數值常數比對，這樣更可靠，也正好用上目前沒人用的 `HIDD_ATTRIBUTES`。
- 陣列改成 `ImmutableArray<string>` 或 `ReadOnlySpan<ushort>` 屬性。

---

### A‑14 · Nit · `KeyboardProfile` 建構子沒有驗證

- **位置**：`src/RSS_II_RGB.Core/Layout/KeyboardProfile.cs:18-32`；`LedKey.Index`（`ScopeIILayout.cs:7`）。
- **是否已在初步線索中**：否。

**觸發情境**：新增第二個 profile 時（例如 A‑04 的 ISO 表）手誤。
- 重複的 `KeyId` → `_indexByKeyId` 後寫的蓋掉先寫的（`:28-31`），前一顆 LED 無法以 key id 查到，`ScancodeResolver` 也會指到錯的那顆。
- `LedKey.Index` 和陣列位置不一致 → `ReactiveLayers` 用 `ctx.Layout.ByIndex(h.KeyIndex)` 取座標時會拿到錯的 key。
- `Row/Col` 超出 `Rows/Cols` → 依 grid 計算的效果層（B / D 的範圍）可能越界。
- 空表 → `PacketsPerFrame == 0`，`WriteFrameAsync` 什麼都不寫，「寫入失敗 = 裝置遺失」的偵測就失效了。

現有測試只對 `ScopeIILayout` 做這些檢查（`ScopeIILayoutTests.cs:36-71`），沒有放在建構子裡。

**建議修法**：建構子驗證 `keys.Length > 0`、key id 唯一、`keys[i].Index == i`、`0 <= Row < rows`、`0 <= Col < cols`，不符就拋出 `ArgumentException`。或乾脆移除冗餘的 `Index` 欄位，改由位置推導。

---

### A‑15 · Nit · 沒被使用的 API 與未來接上時的風險

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:192`（`IsOpen`）、`:208-232`（`ApplyHardwareEffectAsync`）、`:234-244`（`SaveToFlashAsync`）；`NativeMethods.cs:38-45,81-83`（`HIDD_ATTRIBUTES` / `HidD_GetAttributes`）。在 `src/` 內 grep 都沒有呼叫端。
- **是否已在初步線索中**：否。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證。

**風險（將來接上時）**
1. 這些方法和 engine 的 `WriteFrameAsync` 共用同一個 handle，而且沒有任何鎖。如果從 UI / lifecycle 執行緒呼叫，命令會插進一個 frame 的 8 個 packet 中間。
2. vendor 在 `SaveMode` 之後會 `AwaitResponse(60)`（`AsusAuraTUFKeyboardController.cpp:222-224`），這裡沒有等待，立刻恢復 Direct 串流的話，flash 寫入可能被打斷。
3. 每次 UI 變更都寫 flash 會造成磨耗。
4. 這兩個方法沒有任何測試。

位元組格式本身已和 POC（`Program.cs:270-294`）、vendor 核對一致。

**建議修法**：短期內不會用到就先移除，或標註 `// not wired: see audit A-15`；要接上時，在 device 內加一個 `SemaphoreSlim`，讓 frame / 命令 / query 序列化，並且照 vendor 的時序等待 ack。

---

### A‑16 · Nit · Scope II 專屬常數和 profile 推導值並存

- **位置**：`src/RSS_II_RGB.Core/CoreConstants.cs:9-12`（`LedCount = 107`、`MatrixRows/Cols`）、`:18`（`PacketsPerFrame = 8`）、`DirectProtocol.cs:19-24`（`FrameBufferSize` 與預設 profile 的多載）。
- **是否已在初步線索中**：否。

**說明**
- `ARCHITECTURE.md` 宣稱「新增鍵盤只需要資料」，`KeyboardProfile` 也已經會自己推導 `LedCount` / `PacketsPerFrame` / `FrameBufferSize`；但 `CoreConstants` 還保留 Scope II 寫死的值，標題卻寫著「Direct HID protocol」，看起來像整個系列共用。
- 目前 `LedCount` / `PacketsPerFrame` 只被 `DirectProtocol.FrameBufferSize` 和測試使用，`MatrixRows/Cols` 則被 GIF 管線（D）當成 grid 尺寸使用。
- 新增 profile 之後，兩個來源會不一致，而且測試仍然會通過（因為測試用的也是這組常數）。

**建議修法**：把 `LedCount` / `PacketsPerFrame` 移到 `ScopeIILayout`（或改成由 `Profile` 推導），`CoreConstants` 只保留整個系列共用的協定常數（`ReportLength`、`LedsPerPacket`、header）。

---

### A‑17 · Nit · `KeyEvent.KeyId` 的哨兵值和 ESCAPE 相同；`TimestampMs` 沒人用

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardHook.cs:120`（`index < 0` 時 `keyId = 0`）、`:122`（`Environment.TickCount64`）、`src/RSS_II_RGB.Core/Input/KeyEvent.cs:8`。
- **是否已在初步線索中**：否（屬於 §8「`KeyIndex = -1` 的處理、時間戳來源」檢查點）。

**說明**
- ESCAPE 的 key id 就是 `0x00`（`ScopeIILayout.cs:27`）。未來任何用 `KeyId`（而不是 `KeyIndex`）判斷的消費端，都會把所有沒有 LED 的鍵（媒體鍵、Ctrl+Break 等）當成 Esc。
- 目前唯一的消費端 `RenderEngine.DrainKeyEvents` 用 `(uint)KeyIndex` 過濾（`RenderEngine.cs:138`），所以是正確的。
- `TimestampMs` 完全沒被使用，engine 用自己的 frame 時鐘 `now`（`:151`），按鍵時間因此被量化到 frame 間隔（約 25–31 ms），對視覺效果可以接受。

**建議修法**：`KeyId` 改成 `byte?`，或在文件中明確寫「只有 `KeyIndex >= 0` 時 `KeyId` 才有意義」；`TimestampMs` 要嘛移除，要嘛讓 engine 用它換算 hit 的時間點，並在文件中說明時鐘來源（`TickCount64` 和 engine 的 `Stopwatch` 是不同的時鐘）。

---

### A‑18 · Nit · 與 vendor 時序的差異（記錄用）

- **位置**：`src/RSS_II_RGB.Windows/Win32KeyboardDevice.cs:196-206`（8 個 packet 連續寫出）、`:289-296`（`out _` 丟掉實際寫入的位元組數）。
- **是否已在初步線索中**：否（審查重點 #2）。
- **硬體**：僅靜態推論，尚未於實機（Scope II RX、fw 01.00.13）重現驗證；README / M1 已記錄實機約 32 FPS 正常運作。

**說明**
- vendor（`AsusAuraTUFKeyboardController.cpp:307-309`）和 POC（`Program.cs:261-263`）在**每個** Direct packet 前都會 `ClearResponses()`，之後 `AwaitResponse(20)`，把裝置的 ack 讀掉，等於有一層應用層的流量控制。
- 產品版不讀 ack，改由 USB NAK 背壓來限速。ack 會累積在 HID driver 的 input ring buffer（預設 32 份，滿了就丟最舊的），不會造成問題；`ReadInfoAsync` 也會先 `HidD_FlushQueue`，而且在 engine 啟動前呼叫，所以**目前不會污染 query 回應**。
- 風險只在未來：如果在串流期間做 query（A‑15），讀到的會是累積的 ack，而不是回應。
- `WriteFile` 部分寫入對 HID 來說幾乎不會發生，但目前完全沒檢查。

**建議修法**：在 `Win32KeyboardDevice` 的註解記錄這個刻意的差異；`WriteReport` 檢查 `written == report.Length`，不符就拋出例外；串流期間要做 query 的話，必須先停 engine 或 flush。

---

## 3. §8 跨區塊合約檢查（A 側）

| 合約 | 檢查點 | 結論 |
| --- | --- | --- |
| `IKeyboardDevice` / 寫入失敗語意（A → B → E） | 寫入例外 = 裝置遺失；engine 結束 = 重連 | ✅ 拔線時：`WriteFile` 失敗 → `Win32Exception`（`Win32KeyboardDevice.cs:294`）→ `RenderEngine.cs:91-97` catch‑all → `break` → `KeyboardController.cs:158` 返回 → teardown → 重連。❌ **缺口 1**：裝置還在但不回應時，write 永遠不返回、也不拋例外，合約整個失效（A‑01）。⚠️ **缺口 2**：engine 的 catch‑all 也會把程式錯誤（例如 `DirectProtocol.BuildFrame` 的 `ArgumentException`）當成裝置遺失，每 2 秒重連一次並寫 log（從 E 側看就是 E‑19）。建議 device 對 I/O 失敗拋出專用例外（例如 `IOException` 子類），engine 只把那種例外視為「遺失」。✅ Dispose 擁有權：`RenderEngine.DisposeAsync` 會 dispose device（B 的線索），但 `KeyboardController` 從來沒有呼叫 engine 的 `DisposeAsync`，只在 teardown 自己 dispose device（`KeyboardController.cs:208-212`），所以目前不會重複 dispose；就算重複，`SafeFileHandle.Dispose` 也是冪等的。 |
| `KeyEvent` 經 `ConcurrentQueue`（A hook 執行緒 → B engine 執行緒） | `KeyIndex = -1` 的處理、時間戳來源 | ✅ `-1` 由 `RenderEngine.cs:138` 的 `(uint)` 比較過濾。⚠️ `KeyId` 哨兵值和 ESCAPE 衝突、`TimestampMs` 沒人用（A‑17）。⚠️ engine 卡住時（A‑01）queue 會無上限成長；按鍵速率不高，屬於小問題。⚠️ A‑02 讓 NumLock / Pause 產生錯誤的 `KeyIndex`。 |
| `KeyboardProfile`（A → B、E） | `LedCount`、matrix 尺寸、key 表順序 | ✅ `LedCount = 107` = `Compositor(_profile.LedCount)` = `LedFrame` = `FrameBufferSize`（520）；key 表順序 = Direct 封包順序 = vendor `led_names` 順序（`ScopeIILayoutTests.cs:9-33` 與 vendor US 表逐一核對）；matrix 6×24 與 vendor 一致；`ZoneEditorViewModel` 使用 `_controller.Profile` 而不是 static。❌ profile 不隨 layout id 改變（A‑04）。⚠️ 建構子沒有驗證（A‑14）；zone 以 index 持久化（E‑26），profile 一改變就會錯位。 |

---

## 4. §9 橫切審查面向（區塊 A）

### 4.1 CLAUDE.md 規則 1–8

| 規則 | 結論 |
| --- | --- |
| 1 英文 | ✅ 程式碼、註解、例外訊息都是英文；區塊 A 沒有 UI 字串。 |
| 2 Single instance | 不適用（屬於區塊 E）。 |
| 3 Async everywhere | ⚠️ 簽章是 async，實作是同步阻塞（A‑12）；而且沒有逾時（A‑01）。 |
| 4 平台抽象 | ✅ `Core` 沒有任何 P/Invoke / OS 呼叫；`IKeyboardDevice(Factory)`、`IKeyboardHook` 介面都在 Core。`ScancodeResolver` 的 PC Set‑1 scan code 是鍵盤硬體標準，不是 OS API，可以接受放在 Core（建議把文件中的「Windows keyboard scan code」改成「PC Set‑1 scan code」）。呼叫端直接 `new` Win32 型別是 E‑13 的範圍。 |
| 5 AOT‑safe | ✅ 全部是 `[LibraryImport]`；hook 用 `[UnmanagedCallersOnly]` + `delegate* unmanaged`，沒有 delegate marshalling，也不必擔心 GC 回收 delegate；沒有反射。`Marshal.ReadInt32/PtrToStringUni/AllocHGlobal` 都是 AOT‑safe。唯一的 interop 錯誤是 A‑08 的 `BOOLEAN` marshal 語意。 |
| 6 Logs | 不適用：A 的檔案本身不寫 log（由消費端記錄）。這導致 A‑05、A‑10 的錯誤資訊沒有出口。 |
| 7 Magic strings | ⚠️ A‑13。`CoreConstants` 的協定常數集中得很好；Win32 常數（`DIGCF_*`、`WM_*` 等）放在 `NativeMethods`，屬於慣例，可以接受。 |
| 8 Vendor | ✅ 執行期完全不依賴 `vendor/`（佈局已 baked 成 C#）；POC 以 `<None Include="..\..\vendor\...\hidapi.dll">` 唯讀借用，沒有修改 vendor，也不在 `RSS_II_RGB.slnx` / CI / 發佈包裡。 |

### 4.2 執行緒模型（A 相關的 4 種情境）

| 執行緒 | 觸及的 A 物件 | 結論 |
| --- | --- | --- |
| Lifecycle（thread pool，`KeyboardController.RunLifecycleAsync`） | `FindAsync`、`ReadInfoAsync`、`hook.StartAsync/StopAsync`、`device.DisposeAsync` | 與 engine 對 device 的存取依建構順序錯開（engine 在 `ReadInfoAsync` 之後才啟動、在 device dispose 之前已結束）✅；會被 A‑01 永久阻塞 ❌。 |
| Engine（thread pool，`RenderEngine.RunAsync`） | `WriteFrameAsync`、`_frameBuffer` | 單一寫入者 ✅；會被 A‑01 永久阻塞 ❌。 |
| Hook（專用執行緒 `rss-kbd-hook`） | `HookProc` → `Dispatch` → `KeyChanged` | 只做 enqueue，負擔很輕 ✅；沒有例外防護（A‑06）；會被靜默移除（A‑03）；生命週期有競態（A‑07）。 |
| UI | 關機時經 `KeyboardController.DisposeAsync` → `StopAsync` 的 `Join(2000)` | 同步阻塞 UI 最多 2 秒（A‑12，與 E‑02 相關）。 |

### 4.3 例外處理

- A 的檔案內**沒有**裸 `catch { }`；`try/finally` 用來保證 `SetupDiDestroyDeviceInfoList` / `FreeHGlobal` / `HidD_FreePreparsedData` 一定會被呼叫 ✅。
- 反過來，`HookProc` 是**應該有**防護卻沒有的地方（A‑06）。
- 消費端（E / B，只標註）：`KeyboardController.cs:194,204,210` 的裸 catch 屬於「刻意的盡力而為」（teardown），合理；`RenderEngine.cs:91` 的 catch‑all 把所有例外都當成裝置遺失，見 §3 缺口 2。

### 4.4 `IAsyncDisposable` 擁有權

- `Win32KeyboardDevice.DisposeAsync` 冪等（`SafeHandle`）✅。
- `Win32KeyboardHook.DisposeAsync` 從來沒被呼叫（E‑27）；`ManualResetEventSlim` 沒有被 `Wait` 到需要配置 kernel event 的程度，實際上沒有洩漏。
- `RenderEngine.DisposeAsync` 會 dispose device，但沒人呼叫，見 §3。
- 建議把擁有權寫進 doc：「device / hook 由 `KeyboardController` 擁有；engine 只是借用 device」，並把 `RenderEngine.DisposeAsync` 改成不 dispose device（由 B 決定）。

### 4.5 不受信任輸入

| 輸入 | 結論 |
| --- | --- |
| HID input report（韌體 → app） | 只用來解析版本字串 / layout id，索引都是常數、在 65 byte 以內，沒有越界風險 ✅；但不驗證內容（A‑09）。 |
| `KBDLLHOOKSTRUCT`（OS → app） | 固定偏移 4 / 8 讀取 ✅；`scanCode > 0xFF`（例如 AltGr 產生的假 LCtrl `0x21D`）由 `ScancodeResolver.cs:158` 擋下 ✅；injected 事件沒有過濾（A‑11）。 |
| SetupAPI device path | 只用 token 比對，再以 HID usage 確認 ✅（建議改用 `HidD_GetAttributes`，見 A‑13）。 |

### 4.6 測試缺口（不必改架構就能補的純邏輯測試）

1. **`ScancodeResolver`**：NumLock `(0x45, ext)`、Pause `(0x45, non‑ext)`（A‑02，目前的實作會讓這兩個測試失敗）；PrtSc `(0x37, ext)`；Numpad Enter；`0x21D` 越界。再加一個「107 顆 LED 中無法被 scan code 觸及的集合 = {RIGHT_FUNCTION、Logo、SPACE 0x2D、SPACE 0x3D}」的白名單測試，這個測試當初就能抓到 Pause 的問題。
2. **`KeyboardProfile`**：在 A‑14 的驗證加上之後補測；另外測 `PacketsPerFrame` 在 LED 數為 1 / 15 / 16 / 30 時的值。
3. **`DirectProtocol`** 搭配自訂 profile：LED 數剛好是 15 的倍數時，最後一個 packet 是滿的、沒有多出一個空 packet；1 顆 LED 的情況。目前的測試只覆蓋 107 顆的 Scope II。
4. **Device info 解析**：把 `+1` 偏移的解析抽成 Core 的純函式之後，用「hidapi 偏移 + 1」的固定向量測試（A‑09）。這是目前唯一沒有被測試保護、而且曾經因為改用 raw `ReadFile` 換過偏移的地方。
5. **Hook 轉換邏輯**：把 `Dispatch` 的「message + scan + flags → `KeyEvent?`」抽成 Core 的純函式（flag 常數一起搬過去），測 down / up / sys 鍵 / injected 過濾 / extended。
6. **Win32 層**：如果在內部抽出 `IHidTransport`，就能用 fake 測 A‑01 的逾時 / 取消路徑，以及 A‑09 的重讀邏輯。

---

## 5. §2 審查重點逐項結論

| # | 審查重點 | 結論 |
| --- | --- | --- |
| 1 | `[LibraryImport]` 簽章與 blittable struct 佈局（x64） | ✅ `SP_DEVICE_INTERFACE_DATA`：4+16+4+(pad 0)+8 = 32 byte，`Reserved` 在 offset 24，和 SDK 一致；`cbSize` 用 `Unsafe.SizeOf` 計算 = 32 ✅。`SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize`：x64 為 8、x86 為 6，`DevicePath` 在 offset 4 ✅（`Win32KeyboardDevice.cs:112,117`）。`HIDP_CAPS`：2+2+3×2+17×2+10×2 = 64 byte，`Size = 64` 正確，前兩個欄位 `Usage`、`UsagePage` 順序正確 ✅。`HIDP_STATUS_SUCCESS = 0x00110000` ✅。`KBDLLHOOKSTRUCT`：vkCode@0、scanCode@4、flags@8、time@12、dwExtraInfo@16（x64 對齊）✅。`MSG`：x64 48 byte（含尾端 padding，與沒有 `_MAC` 的 SDK 定義一致）✅。`HOOKPROC` 簽章 `(int, WPARAM, LPARAM) → LRESULT` 對應到 `delegate* unmanaged<int, nint, nint, nint>` ✅；`CallNextHookEx(0, ...)` 傳 0 是合法的 ✅；`GetMessageW` 回傳 -1 時迴圈條件 `> 0` 也會結束 ✅。❌ `HidD_*` 的 `BOOLEAN` marshal 錯誤（A‑08）。專案設定 `PlatformTarget=x64`，x86 分支（`:112`）實際上用不到。 |
| 2 | Direct 封包格式與 vendor 比對、最後一個 packet 的邊界 | ✅ 和 `AsusAuraTUFKeyboardController.cpp:277-311` 逐 byte 一致：`[0]=0x00` report id、`[1..2]=C0 81`、`[3]=count`、`[4]=0`、之後每顆 LED 4 byte（id、R、G、B）、每個 packet 15 顆、65 byte。107 = 7×15 + 2，最後一個 packet `count=2`，其餘補零（`DirectProtocol.cs:42` 先 `Clear` 整個 buffer；`DirectProtocolTests.cs:60-71` 有測）✅。`count <= 0` 的 `break` 保護 profile 推導值不一致的情況 ✅。時序差異（不讀 ack）見 A‑18。 |
| 3 | `ReadFile` 保留 report id 的 `+1` 偏移 | ✅ 兩個讀取點都正確：version `resp[7].resp[6].resp[5]` = vendor / POC 的 `[6].[5].[4]` + 1（vendor `:110`、POC `:344`）；layout `resp[5]*100 + resp[6]` = vendor `[4]*100 + [5]` + 1（vendor `:172`、POC `:358`）。hidapi 在 Windows 上 report id 為 0 時會去掉第一個 byte，raw `ReadFile` 不會，推論成立。沒有其他讀取點。內容驗證不足見 A‑09。 |
| 4 | `HookProc` 的例外處理 | ❌ 沒有防護（A‑06，目前沒有實際可觸發的路徑）。 |
| 5 | Hook 執行緒生命週期、可見性、`StopAsync` 與 `MessageLoop` 的競態 | ⚠️ 正常路徑安全；取消 / 重啟 / `PostThreadMessage` 失敗的路徑有洩漏（A‑07）；安裝失敗沒有回報（A‑05）；被 OS 靜默移除（A‑03）。 |
| 6 | SafeHandle 使用與釋放、`SetupDiDestroyDeviceInfoList` / `HidD_FreePreparsedData` | ✅ `SetupDiDestroyDeviceInfoList` 在 `try/finally` 中，包含 early return 在內的所有路徑都會呼叫（`Win32KeyboardDevice.cs:57-93`）；`INVALID_HANDLE_VALUE` 時直接 return，不會 destroy 無效的 handle ✅。`HidD_FreePreparsedData` 只在取得成功後的 `finally` 呼叫 ✅。`MatchesControlUsage` 的探測 handle 用 `using` ✅。`FindAsync` 開啟失敗時 `handle.Dispose()` ✅；成功時擁有權移交給 device ✅。`FreeHGlobal` 在 `finally` ✅。唯一的例外：SafeHandle 的 AddRef 讓 dispose 無法中斷卡住的同步 I/O（A‑01）。 |
| 7 | Scancode 對應表完整性 | ❌ NumLock / Pause 錯誤（A‑02）。✅ 其餘已逐一核對：PrtSc `(0x37, ext)`、Scroll Lock `(0x46)`、Insert / Home / PgUp / Del / End / PgDn / 方向鍵（ext）與數字鍵盤（non‑ext）的區分、Numpad `/`（`0x35` ext）、Numpad Enter（`0x1C` ext）、RAlt / RCtrl（ext）、LWin（`0x5B` ext）、Menu（`0x5D` ext）都正確；媒體鍵的 E0 碼（`E0 20 / 2E / 30 / 22 / 24 / 19 / 10` 等）都不會和 extended 表衝突 ✅；NumLock 開啟時 Shift+數字鍵盤產生的假 Shift（`E0 2A / E0 36`）落在沒有對應的 extended 條目上，正確被忽略 ✅。Fn、Logo 沒有 scan code、空白鍵只亮中間那顆，都屬於設計選擇，已記載在文件中。 |

---

## 6. 初步線索查證結果與排除說明

| 初步線索（計畫書 §2） | 查證結果 | 對應 |
| --- | --- | --- |
| `WriteFile` / `ReadFile` 同步、非 overlapped、沒有逾時，`ReadInfoAsync` 可能讓 lifecycle 永久卡住、`WriteFrameAsync` 可能讓 engine 卡住 | **屬實**。另外補充：disposing `SafeFileHandle` 無法中斷阻塞（AddRef）；POC 原本有 300 ms 逾時，產品版拿掉了；會連帶讓 §8 的「engine 結束 = 重連」合約失效。 | A‑01（Medium） |
| `StartAsync` 在 `SetWindowsHookExW` 失敗時仍然成功，呼叫端沒有檢查 `IsInstalled` | **屬實**。另外 `GetLastWin32Error` 沒有被讀取，`IsInstalled` 也不在介面上。 | A‑05（Low，與 E‑18 重疊） |
| static `_instance` 假設同一時間只有一個 hook 實例；重連時新舊實例的交替順序 | **在目前的使用方式下排除**：`KeyboardController` 在 lifecycle 執行緒上依序執行「`StopAsync`（清掉 `_instance`）→ 下一輪才 `new` + `StartAsync`」，不會有兩個實例同時存在；`Thread.Start` 和 MRES 提供了必要的記憶體屏障。**殘留風險**：只有在 A‑07 的洩漏路徑（取消競態 / `PostThreadMessage` 失敗 / `Join` 逾時）發生之後，舊 hook 才會被路由到新實例，造成事件重複派送；重複的 down 會被 engine 的 `_heldKeys` 過濾，所以目前看不出影響。 | 併入 A‑07（Low） |
| Factory 對所有支援的 PID 都回傳 `ScopeIILayout.Profile`，PID→profile 寫死 | **屬實，而且影響比線索描述的大**：程式已經讀到 layout id，卻沒有用來區分 ANSI / ISO，ISO 變體有兩顆鍵永遠不亮。 | A‑04（Medium） |

**經查證後確認沒有問題、因此不列為 finding 的項目**（審查重點中的疑點）：
- struct 佈局與 `[LibraryImport]` 簽章（`BOOLEAN` 除外）全部和 Win32 x64 定義一致（§5 #1）。
- Direct 封包格式、15 LEDs/packet、最後一個 packet 的邊界與補零都和 vendor 一致（§5 #2）。
- `+1` report id 偏移在兩個讀取點都正確（§5 #3）。
- SetupAPI / preparsed data / HGlobal / SafeHandle 在所有路徑都有釋放（§5 #6）。
- `KBDLLHOOKSTRUCT` 的偏移 4 / 8 正確；`scanCode > 0xFF` 有邊界保護。
- `MSG` struct 大小正確；`GetMessageW` 回傳 -1 時迴圈會正確結束。
- Device 物件跨 lifecycle / engine 執行緒的存取，依建構順序錯開，沒有並行存取。
- `ScopeIILayout` 的 107 個 key id、順序與 6×24 matrix 座標，和 vendor `AsusROGStrixScopeIILayouts` 的 US 表一致（另有 `ScopeIILayoutTests` 防止漂移）。
- `KeyIndex = -1` 在 engine 端被正確過濾。

---

## 7. 硬體驗證清單（建議在修正前後於 Scope II RX、fw 01.00.13 實機執行）

| Finding | 驗證步驟 | 預期（若推論正確） |
| --- | --- | --- |
| A‑02 | 開啟 Reactive，依序按 NumLock、Pause、Ctrl+Pause、PrtSc、Numpad Enter、右 Shift；或在 `Dispatch` 暫時加上 debug log，印出 `scanCode / flags`（驗證後移除，不能 commit，避免變成 keylogger） | 修正前：Pause 會亮 NumLock、NumLock 不亮；log 顯示 NumLock = `45 / ext`、Pause = `45 / 0` |
| A‑03 | 開啟 Reactive，用除錯器把 `rss-kbd-hook` 執行緒暫停超過 1 秒，同時按鍵，然後恢復執行 | 恢復之後 Reactive 不再反應，`IsInstalled` 仍然是 true，直到重新拔插鍵盤 |
| A‑01 | 在連線的 `ReadInfoAsync` 階段讓韌體不回應（較難重現；可以用 fake transport 模擬），或 query 一個韌體不回應的命令 | lifecycle 卡住；UI 不再更新連線狀態 |
| A‑04 | 需要 ISO 版 Scope II；或查 log 中的 `layout {LayoutId}` 值，和 vendor 的 `% 100` 對照 | US 機應該是 `xx17`；ISO 機上 ISO `\` 和 `#` 不亮 |
| A‑09 | 讓 Armoury Crate 服務和本程式同時執行（以共用模式），反覆重連並觀察 log 中的韌體版本 | 偶爾出現錯誤的版本字串 |
| A‑10 | 先開 Armoury Crate 佔住介面，再啟動本程式 | UI 一直顯示「搜尋中」，log 沒有任何原因 |
