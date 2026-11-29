# Code Audit — 區塊 F：建置、發佈與 CI

> 依據：[`docs/code-audit-2026-11-28-plan.md`](code-audit-2026-11-28-plan.md) §7、§8、§9、§10。
> 基準：`dev` 分支 HEAD `a838070`（行號以此為準）。
> 方法：**純靜態審查**，未修改任何程式碼、未執行 build／publish。`vendor/` 內容未讀取（`vendor/update_vendors.ps1` 為 repo 追蹤檔，屬本區塊範圍）。
> 佐證：部分 finding 引用了工作目錄中既有的建置產物（`dist\`、`src\*\bin\`、`build_log.txt`，時間戳 2026‑06‑17，早於 HEAD）做為**旁證**；此外原本想用 `dotnet msbuild -getProperty` 評估 MSBuild 屬性，但未獲執行權限，需要它確認的項目已標「待驗證」。
> 硬體：本區塊沒有任何 finding 涉及鍵盤 HID 或音訊裝置，所以沒有需要在實機（Scope II RX、fw 01.00.13）重現的項目。

## 0. 範圍與分工邊界

| 檔案 | 審查 |
| --- | --- |
| `RSS_II_RGB.slnx` | ✔ |
| `src/RSS_II_RGB.App/RSS_II_RGB.App.csproj`（含 `BuildAndCopySensorsHost`／`BuildAndCopyGifBakeHost`） | ✔ |
| `src/RSS_II_RGB.Core`、`.Windows`、`.SensorsHost`、`.GifBakeHost` 的 `*.csproj`、`tests/RSS_II_RGB.Core.Tests/*.csproj`、`tools/ScopeIIProbe/*.csproj` | ✔ |
| `build.ps1`、`build.cmd` | ✔ |
| `.github/workflows/release.yml` | ✔ |
| `.gitignore` | ✔ |
| `vendor/update_vendors.ps1` | ✔（只看腳本本身，不讀 vendor 內容） |

**分工邊界說明**
- `MainViewModel.ImportGifAsync/LoadGifAnimation`（D／E 共用）與 `GifLayer`（B 審渲染、D 審格式）的**程式邏輯不在本區塊範圍**。本區塊只看「建置與發佈產物如何把 `gifbakehost\`／`sensorshost\` 部署到 App 旁邊」這份隱性合約，以及它和 `SensorService.LocateHelper`／`GifImportService.LocateHelper` 的對應關係（只讀 helper 定位那幾行，用來核對路徑）。
- `app.manifest`、`Program.cs` 等屬於區塊 E，本報告不審。

---

## 1. Findings 一覽

| ID | 嚴重度 | 標題 | 在初步線索中 |
| --- | --- | --- | --- |
| F‑01 | Medium | Workflow 層級 `contents: write`，`build-test` 也拿到寫入 token（還被 checkout 持久化進 `.git/config`） | 是 |
| F‑02 | Medium | Actions 以可變 tag 釘選，包含持有寫入權限的第三方 `softprops/action-gh-release` | 是 |
| F‑03 | Medium | 發佈包帶了 Magick.NET **8 個平台**的原生庫，約 212 MB 是無用的 | 否 |
| F‑04 | Medium | AOT／trim 警告沒有任何把關；CI 只在推 tag 時才跑 | 是（部分修正） |
| F‑05 | Medium | App 自己的 restore 不涵蓋 helper：README 的 `dotnet run`／`dotnet publish` 在全新 clone 上必定 NETSDK1004 | 否 |
| F‑06 | Medium | Helper 複製 glob 寫死子專案輸出路徑；路徑一旦不同步，複製會靜默變空，發佈包缺 helper 也不報錯 | 部分 |
| F‑07 | Low | Copy 只增不刪＋`dist\` 預設不清 → 過期檔案累積（實證：NAudio.WinForms.dll 等） | 是 |
| F‑08 | Low | CI zip 不移除 `.pdb`，也不驗證包內容 | 是 |
| F‑09 | Low | 缺 .NET 10 Runtime 時 helper 靜默失敗；沒有 `RollForward` 策略 | 部分 |
| F‑10 | Low | `release` job 的 `if` 擋不住「在 tag 上手動 dispatch」，與註解不符 | 否 |
| F‑11 | Low | 發佈包沒有附 LICENSE／第三方授權聲明（Magick.NET／ImageMagick Apache‑2.0 等） | 否 |
| F‑12 | Low | 沒有版本號注入，所有 release 的檔案版本都是 1.0.0.0 | 否 |
| F‑13 | Low | 工具鏈與相依性未釘選（無 `global.json`、`10.0.x`、`windows-latest`、無 lock file、NuGetAudit 不擋） | 否 |
| F‑14 | Low | 文件漂移：CLAUDE.md 寫 Avalonia 12（實際 11.3.17）；指向不存在的 `tools/CLAUDE.md` | 是（Avalonia）／否（pointer） |
| F‑15 | Low | `${{ github.ref_name }}` 直接插值進 pwsh 指令（script injection 樣式） | 否 |
| F‑16 | Low | `build.ps1`：清除失敗被吞掉、transcript 抓不到 dotnet 輸出、`-SkipRestore` 自相矛盾、只檢查 SensorsHost | 否 |
| F‑17 | Low | `update_vendors.ps1` 追蹤未釘選的 `master`；POC 從中複製預編譯 `hidapi.dll` | 否 |
| F‑18 | Nit | `AfterTargets="Build;Publish"` 與 `PublishDir` 條件的實際語意和註解不符（待驗證） | 是（重複建置線索，見 §5） |
| F‑19 | Nit | LocateHelper 的 dev fallback 在現行輸出佈局下永遠不會命中 | 相關（區塊 C 線索） |
| F‑20 | Nit | Helper 子目錄／exe 名稱在 csproj、build.ps1、C# 四處重複（規則 7，build 那一側） | 部分（區塊 E 線索） |
| F‑21 | Nit | csproj／腳本註解過期或規則編號錯誤 | 否 |
| F‑22 | Nit | AOT App 設了 `BuiltInComInteropSupport=true`（待驗證是否為無效開關） | 否 |
| F‑23 | Nit | CI 與 repo 衛生小項（無 `concurrency`／`timeout-minutes`、測試結果不上傳、`.claude/` 未忽略） | 否 |

---

## 2. Findings 詳細

### F‑01 — Workflow 層級 `contents: write` 外溢到 `build-test` · **Medium**

- **位置**：`.github/workflows/release.yml:13-14`；`.github/workflows/release.yml:20`（`actions/checkout@v6`，未設 `persist-credentials`）
- **在初步線索中**：是（§7 審查重點 2）
- **觸發情境與根因**：
  - `permissions:` 寫在 workflow 層級，所以兩個 job 都拿到 `contents: write` 的 `GITHUB_TOKEN`。真正需要寫入的只有 `release` job 的 `softprops/action-gh-release`。
  - `build-test` 會跑 `dotnet restore`／`dotnet build`／`dotnet test`，也就是執行 NuGet 套件自帶的 MSBuild `.props/.targets`（例如 Magick.NET 的 build 目錄、xunit／coverlet 的 targets）和測試程式碼。`actions/checkout` 預設 `persist-credentials: true`，會把 token 寫進 `.git/config`，建置期間任何程式碼都讀得到。
  - 結果是：任何一個相依套件（含遞移相依）被入侵，或日後加進來的測試／建置腳本有問題，就能拿這個 token 推 commit、改 tag、竄改 release。`workflow_dispatch`（`:11`）讓手動執行也拿到同樣的權限。
- **建議修法**：
  - Workflow 層級改成 `permissions: contents: read`，只在 `release` job 內宣告 `permissions: contents: write`。
  - 兩個 job 的 checkout 都加 `with: persist-credentials: false`。
  - 進一步可以把「建置」和「發佈」拆成「build job 產出 artifact（唯讀 token）→ release job 只下載 artifact 並上傳（寫入 token，不執行任何建置程式碼）」。

### F‑02 — Actions 以可變 tag 釘選 · **Medium**

- **位置**：`.github/workflows/release.yml:20`、`:23`、`:41`、`:44`、`:61`
- **在初步線索中**：是（§7 審查重點 2）
- **觸發情境與根因**：`actions/checkout@v6`、`actions/setup-dotnet@v5`、`softprops/action-gh-release@v3` 都是可以移動的 tag。其中 `softprops/action-gh-release` 是第三方 action，執行時手上就有寫入 token（F‑01）。上游 tag 被改指向惡意 commit 時（tj‑actions/changed‑files 事件就是這個模式），下次推 tag 就會在有寫入權限的情況下執行攻擊者的程式碼，可以直接竄改發佈的 zip。
- **建議修法**：三個 action 都改成以完整 commit SHA 釘選，並在行尾註解版本（`uses: softprops/action-gh-release@<sha> # v3.x.y`）。搭配 Dependabot（`package-ecosystem: github-actions`）自動提 PR 更新 SHA。

### F‑03 — 發佈包帶了 Magick.NET 8 個平台的原生庫 · **Medium**

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:73-75`（`RemoveProperties="RuntimeIdentifier;…"`）、`:77`（`**\*.*` glob）；`src/RSS_II_RGB.GifBakeHost/RSS_II_RGB.GifBakeHost.csproj:27`（`Magick.NET-Q8-AnyCPU`）
- **在初步線索中**：否
- **觸發情境與根因**：helper 是用 `RemoveProperties="RuntimeIdentifier…"` 建置成「與 RID 無關」的 portable 輸出。AnyCPU 套件在沒有 RID 時，會把 `runtimes\<rid>\native\*` 全部複製到輸出目錄，App 的 `**\*.*` glob 再把整個 `runtimes\` 帶進發佈包。工作目錄中的 `dist\gifbakehost\runtimes\` 實測：

  | RID | 大小 |
  | --- | --- |
  | win-x64（**唯一需要的**） | 23.8 MB |
  | linux-arm64／linux-musl-x64／linux-x64 | 33.0／39.1／36.9 MB |
  | osx-arm64／osx-x64 | 28.3／35.1 MB |
  | win-arm64／win-x86 | 21.0／19.4 MB |

  整個 `dist\` 約 267 MB，其中約 **212 MB 是不可能被用到的**（App 是 `win-x64` AOT，`Platforms=x64`）。CI 的 zip 也一樣。代價是下載量、解壓時間、防毒掃描時間，還有一大堆會被誤以為是程式一部分的 `.so`／`.dylib`。
- **建議修法**（擇一，改完需完整 rebuild 並檢查輸出）：
  1. 在 `RSS_II_RGB.GifBakeHost.csproj` 自己設 `<RuntimeIdentifier>win-x64</RuntimeIdentifier>` 與 `<SelfContained>false</SelfContained>`（.NET 8+ 指定 RID 不再隱含 self‑contained，但寫明比較清楚）。這樣 restore 也會帶 win-x64 target，可以避開 NETSDK1047。App 的 `RemoveProperties` 移除的是**全域** RID，不影響 csproj 內的設定。注意輸出路徑會變成 `bin\…\net10.0-windows\win-x64\`，F‑06 的 glob 要一起調整。SensorsHost 建議同步處理，順便把 apphost 固定成 x64。
  2. 或在複製 target 裡排除 `runtimes\**`，只保留 `runtimes\win-x64\**`。這比較脆弱，不建議。
  3. 加一個發佈後檢查（見 F‑08）：`runtimes\` 底下只能有 `win-x64`。

### F‑04 — AOT／trim 警告沒有任何把關；CI 只在推 tag 時才跑 · **Medium**

- **位置**：`.github/workflows/release.yml:7-11`（只有 `push: tags` 與 `workflow_dispatch`）、`:30-34`（JIT build／test）、`:53-54`（AOT publish，警告不擋）；`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:4-20`（沒有 `TreatWarningsAsErrors`／`WarningsAsErrors`）；`docs/ARCHITECTURE.md:114`（宣稱 "zero IL/trim warnings"）
- **在初步線索中**：是（§7 審查重點 1），但要修正一個前提：
  - `build-test` 的 JIT build **並不是完全看不到** AOT 問題。App 設了 `PublishAot=true`、Core／Windows 設了 `IsAotCompatible=true`，SDK 會在一般 build 時啟用 Roslyn 的 trim／AOT／single‑file analyzer，自己程式碼裡的 IL2026／IL3050 這類警告在 build 階段就會出現。
  - 真正**只有 publish 才會出現**的，是 ILC 的全程式分析警告：相依套件（Avalonia、CommunityToolkit.Mvvm、SkiaSharp…）產生的 trim 警告，預設由 `TrimmerSingleWarn` 合併成每個組件一條 IL2104／IL3053。
- **觸發情境與根因**：
  1. 兩層警告都不會讓建置失敗。哪天 ILC 冒出新警告（例如升級 Avalonia 或加了某個反射 API），release job 照樣出包，ARCHITECTURE 的「zero warnings」宣稱就靜默失效，等到使用者遇到 trim 掉的成員，才在執行期 `MissingMethodException`。
  2. Workflow 不在 push／PR 時觸發（README:144-147 說這是刻意的）。所以 main 上可能長時間是壞的，要等推了 `vX.Y.Z` tag 才發現失敗；這時 tag 已經公開，只能刪掉重推。
  3. 本機 `build_log.txt` 也看不到警告明細（見 F‑16），開發端同樣沒有可靠的把關。
- **建議修法**：
  - App csproj 加 `<WarningsAsErrors>$(WarningsAsErrors);IL2026;IL2046;IL2057;IL2067;IL2070;IL2072;IL2075;IL2087;IL2091;IL2104;IL3050;IL3051;IL3053</WarningsAsErrors>`，或乾脆全面 `TreatWarningsAsErrors=true`。ILC／ILLink 會沿用這組設定，但需要實際 publish 一次確認失敗行為符合預期。
  - 加一個 `on: pull_request`／`push: branches: [main, dev]` 的輕量 job，權限只給 `contents: read`，跑 `dotnet build` + `dotnet test`，並且**跑一次 AOT publish**（不上傳）。要省 CI 時間的話，AOT publish 可以只在 PR 跑。
  - 可以考慮設 `<TrimmerSingleWarn>false</TrimmerSingleWarn>`，讓相依套件的警告逐條列出，方便判斷。

### F‑05 — App 自己的 restore 不涵蓋 helper，README 的建置指令在全新 clone 上必定失敗 · **Medium**

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:51-53`、`:73-75`（`<MSBuild … Targets="Build">`，不含 Restore）；`README.md:131-140`；`.github/workflows/release.yml:48-51`（註解本身就承認要先 restore 整個 solution）；`build.ps1:206-210`＋`:194`
- **在初步線索中**：否
- **觸發情境與根因**：
  - SensorsHost／GifBakeHost 刻意不是 App 的 `ProjectReference`，所以 NuGet restore 的相依圖走不到它們。`dotnet run --project src/RSS_II_RGB.App` 或 `dotnet publish src/RSS_II_RGB.App …` 的隱式 restore 只會 restore App、Core、Windows。
  - 接著 `AfterTargets` 用 `<MSBuild Targets="Build">` 建置 helper，而 MSBuild task 不會幫你 restore，所以 `ResolvePackageAssets` 會因為找不到 `obj\project.assets.json` 報 **NETSDK1004**，建置失敗。
  - 全新 clone 照 README「Build from source」的第一條指令（`dotnet run`）就會壞；除非先跑過 `dotnet test RSS_II_RGB.slnx` 或在 VS 開過 solution，讓整個 solution 先 restore。
  - 同一個根因也影響 `build.ps1 -Mode Publish -SkipRestore`：腳本每次都先刪掉 bin/obj（`:194`），再跳過 solution restore，所以 publish 必定 NETSDK1004（見 F‑16）。
- **建議修法**（擇一）：
  1. 把 helper 加成 App 的 `ProjectReference`，設 `ReferenceOutputAssembly="false"`、`Private="false"`、`SkipGetTargetFrameworkProperties="true"`，並用 `UndefineProperties="RuntimeIdentifier;SelfContained;PublishAot;PublishTrimmed;PublishSingleFile"`（或 `GlobalPropertiesToRemove`）擋掉 AOT 屬性。這樣 restore 相依圖就會包含 helper，建置順序也由 MSBuild 管理。需要驗證 ILC 不會把 helper 拉進 AOT 圖。
  2. 或在複製 target 前先另外呼叫一次 `<MSBuild Projects="…" Targets="Restore" Properties="…;_HelperRestore=true" />`。加一個不同的全域屬性是為了強迫重新評估，避免 restore 後讀到舊的評估快取。
  3. 至少把 README 改成先 `dotnet restore RSS_II_RGB.slnx`。

### F‑06 — Helper 複製 glob 寫死子專案輸出路徑，路徑不同步時會靜默變空 · **Medium**

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:55`、`:77`（`..\<Helper>\bin\$(Configuration)\net10.0-windows\**\*.*`）；`:57-63`、`:79-85`（`Copy`）；`.github/workflows/release.yml:53-58`（publish 後沒有驗證就直接打包）
- **在初步線索中**：部分（§7 審查重點 3 只提到「過期檔案」，路徑不同步是新發現）
- **觸發情境與根因**：glob 假設 helper 的輸出一定在 `bin\$(Configuration)\net10.0-windows\`，但 `<MSBuild>` task 會把**父專案的全域屬性**傳給子專案（只移除了 `RemoveProperties` 列出的那幾個）。以下任何一種情況都會讓 helper 實際輸出到別處，glob 卻還是去讀固定路徑：
  - **全域 `Platform=x64`**：例如 IDE 的 solution platform 對應到 x64。所有專案都宣告 `<Platforms>x64</Platforms>`，SDK 預設的 `OutputPath` 就變成 `bin\x64\$(Configuration)\`。
  - **`dotnet build src/RSS_II_RGB.App -o <dir>`**：CLI 會設全域 `OutputPath`，被 helper 繼承，helper 直接建置到 App 的輸出目錄。
  - 將來啟用 `UseArtifactsOutput`／`ArtifactsPath`，或照 F‑03 建議幫 helper 設 RID（路徑多一層 `win-x64\`）。

  這時 glob 不是匹配到**空集合**，就是匹配到**上次留下的舊輸出**。空 item list 時 `Copy` 會成功且不報錯，所以：
  - 開發端：`sensorshost\` 不存在 → `SensorService` 只記一條 Warning「SensorsHost.exe not found」，音訊／指標效果默默停用。
  - 發佈端：CI 不檢查包內容，可能發出一個缺 helper 的 release。
  - 如果匹配到的是舊輸出，App 會帶著與目前 Core 合約（`SensorSample`、`.kbanim`）版本不一致的 helper 出貨（§8 合約風險）。
- **建議修法**：
  - 讓 helper 輸出到一個**由 App 指定、與全域屬性無關**的暫存目錄，例如 `Properties="Configuration=$(Configuration);OutDir=$(IntermediateOutputPath)helpers\sensorshost\"`；或改呼叫子專案的 `GetTargetPath`／自訂 target 取回實際 `OutDir`，用 `<Output TaskParameter="TargetOutputs" …/>` 接住，glob 以那個目錄為根。
  - 複製前加 `<Error Condition="'@(_SensorsHostFiles)' == ''" Text="SensorsHost build output not found" />`（GifBakeHost 同理），讓問題在建置時就爆出來。
  - CI 加發佈後驗證步驟（見 F‑08）。

### F‑07 — Copy 只增不刪＋`dist\` 預設不清，過期檔案累積 · **Low**

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:57-63`、`:79-85`（`Copy SkipUnchangedFiles="true"`，沒有對應的刪除）；`build.ps1:195-197`（只有 `-Clean` 才刪 `dist\`）、`:225`、`:231-237`
- **在初步線索中**：是（§7 審查重點 3）
- **觸發情境與根因**：helper 移除某個相依套件後，舊 DLL 會一直留在 `$(OutDir)sensorshost\`、`$(PublishDir)sensorshost\`、`dist\sensorshost\`。**實證**：`dist\sensorshost\` 裡有 `NAudio.dll`、`NAudio.WinForms.dll`、`NAudio.Asio.dll`、`NAudio.Midi.dll`、`NAudio.WinMM.dll`（時間戳 2026‑03‑13），但同目錄的 `RSS_II_RGB.SensorsHost.deps.json` 只列出 `NAudio.Core`、`NAudio.Wasapi`。這些是 commit `6779de2`「SensorsHost: drop NAudio WinForms dep」之前留下的。
  - 影響範圍：因為 `deps.json` 存在，host 不會載入沒列出的組件，所以**執行期無害**，只是體積和混淆。CI 是全新 checkout，release zip 不受影響；但只要有人手動把 `dist\` 打包，就會一起帶出去。
  - `build.ps1` 每次都會清 `src\**\bin`（`:194`），所以 bin 端通常乾淨；`dotnet build` 的日常開發迴圈則會累積。
- **建議修法**：
  - 複製 target 在 Copy 前先刪掉目標子目錄（`<RemoveDir Directories="$(OutDir)sensorshost" />`，只刪我們自己擁有的子目錄），或改用 `<Copy>` 之後比對 `deps.json`。
  - `build.ps1` 的 Publish 模式在 publish 前一律清空 `dist\`（`-Clean` 可以保留給「也刪 bin/obj 以外的東西」）。

### F‑08 — CI zip 不移除 `.pdb`，也不驗證包內容 · **Low**

- **位置**：`.github/workflows/release.yml:53-58`；對照 `build.ps1:244-253`（只有本機腳本會刪 `.pdb`、檢查 exe）
- **在初步線索中**：是（§7 審查重點 4）
- **觸發情境與根因**：
  - Native AOT publish 預設會把原生 `RSS_II_RGB.App.pdb` 複製到 publish 目錄；helper glob（`**\*.*`）也會帶上 `RSS_II_RGB.SensorsHost.pdb`、`RSS_II_RGB.Core.pdb` 等（`src\RSS_II_RGB.SensorsHost\bin\Release\net10.0-windows\` 實測有這些 `.pdb`）。CI 的 `Compress-Archive -Path publish/*` 會全部打包，和本機 `build.ps1` 的產物不一致，zip 也變大。
  - CI 也沒有檢查 `RSS_II_RGB.App.exe`、`sensorshost\RSS_II_RGB.SensorsHost.exe`、`gifbakehost\RSS_II_RGB.GifBakeHost.exe` 是否存在（對照 F‑06）。
- **建議修法**：
  - publish 加 `-p:DebugType=none -p:CopyOutputSymbolsToPublishDirectory=false`；helper 的 MSBuild 呼叫也加 `DebugType=none`，或在複製 glob 排除 `**\*.pdb`。
  - 打包前加一個 pwsh 驗證步驟：三個 exe 必須存在、沒有 `*.pdb`、`runtimes\` 底下只有 `win-x64`（F‑03），任一條不符就失敗。
  - `.pdb` 可以另外打成 symbols artifact 保存，方便日後分析 crash dump。

### F‑09 — 缺 .NET 10 Runtime 時 helper 靜默失敗；沒有 `RollForward` 策略 · **Low**

- **位置**：`src/RSS_II_RGB.SensorsHost/RSS_II_RGB.SensorsHost.csproj:9-16`、`src/RSS_II_RGB.GifBakeHost/RSS_II_RGB.GifBakeHost.csproj:11-18`（framework‑dependent，沒有 `RollForward`）；關聯 `src/RSS_II_RGB.App/SensorService.cs:44`、`:54`，`src/RSS_II_RGB.App/GifImportService.cs:184`、`:196`（屬 C／D 範圍，這裡只做交叉參照）
- **在初步線索中**：部分（§7 審查重點 4「helper 需要 .NET 10 Runtime 的使用者告知」）。README 的告知部分已經做到，見 §5 排除說明；這裡指出的是剩下的**執行期**問題。
- **觸發情境與根因**：
  1. 使用者沒有裝 .NET 10 Runtime 時，apphost 會把「需要安裝 .NET」的訊息寫到 **stderr** 後退出（console app 不會跳對話框）。
     - `SensorService.Start` 的 `Process.Start` 仍然會成功，接著記一條 Info「SensorsHost started.」（`:54`），pipe pump 則一直重連。使用者只會看到音訊／指標效果沒反應，日誌裡也沒有指出缺 runtime。
     - `GifImportService` 只重導 stdout（`:184`），stderr 的訊息會被丟掉，最後只顯示「No result from GifBakeHost.」（`:196`）。
  2. `runtimeconfig.json` 沒有 `rollForward`（`dist\gifbakehost\RSS_II_RGB.GifBakeHost.runtimeconfig.json` 實測只有 `"version": "10.0.0"`），預設是 `Minor`。只裝了 .NET 11（或之後版本）Runtime 的機器也會被判定為缺 runtime。
- **建議修法**：
  - Build 側（本區塊）：兩個 helper csproj 加 `<RollForward>LatestMajor</RollForward>`（或 `Major`），並在測試矩陣確認 NAudio／Magick.NET 在下一個大版本 runtime 上可以運作；或評估改為 self‑contained（體積換相容性）。
  - C／D 側（交給對應區塊）：`GifImportService` 也重導 stderr，並把 exit code `0x80008096`／`-2147450730`（找不到 framework）對應到可在地化的提示；`SensorService` 監看 helper 是否立即退出，記錄 exit code 並提示使用者安裝 runtime。

### F‑10 — `release` job 的 `if` 擋不住「在 tag 上手動 dispatch」 · **Low**

- **位置**：`.github/workflows/release.yml:6`、`:11`、`:38`
- **在初步線索中**：否
- **觸發情境與根因**：註解寫 "tag pushes only, not manual runs"，但條件是 `startsWith(github.ref, 'refs/tags/')`。在 Actions UI 用 `workflow_dispatch` 時可以選 tag 當 ref，這時 `github.ref` 就是 `refs/tags/vX.Y.Z`，release job **會執行**，並以那個 tag 重新建置、上傳（或覆蓋）release 資產。行為和註解、README 的描述不一致，可能在不經意間改掉已發佈的 zip。
- **建議修法**：條件改成 `github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v')`。

### F‑11 — 發佈包沒有附授權聲明 · **Low**

- **位置**：`.github/workflows/release.yml:56-58`、`build.ps1:231-237`（打包內容只有 publish 目錄）；`README.md`（沒有任何 license／third‑party 段落）
- **在初步線索中**：否
- **觸發情境與根因**：zip 重新散布了 Avalonia、SkiaSharp／HarfBuzzSharp（`libSkiaSharp.dll`、`libHarfBuzzSharp.dll`、`av_libglesv2.dll`）、CommunityToolkit.Mvvm、NAudio（MIT），以及 Magick.NET／ImageMagick（Apache‑2.0，要求附 LICENSE 與 NOTICE）的二進位。MIT 要求「在所有副本中保留版權與許可聲明」，Apache‑2.0 還要求附 NOTICE。目前 zip 連專案自己的 `LICENSE` 都沒有。
- **建議修法**：打包步驟一併放進 `LICENSE`、`README.md`，以及一份 `THIRD-PARTY-NOTICES.txt`（可以從 `project.assets.json` 列出套件與授權，或用 `dotnet-project-licenses` 這類工具產生後提交）。

### F‑12 — 沒有版本號注入 · **Low**

- **位置**：所有 `*.csproj`（沒有 `<Version>`）；`.github/workflows/release.yml:54`（publish 沒傳版本）
- **在初步線索中**：否
- **觸發情境與根因**：tag 是 `v1.2.3`，但 exe 和 helper 的 FileVersion／ProductVersion 永遠是 1.0.0.0（`deps.json` 實測 `RSS_II_RGB.Core/1.0.0`）。使用者回報問題時，無法從檔案或日誌判斷版本；Windows「內容 → 詳細資料」也看不出差異。
- **建議修法**：CI publish 加 `-p:Version=${TAG#v}`（pwsh 寫法：`$env:GITHUB_REF_NAME.TrimStart('v')`），或用 `Directory.Build.props` 搭配 MinVer／Nerdbank.GitVersioning；啟動時把版本寫進日誌（區塊 E）。

### F‑13 — 工具鏈與相依性未釘選 · **Low**

- **位置**：repo 根目錄（沒有 `global.json`、`Directory.Packages.props`、`packages.lock.json`、`nuget.config`）；`.github/workflows/release.yml:18`、`:25`、`:39`、`:46`（`windows-latest`、`'10.0.x'`）
- **在初步線索中**：否
- **觸發情境與根因**：
  - 本機 SDK 是 10.0.301（`build_log.txt:26`），CI 會拿到當下最新的 10.0.x；runner 映像的 VS 版本（AOT 連結器）也會漂移。發佈產物無法重現，某次 SDK 更新改變 ILC 行為時，也很難回溯。
  - 沒有 lock file，套件來源也沒有限定，遞移相依的解析沒有被記錄下來。
  - .NET 10 SDK 預設開啟 NuGetAudit，但 NU1901–NU1904 只是警告，不會擋下有已知 CVE 的套件；Magick.NET 是歷史上 CVE 頻繁的原生影像庫，而且直接處理不受信任的 GIF（區塊 D）。本次是離線靜態審查，**未查證** 14.14.0 目前有沒有已知漏洞。
- **建議修法**：
  - 加 `global.json`（`"version": "10.0.301", "rollForward": "latestFeature"` 或更嚴），CI 用 `global-json-file: global.json`。
  - 啟用 `RestorePackagesWithLockFile`，CI 用 `--locked-mode`。
  - 把 `NU1903;NU1904`（high／critical）列入 `WarningsAsErrors`；設 Dependabot 的 `nuget` 生態系定期更新 Magick.NET。

### F‑14 — 文件漂移 · **Low**

- **位置**：`CLAUDE.md:25`（"Avalonia UI 12"） vs `src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:28-33`（11.3.17）、`README.md:155`（"Avalonia 11 host"）；`CLAUDE.md:13`（指向 `tools/CLAUDE.md`，檔案不存在；`tools\` 底下只有 `ScopeIIProbe\`）
- **在初步線索中**：是（Avalonia 版本，§7 審查重點 5）／否（失效的 pointer）
- **觸發情境與根因**：CLAUDE.md 是 agent 與貢獻者的首要索引。寫 12 會誘導有人照 Avalonia 12 的 API 寫程式（11 → 12 有破壞性變更），或做錯誤的「升級」。失效連結則會讓「先看子樹 CLAUDE.md」這條規則（Rule 0）落空。
- **建議修法**：CLAUDE.md 的 Stack 改成 "Avalonia UI 11.3"；Rule 0 的範例改指向實際存在的檔案，或移除 `tools/CLAUDE.md` 例子。

### F‑15 — `${{ github.ref_name }}` 直接插值進 pwsh 指令 · **Low**

- **位置**：`.github/workflows/release.yml:58`
- **在初步線索中**：否
- **觸發情境與根因**：`${{ }}` 會在 shell 解析**之前**就做文字替換。Git refname 允許 `$`、`(`、`)`、`;`、`"`、`` ` `` 等字元，所以像 ``v1"; <cmd>; "`` 這樣的 tag 就會在 release job（持有寫入 token）裡執行任意 pwsh。能推 tag 的人本來就有 repo 寫入權限，所以實際風險低，但這是 GitHub 官方 hardening 指南明確列出的反模式，以後如果改成由其他事件觸發，風險就會放大。
- **建議修法**：
  ```yaml
  env:
    TAG: ${{ github.ref_name }}
  run: Compress-Archive -Path publish/* -DestinationPath "RSS_II_RGB-$env:TAG-win-x64.zip"
  ```
  並在 job 開頭驗證 `$env:TAG -match '^v\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$'`。

### F‑16 — `build.ps1` 的可靠性問題 · **Low**

- **位置**：`build.ps1:164-172`、`:193-198`；`:61-70`、`:208`、`:231-237`、`:265`、`:277`；`:23-24`、`:206`；`:250-252`；`:183-186`
- **在初步線索中**：否
- **觸發情境與根因**：
  1. **清除失敗被吞掉**（`:169-170` `-ErrorAction SilentlyContinue`，`:198` 不論結果都印「Clean complete」）。App 或 SensorsHost 執行中時，`bin\…\sensorshost\*.exe/dll` 被鎖住刪不掉，腳本照樣宣稱乾淨重建。後續是 MSB3027 copy 重試失敗，或在 `SkipUnchangedFiles` 下沿用舊檔。這是 §9「吞掉的錯誤」類型。
  2. **Transcript 抓不到 dotnet 輸出**：`build_log.txt` 實測只有 "Build succeeded in 25.3s" 一行摘要，沒有警告明細、沒有測試數量（`:30`、`:38`、`:47` 都是空行）。Windows PowerShell 5.1 的 `Start-Transcript` 不會完整記錄原生程式的 console 輸出，再加上 .NET 10 terminal logger 的游標控制，大部分內容都遺失了。這和 CLAUDE.md Workflow rules「inspect the actual build output」相違。
  3. **`-SkipRestore` 自相矛盾**（`:23-24` 寫「faster if already restored」）：每次都會先刪 obj（`:194`），所以從來不存在「already restored」的情況；Publish 模式下必定 NETSDK1004（見 F‑05）。
  4. Publish 後只檢查 SensorsHost（`:250-252`），沒有檢查 GifBakeHost；檢查不到時也不算失敗。
  5. `:185` 的 `exit 1` 在 transcript 啟動之後、`Stop-Transcript` 之前，transcript 不會正常關閉（小問題）。
- **建議修法**：
  1. 清除前先偵測 `RSS_II_RGB.App`／`RSS_II_RGB.SensorsHost`／`RSS_II_RGB.GifBakeHost` 程序並中止；刪除失敗改成 `-ErrorAction Stop` 並明確失敗。
  2. dotnet 指令加 `-tl:off` 並 `2>&1 | Tee-Object`／`| Out-Host`，或加 `-bl:build.binlog`、`-flp:logfile=…;verbosity=normal`，讓警告與測試結果完整落檔。
  3. 移除 `-SkipRestore`，或讓它同時跳過 `Remove-BinObj`。
  4. Publish 驗證改成「三個 exe 都必須存在，否則 `$exitCode = 1`」，與 F‑08 的 CI 驗證共用同一份清單。
  5. 早退路徑統一走結尾的 `Stop-Transcript`。

### F‑17 — `update_vendors.ps1` 追蹤未釘選的 `master` · **Low**

- **位置**：`vendor/update_vendors.ps1:44-50`（`Branch = "master"`）、`:110-119`（`fetch` + `reset --hard origin/master`）、`:11-13`（註解說「typically another local working repo」，實際是 GitHub URL）；關聯 `tools/ScopeIIProbe/ScopeIIProbe.csproj:28-31`
- **在初步線索中**：否
- **觸發情境與根因**：
  - 每次執行都會把 vendor 移到上游 master 的最新 commit，不可重現；區塊 A 用來對照協定格式的參考來源也會隨時間漂移，不同審查者看到的可能是不同版本。
  - `ScopeIIProbe` 直接複製並載入 vendor 裡的**預編譯** `hidapi.dll`，也就是「從未釘選的上游分支取得二進位並執行」，是一個供應鏈缺口。僅限 POC，不進入產品、也不在 slnx 裡，所以是 Low。
  - 另外，沒先跑 `update_vendors.ps1` 就建置 ScopeIIProbe 會因為 `hidapi.dll` 不存在而 MSB3030 失敗（預期行為，但沒有文件說明）。
- **建議修法**：表格改成 `Commit = "<sha>"`，腳本 `fetch` 後 `reset --hard <sha>`，升級時明確修改 SHA；註解改成反映 URL 來源；可以加 `--filter=blob:none` 或 `--depth` 減少 clone 量；`tools/ScopeIIProbe` 加 README 說明前置步驟。

### F‑18 — `AfterTargets="Build;Publish"` 與 `PublishDir` 條件的實際語意 · **Nit**（部分待驗證）

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:50`、`:60`、`:72`、`:82`
- **在初步線索中**：是（§7 審查重點 3「`Build;Publish` 兩次觸發的重複建置」）。查證後**大部分排除**，見 §5；這裡只記錄殘留的語意問題。
- **觸發情境與根因**：
  - MSBuild 的 target 在同一個 project instance 中最多只執行一次。`dotnet publish` 會先跑 Build，所以這個 target 是在 **Build 之後**就執行並複製到 `$(PublishDir)`，Publish 之後**不會再跑一次**。`;Publish` 實際上沒有作用，註解「after Build/Publish」容易讓人誤解。
  - `Condition="'$(PublishDir)' != ''"` 的用意是「只在 publish 時才複製到 PublishDir」。但 SDK 在評估階段會給 `PublishDir` 預設值（約為 `$(OutputPath)publish\`），所以條件幾乎恆為真，一般 `dotnet build` 也會把 helper 複製到 `bin\…\win-x64\publish\`。**待驗證**：本機產物中沒有看到 `publish\` 子目錄，但最近一次 solution build 是否實際建置了 App 無法從產物確認，需要用 `dotnet msbuild -getProperty:PublishDir` 或 binlog 確認。
- **建議修法**：拆成兩個 target。`AfterTargets="Build"` 只複製到 `$(OutDir)`；另一個 `AfterTargets="Publish"`（或掛在 `ComputeResolvedFilesToPublishList` 上，把 helper 檔案以 `ResolvedFileToPublish` 項目加入，讓 publish 管線自己複製）處理 publish。條件改用 `'$(_IsPublishing)' == 'true'`，或乾脆依附 publish 管線，不要猜 PublishDir。

### F‑19 — LocateHelper 的 dev fallback 永遠不會命中 · **Nit**

- **位置**：`src/RSS_II_RGB.App/SensorService.cs:88-89`、`src/RSS_II_RGB.App/GifImportService.cs:235-236`（C／D 程式碼，從 build 側提供佐證）
- **在初步線索中**：相關（區塊 C 線索「`baseDir.Replace("RSS_II_RGB.App", …)` 字串替換」）
- **觸發情境與根因**：本機產物顯示，App 即使不帶 `-r` 建置，輸出也一律在 `bin\Release\net10.0-windows\win-x64\`（`obj\` 底下也只有 `win-x64\`，RID 會從 `PublishAot` 與 x64 設定推斷出來）；helper 則因為 `RemoveProperties="RuntimeIdentifier"` 輸出在**沒有 RID 層**的 `bin\Release\net10.0-windows\`。所以 `Replace` 之後的路徑 `…\RSS_II_RGB.SensorsHost\bin\Release\net10.0-windows\win-x64\` 不存在，註解「App and SensorsHost share the bin/<cfg>/<tfm> layout」不成立，實際上靠的是第一個候選路徑（複製 target）。C 線索中的「字串多次出現」問題在實務上碰不到，但這段 fallback 本身就是死碼。
- **建議修法**：交給 C／D 刪除 fallback，或改成依 F‑06 的固定暫存目錄定位；build 側只要保證複製 target 一定會產出（F‑06 的 `<Error>`）即可。

### F‑20 — Helper 子目錄與 exe 名稱散落四處（規則 7，build 那一側） · **Nit**

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:58`、`:62`、`:80`、`:84`（`sensorshost\`、`gifbakehost\`）；`build.ps1:244`、`:250`；`src/RSS_II_RGB.App/SensorService.cs:87`；`src/RSS_II_RGB.App/GifImportService.cs:234`
- **在初步線索中**：部分（區塊 E 規則 7 線索涵蓋 C# 那一側；build 那一側是新發現）
- **觸發情境與根因**：部署佈局是 F（打包）與 C／D（定位）之間的隱性合約，但字串在 MSBuild、PowerShell、兩個 C# 檔各寫一次。只改其中一處（例如把子目錄改名）不會讓任何建置失敗，只會在執行期出現「not found」並靜默停用功能。
- **建議修法**：csproj 定義 `<SensorsHostSubDir>sensorshost</SensorsHostSubDir>` 等屬性供兩個 target 共用；C# 端集中到 `AppConstants`（E 的修法）；F‑08 的發佈後驗證清單使用同一組名稱，把這份合約變成 CI 會檢查的東西。

### F‑21 — csproj／腳本註解過期或規則編號錯誤 · **Nit**

- **位置**：
  - `src/RSS_II_RGB.SensorsHost/RSS_II_RGB.SensorsHost.csproj:4-7`：寫「Future non-AOT helper」「LibreHardwareMonitor」「Milestone 1 ships only a stub」，實際已實作 NAudio + NVML，沒有用 LibreHardwareMonitor；「CLAUDE.md rule 5/6」的 6 是日誌規則，不相關。
  - `src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:3`：「Native AOT trimmed (CLAUDE.md rule 1)」，rule 1 是語言規則，AOT 屬於 Stack／rule 5。
  - `build.ps1:11-12`：只提 SensorsHost，沒有提 GifBakeHost。
  - `.github/workflows/release.yml:48-49`：只提 SensorsHost。
- **在初步線索中**：否
- **建議修法**：同步更新註解，規則引用改成正確編號。

### F‑22 — AOT App 設了 `BuiltInComInteropSupport=true` · **Nit**（待驗證）

- **位置**：`src/RSS_II_RGB.App/RSS_II_RGB.App.csproj:15`
- **在初步線索中**：否
- **觸發情境與根因**：Native AOT 不支援內建（反射式）COM interop。這個開關是早期 Avalonia 範本為了 Win32 檔案對話框留下的；Avalonia 11 走 MicroCom／ComWrappers，不需要它。在 AOT 下它多半是無效設定，而且和「AOT‑safe、no reflection」（規則 5）的宣告不一致，容易讓人以為程式依賴內建 COM。
- **建議修法**：移除後完整 AOT publish，並實測檔案對話框（GIF 匯入的 `StorageProvider`）與系統匣仍然正常；確認 publish 輸出沒有新警告。

### F‑23 — CI 與 repo 衛生小項 · **Nit**

- **位置**：`.github/workflows/release.yml`（整份）；`tests/RSS_II_RGB.Core.Tests/RSS_II_RGB.Core.Tests.csproj:15`；`.gitignore`
- **在初步線索中**：否
- **內容**：
  - 沒有 `concurrency:`。同一個 tag 重推或連續推多個 tag 時，release job 可能並行，互相覆蓋資產。
  - 沒有 `timeout-minutes`（預設 360 分鐘）。
  - `dotnet test` 沒有 `--logger trx`，也沒有上傳測試結果 artifact，失敗時只能翻 log。
  - 引用了 `coverlet.collector` 卻從來沒有收集覆蓋率。
  - `.gitignore` 沒有排除 `.claude/settings.local.json`（本機設定，可能含個人路徑或權限設定；目前 repo 沒有 `.claude\` 目錄，屬於預防性建議）。
- **建議修法**：依序補上 `concurrency: { group: release-${{ github.ref }}, cancel-in-progress: false }`、`timeout-minutes: 30`、`--logger trx` + `actions/upload-artifact`（以 SHA 釘選）、`--collect:"XPlat Code Coverage"`（或移除 coverlet），以及 `.gitignore` 加 `.claude/settings.local.json`。

---

## 3. §8 跨區塊合約 — 區塊 F 側檢查點

| 合約 | F 側檢查結果 |
| --- | --- |
| `SensorSample` JSON／pipe（C→C→B） | 每個 helper 子目錄都帶**自己的一份** `RSS_II_RGB.Core.dll`（`dist\sensorshost\`、`dist\gifbakehost\` 實測都有），和 App AOT 內嵌的 Core 來自同一次建置，所以**正常流程下**合約版本一致。風險在 F‑06：glob 指到舊輸出時，helper 會帶舊版 Core 出貨，`SensorJsonContext` 的 schema 和 App 不一致，而且沒有版本欄位可以偵測（schema 版本欄位屬 C 範圍）。 |
| `.kbanim` v1＋`GifBakeResult`（D→D→B） | 同上，`GifBakeJsonContext` 與 `KbAnim` 格式靠「同一次建置」保持一致；F‑06／F‑07 是唯一可能打破它的建置路徑。 |
| **（隱性）Helper 部署佈局**（F→C、D） | 子目錄名稱與 exe 名稱沒有單一來源（F‑20）；複製結果是空的也不會失敗（F‑06）；dev fallback 失效（F‑19）。建議把它列為正式合約，寫進 `docs/ARCHITECTURE.md`，並由 CI 驗證（F‑08）。 |
| `IKeyboardDevice`、`KeyEvent`、`KeyboardProfile`、z‑band | 與建置無關，本區塊沒有檢查點。 |

## 4. §9 橫切審查面向 — 區塊 F 套用結果

| 面向 | 結果 |
| --- | --- |
| 規則 1（英文） | 符合。所有 csproj、腳本、workflow 的註解與訊息都是英文。 |
| 規則 2（Single instance）／3（Async） | 不適用於建置檔。間接相關：`build.ps1` 沒有偵測執行中的 App，見 F‑16‑1。 |
| 規則 4（平台抽象） | Core `TargetFramework=net10.0`（沒有 `-windows`），在專案層級擋下了 Windows API，符合。Windows 專案是唯一 `AllowUnsafeBlocks` 的專案，符合 README 描述。 |
| 規則 5（AOT‑safe） | App `PublishAot`＋`TrimMode=full`，Core／Windows `IsAotCompatible`，結構正確；但沒有警告把關（F‑04），還有一個可疑開關（F‑22）。Helper 刻意 non‑AOT，且未被 App 參考，符合設計。 |
| 規則 6（日誌路徑） | 不適用。`.gitignore` 的 `[Ll]ogs/` 不影響執行期路徑。 |
| 規則 7（Magic strings） | build 側的 helper 名稱散落（F‑20）。 |
| 規則 8（Vendor） | 符合：`.gitignore` 排除 `/vendor/*`、保留腳本，沒有 submodule。可重現性不足（F‑17）。 |
| 執行緒模型 | 不適用（建置檔沒有執行期執行緒）。CI 的 job 並行見 F‑23（`concurrency`）。 |
| 例外處理／裸 catch | `build.ps1:306` 的 `catch { }`（Stop‑Transcript）屬刻意的盡力而為，可以接受；`:169-170` 的 `SilentlyContinue` 屬「吞掉的錯誤」（F‑16‑1）；MSBuild 複製結果為空時不報錯，也是同一類（F‑06）。`update_vendors.ps1:125-128` 會收集失敗並 `exit 1`，處理得當。 |
| `IAsyncDisposable` 擁有權 | 不適用。 |
| 不受信任輸入 | CI：tag 名稱插值（F‑15）、第三方 action（F‑02）、NuGet 套件建置腳本可以接觸寫入 token（F‑01）、相依套件 CVE 不擋（F‑13）。本機：POC 載入未釘選的預編譯 DLL（F‑17）。 |
| 測試缺口 | CI 只跑 `RSS_II_RGB.Core.Tests`；**沒有任何發佈產物的 smoke test**。建議不動架構也能補的：①發佈後內容驗證腳本（exe 存在、沒有 pdb、只有 win-x64 runtimes），對應 F‑03／F‑06／F‑08／F‑20；②以一個小型 fixture GIF 呼叫 `gifbakehost\RSS_II_RGB.GifBakeHost.exe <request.json>`，驗證 stdout 的 `GifBakeResult` 與產出的 `.kbanim` 可以被 `KbAnim.Load` 讀回，從建置端驗證 D 的合約；③`RSS_II_RGB.SensorsHost.exe` 不帶 PID 啟動、連上 pipe、讀到第一筆 `SensorSample` 後結束（CI 沒有音訊裝置，只驗證 metrics）。 |

## 5. 初步線索查證與排除說明

| §7 審查重點／線索 | 結論 |
| --- | --- |
| 1. `build-test` 只做 JIT build，AOT 警告只在 release job 才會出現 | **部分成立，前提需修正**。Roslyn 層的 trim／AOT analyzer 在 JIT build 就會啟用（App 的 `PublishAot`、Core／Windows 的 `IsAotCompatible`），自己程式碼的 IL2026／IL3050 在 `build-test` 就看得到；只有 ILC 全程式分析的警告（含相依套件）需要 publish。兩者都不會讓建置失敗，這才是真正的問題 → F‑04。 |
| 2. Actions 以 tag 釘選；workflow 層級 `contents: write` | **成立** → F‑01、F‑02。 |
| 3a. `bin\$(Configuration)\net10.0-windows\**` glob 帶入過期檔案 | **成立**，有實證（`dist\sensorshost\NAudio.WinForms.dll` 等）→ F‑07；另外發現更嚴重的「路徑不同步時複製結果為空」→ F‑06。 |
| 3b. `Build;Publish` 兩次觸發的重複建置 | **大致排除**。MSBuild 的 target 在同一個 project instance 中最多執行一次，`dotnet publish` 時只會在 Build 後執行一次，Publish 之後不會重跑，所以 App 這邊不會重複建置 helper。至於 solution build 時「helper 以 solution 成員身分建置」與「由 App 的 MSBuild task 建置」兩條路徑：兩者的全域屬性（`Configuration`、solution 提供的 `Platform`／`CurrentSolutionConfigurationContents` 等）在一般情況下相同，MSBuild 會共用同一個 instance 與結果，不會重複建置；只有在 solution platform 對應不一致時，才可能變成兩個 instance 寫同一份 obj（低機率，未實測）。殘留的語意問題記在 F‑18。 |
| 4a. `.pdb` 移除只在 `build.ps1` 做，CI zip 沒做 | **成立** → F‑08。 |
| 4b. Helper 需要 .NET 10 Runtime 的使用者告知 | **文件面已排除**。README 在 Quick start（`README.md:29-31`）與 Requirements（`README.md:102-109`）都清楚說明需要 base runtime（不是 Desktop／SDK），也寫了缺少時的降級行為。剩下的執行期回饋與 `RollForward` 問題 → F‑09。 |
| 5. CLAUDE.md 寫 Avalonia 12，csproj 實際為 11.3.17 | **成立** → F‑14（README 寫「Avalonia 11」，是正確的）。 |
| （區塊 C 線索）`LocateHelper` dev fallback 字串替換 | 從 build 側補充：在現行輸出佈局（App 有 `win-x64\` 層、helper 沒有）下，這個 fallback **永遠不會命中**，「字串多次出現」在實務上碰不到，但整段是死碼 → F‑19（修法歸 C／D）。 |

---

*審查者備註：本報告所有結論都來自靜態閱讀與既有產物旁證；所有建議修法都需要依 CLAUDE.md Workflow rules 完整 rebuild（含一次 AOT publish）並檢查實際建置輸出後，才能視為完成。*
