# Dev Log

Append-only history, newest first. Each entry is `## <date> (<version or "no code change">) — <title> [TAG-DATE]`, and
says why, what changed, what was verified and what was not. A code comment cites the `[TAG]` and nothing more
([comment-rules.md](comment-rules.md)).

**Reading tip:** grep `^## ` for the index. When the file gets long, older entries move to
`archive/dev-log-<yyyy-mm>.md`, and this paragraph names the ranges.

> Current state is elsewhere: the design in [ARCHITECTURE.md](ARCHITECTURE.md), open issues and their order in
> [audit-control.md](audit-control.md). This file records what shipped.

-----

## 2026-11-29 (unreleased) — The solution builds in parallel again; actions updated [CI-FIX-2026-11-29]

- **Helpers built twice (X-09):** the references removed properties, the platform among them, that the solution sets. Each
  helper was then built once for the solution and once for the app, at the same time and into the same files, and the
  first run of the workflow failed with CS2012. They remove what would change a helper's own output and no more;
  `build.ps1` passes no PublishAot, which the project has.
- **Actions:** the four proposals of Dependabot, with the commits compared to the official tags.
- **Not taken:** NAudio.Wasapi 3.3.0. It hides `IMMNotificationClient`, which the capture uses to follow the output device.
- **Verified:** on a clean checkout the failure came back, and is gone. Debug and Release solution, publish and
  Platform=x64, twice each, build no project twice.
- **Known:** `dotnet build -o` still builds Core and Windows twice, since the helpers must not share that folder.

-----

## 2026-11-29 (unreleased) — Tests of the controller, sessions, auto-start, audit group G11 [G11-UI-2026-11-29]

- **Seams (E-13, X-04):** the controller gets its keyboard, hook and session from outside, so its lifecycle has tests;
  the cleanup at exit is a function of its own with tests.
- **Sessions (E-16):** a session that is not the one at the computer leaves the keyboard to the one that is, and takes it
  back; the window says so. A remote connection counts as away.
- **Single instance (E-15):** the event exists before the instance is decided, so a second launch is never lost.
- **Auto-start (E-17):** ticked when this copy starts and the user has not turned it off in Windows; an entry whose program
  is gone is pointed here, one of another copy stays.
- **Window (E-21, E-24, E-25):** one zone editor; the status names the connected model; `--minimized` shows no window.
- **Constants (E-12).** **Not taken (E-23):** the settings read and the log stay synchronous, for the reasons in the table.
- **Verified:** 22 tests added, 329 of 329 pass, four times; five deliberate breaks of the controller each fail them. Old
  and new driven on isolated AOT copies: a second launch during the start was lost 11 of 12 times, now 0; `--minimized`
  showed the window for 175 ms, now never; the editor opened twice gave two windows, now one. The real build ran on the
  keyboard, with the settings and the auto-start entry unchanged.
- **Not verified:** two users logged on at once, and a remote session.

-----

## 2026-11-29 (unreleased) — Build, package and release, audit group G10 [G10-BUILD-2026-11-29]

- **Helpers (F-05, F-06, F-07, F-18, F-20):** `src/HelperPrograms.targets` builds them as references that are not linked,
  asks them where their output is, fails when one is missing and removes what is stale. A fresh clone builds.
- **Package (F-08, F-11):** `tools/package.ps1` adds the licences, made from the packages in use, and refuses symbols,
  other platforms and missing programs. The local script and the workflow share it.
- **Release workflow (F-01, F-02, F-10, F-15, F-23):** the job that runs code cannot write; the one that writes runs no
  code and no third-party action. Actions are pinned by commit. When it runs is unchanged: a tag, or by hand.
- **Version (F-12):** from the date tag, shown by Windows and logged at the start. Another form of tag fails.
- **Toolchain (F-04, F-13, X-02, F-17, F-22):** the SDK and the vendored commit are pinned; trim and AOT warnings and
  serious advisories are errors; Dependabot proposes updates. No lock files: the AOT compiler's version follows the SDK's.
- **build.ps1, build.cmd (F-16, X-08):** they stop when they cannot clean or a program of the folder runs, log what dotnet
  prints, and work from any folder.
- **Verified:** on a clean copy, the workflow's steps with a tag (restore, build, 307 tests, publish, package); a clean
  checkout failed with NETSDK1004 before; five output layouts; a stale file, a locked file, a running program, a missing
  helper, a bad tag, reflection in a build and in a publish with the analyzers off. actionlint passes. The AOT file dialog
  and the tray work.
- **Not verified:** the workflow on GitHub.

-----

## 2026-11-29 (unreleased) — The main window shows what applies, and that there is more [UI-LENGTH-2026-11-29]

- **Asked by the maintainer:** how to let users see that the window is long and scrolls. At its default size it showed 59%
  of its content, with a scroll bar that shrank to a line and nothing cut off at the bottom edge.
- **Settings follow their choice:** colour for Solid and Breathing, the import for GIF, layout, bars and sensitivity for
  the audio overlay, each below what it belongs to. The sensitivity also shows for an audio zone, and the GIF part when
  the stored animation cannot be read, whose message would be hidden otherwise.
- **More below:** the scroll bar stays, and a fade with a button covers the bottom edge until the end is reached.
- **Not taken:** a hint label per choice, since the settings now appear where the hint would have pointed.
- **Verified:** 9 tests added. Driven on an isolated AOT copy: at the default size (height 680, 640 before) the default
  content fits whole; Solid shows 86%, GIF 92%, audio 81%; the button goes to the end and disappears there.
- **Not verified:** the light theme, and other display scalings.

-----

## 2026-11-29 (unreleased) — GIF import, audit group G9 [G9-GIF-2026-11-29]

- **Library (X-01, F-03):** Magick.NET-Q8-x64 15.1.1 for the 14.14.0 of eight platforms. The NuGet advisories are gone, and
  `dist` is 69 MB, about 270 before. The maintainer chose to keep the helper over a decoder of our own.
- **Untrusted input (D-02, D-03, D-04):** the helper checks the signature and the canvas before the library sees the file;
  a policy lets it read GIF and write PNG alone; 4096 pixels, 2 GB, no disk cache; 60 s, after which it is ended. The
  preview comes from the helper, so the app decodes no GIF.
- **Helper runs (D-14, D-17, D-18, D-11):** the request goes over standard input and nothing lies in the temporary folder;
  the helper writes new files alone; a missing helper or runtime is named. `IHelperRunner` is the seam.
- **Import (D-01, E-10, D-05, D-10, D-20):** one at a time, never an exception to the window, a cancel button, and the
  causes in both languages.
- **`.kbanim` (D-06, D-07, D-08, D-15, D-16, D-22):** exact parsing, limits of the format in the constructor, asynchronous
  loading, replaced by a move. An unreadable one is said so and the base effect becomes Rainbow instead of a dark
  keyboard. An animation starts at its first frame and goes on across a rebuild.
- **Crop (D-12, D-13, D-19, D-21):** whole-pixel rectangles keep the grid's aspect, from the profile; the left button
  alone; a lost capture ends a drag; delays up to 10 ms play at 100.
- **Verified:** 36 tests added, 298 of 298 pass, most with the real helper. Before and after: a PNG and an SVG named .gif
  were decoded, now refused; a 20 000 x 20 000 GIF took 28 s, now 0.2 s and "too large". The bake of a 400-frame GIF is
  byte-identical to the old helper's. The whole flow was driven on an isolated AOT copy: import, crop, failures, backing
  out, cancelling a bake, restart, a damaged animation. The maintainer's own animation still loads.
- **Confirmed by the maintainer:** an import by hand, with the file picker and dragging in the crop window.

-----

## 2026-11-29 (unreleased) — Keyboard device and layouts, audit group G8 [G8-DEVICE-2026-11-29]

- **I/O (A-01, A-12, A-18):** overlapped, with a limit of 300 ms for a query and 1 s for a frame. A keyboard that does not
  answer is opened without its info; one that takes no data throws, which the engine treats as lost.
- **Queries (A-09, A-15):** reports that do not repeat the command and the query are passed over. The flash write, which
  nothing called, is gone. A command and a frame do not mix.
- **ISO (A-04, A-14):** the factory reads the layout id and picks the profile. The ISO table is generated from the vendor
  data; the same script gives the ANSI table back line for line. The vendor's rule is used: the audit's own proposal, a
  warning unless the language is 17, would have fired on this keyboard, which reports 116. Tables are checked when made.
- **Zones (X-05):** stored by key id. The older form by LED index is read and converted.
- **Exit (X-03):** the keyboard is left on the firmware's colour cycle, as the maintainer chose; nothing is written to its
  flash.
- **Interop and constants (A-08, A-13, A-16):** `BOOLEAN` returns, one source for library names and ids, and the Scope II
  numbers out of the family's constants.
- **Verified:** 29 tests added, 262 of 262 pass; a pipe stands in for a keyboard that is silent, takes no data or goes
  away. Real keyboard: the write speed is the same (62.4 frames a second, 16.0 ms each, before and after), the app runs
  at about 32 FPS, the replies repeat the command, and the in-use case still works. Settings byte-identical.
- **Not verified:** an ISO keyboard, and a firmware that really hangs. The colour cycle was confirmed by the maintainer.

-----

## 2026-11-29 (unreleased) — Keyboard hook and scan codes, audit group G7 [G7-HOOK-2026-11-29]

- **Scan codes (A-02):** Num Lock is the extended 0x45 and Pause the other one. Pause lit Num Lock, and Num Lock nothing.
- **Hook (A-03, A-05, E-18, A-06):** every 5 s the hook thread compares the system's last input with the hook's last call
  and puts in a new hook when in doubt. A refused hook fails `StartAsync`; the controller logs it and the keyboard stays
  lit. An exception of a subscriber no longer leaves the unmanaged callback.
- **Less of it (A-11, A-17):** the hook is installed while the Reactive overlay is on and a keyboard is driven, not
  always. Injected input is ignored, so a password manager that types does not show its keys. `KeyEvent.KeyId`, which
  nothing read and which read as Esc for a key without an LED, is gone.
- **Verified:** 4 tests added, 233 of 233 pass. Against the real system hook: removed behind its back it is renewed after
  5.3 s; injected keys raise no event; 20 restarts. Isolated AOT copy: 11 quick toggles of Reactive end with one hook, and
  the exit removes it. On the real keyboard, with Reactive off, no hook is installed. Settings byte-identical.
- **Not reproduced:** A-03. The hook thread was held beyond the timeout 12 times, and Windows 11 kept the hook; presses in
  that time were lost. The watchdog stays for the documented case. Raw Input, the audit's other proposal, was not taken.
- **Not verified:** a hook that Windows refuses.
- **Confirmed by the maintainer:** Num Lock, Pause and Scroll Lock by hand; the spectrum with music, the fade after it stops, and switching the output device away
  from the USB DAC and back (G6); the star fade and the first frame (G4).

-----

## 2026-11-29 (unreleased) — Audio capture, audit group G6 [G6-AUDIO-2026-11-29]

- **Analysis (C-13, C-04):** `Core/Audio/AudioAnalyzer`, with its own FFT. Two windows: 4 times the length for bands too
  close for the short one, and every band owns its bins. Smoothing and gain are in seconds, so they no longer change with
  the sample rate. Samples that are not finite count as silence; PCM 16, 24 and 32 are read, other formats refused.
- **Capture (C-05, C-11, C-12, C-20, C-23):** a request counter, so one that comes during a rebuild is not lost; a device
  that plays while no data comes is rebuilt; every attempt delays the next (250 ms doubling to 30 s) until a capture
  lasts 5 s; a failed start releases what it made; the default device of the console role alone counts.
- **Isolation (C-10, C-06):** one worker thread owns the audio objects, so a slow device does not hold up the metrics. A
  worker that hangs for 20 s ends the helper, and the app starts another. Without data the analyzer is fed silence.
- **Comments (C-24):** the helper's csproj and ARCHITECTURE.
- **Verified:** 50 tests added, 229 of 229 pass (tones in every band at eight sample rates, the fade time, abnormal
  samples). On the real 192 kHz USB output, a quiet tone: at 50 Hz bands 0-7 were one value (0.35) and gone after 0.2 s;
  now eight values with the peak in band 1 (50 Hz) and 2 (60 Hz), and 0.04 after 0.5 s. The AOT build runs on the real
  keyboard; settings byte-identical.
- **Not reproduced:** C-06. On this PC the old levels faded after the stream was closed.
- **Not verified:** power-cycling or switching the USB DAC, an exclusive-mode player, a driver that hangs, and how the
  new spectrum looks with music.

-----

## 2026-11-29 (unreleased) — Sensor pipe and helper, audit group G5 [G5-SENSORS-2026-11-29]

- **Roles turned round (C-07, C-08, C-02):** the app is the pipe's server (`SensorHelperFeed`). Each start of the helper
  gets a random pipe name, the pipe admits the current user, and the peer must be the process just started.
- **Supervision (C-01, F-09, C-14):** a helper that ends, hangs (10 s of silence) or does not connect is started again,
  1 s doubling to 60 s. A missing .NET runtime is named in the log and not retried; both helpers now roll forward to a
  newer major runtime. A job object ends the helper with the app, and a helper without its app ends by itself.
- **Data (C-03, C-09, C-21):** values expire (metrics 3 s, audio 0.5 s), an empty sample clears one, every sample is
  validated, a line is bounded. The kinds have fixed numbers, and app and helper compare a protocol version. `CpuTemp`,
  which nothing measured, is gone; an old zone that used it becomes Rainbow.
- **Helper (C-15, C-18, C-19, C-25):** one write per tick, paced by due time; metrics only when they change. NVML is
  loaded by full path, starts anew after a lasting failure, and reads the GPU that drives a display.
- **Verified:** 30 tests added, 179 of 179 pass; the feed's run real processes and pipes. Before and after on an isolated
  AOT copy: a killed helper stayed away, now it is back; a missing runtime gave timeouts for ever, now one clear line.
  30.2 audio samples and 1.0 of each metric a second (the audit reckoned about 21 of each before). AOT build on the real
  keyboard: the exit takes 0.5 s and leaves no helper. Real settings byte-identical.
- **Not reproduced:** C-02. The old client used about 16 ms of CPU in 9 s; the report had inferred a busy wait.
- **Not verified:** two users' sessions, several GPUs, an old NVIDIA driver, a driver update while running.

-----

## 2026-11-29 (unreleased) — The tray icon was gone on Avalonia 12 [TRAY-ICON-2026-11-29]

- **Reported by the maintainer:** after closing or minimising the window there was no tray icon, so no way to bring the
  window back by the tray or to exit.
- **Cause:** the upgrade to Avalonia 12.2 [ENV-REFRESH-2026-11-29]. On 11 a `TrayIcon` made its native icon when it was
  constructed; on 12.2 it does when the application lists it (`TrayIcon.SetIcons`). It compiles without it, and the
  published list of breaking changes does not name it.
- **Why it passed:** the checks of the upgrade and of G1 never looked at the icon. "Tray exit" in the G1 entry was the
  exit handler called by a timer, not the menu.
- **Verified:** on an isolated AOT copy, before: the shell knows no icon. After: an icon after X and after minimise, a
  click shows the window, and the menu's Exit ends the process and its helper. Also driven there on Avalonia 12: the
  effect list, the brightness slider (41 steps, the last one saved), the zone editor, and a session end with it open.
- **Not verified:** the GIF crop window and the colour picker.

-----

## 2026-11-29 (unreleased) — Render engine and compositor, audit group G4 [G4-RENDER-2026-11-29]

- **Engine (B-01, B-02, B-06, B-11):** the pending stack is taken with one exchange. A layer that throws is left out of
  the frame and logged (throttled), and the loop goes on; the audit proposed removing it until the next rebuild, but a
  skipped layer comes back by itself. A key-down more than 1.1 s after the last one is a new press, so a lost key-up
  costs nothing. The first frame is the real stack and not a black one.
- **State (B-04, E-22, E-09):** stars, key fades and ripples carry over when the stack is rebuilt. The window's settings
  reach the controller as one immutable `ControllerConfig`, under one lock; an equal one rebuilds nothing. The audit's
  remark that a GIF restarts is wrong: it reads the engine's clock.
- **Starlight overlay (B-05):** a new `Alpha` blend mixes each star with the base by its intensity. Under `Over` a star
  appeared and died through near-black.
- **Audio bands (B-10):** a source with more bands than the layers use is averaged, not cut off.
- **Small (B-12 to B-17):** stable z-order; `FrameAt` by binary search over a long total; the star draw never falls back
  to an illegal key; `Rgb` is defined outside its ranges; comments and ARCHITECTURE follow the code.
- **Verified:** 24 tests added, 149 of 149 pass; 12 of them failed on the code before. A star over a bright base: darkest
  key at least 100 of 255 (near 0 before), no jump over 60 per 10 ms (150 before). AOT build on the real keyboard with
  every overlay on: no error, about 32 FPS. The real settings are byte-identical.
- **Not verified:** how the star fade and the first frame look on the keyboard, and the B-01 race, which has no test.

-----

## 2026-11-29 (unreleased) — Logging, audit group G3 [G3-LOGGING-2026-11-29]

- **Sink (E-06, E-11):** each process logs to its own folder (`Logs\App`, `Logs\SensorsHost`). `Log` never throws, reopens
  after a failure, and a rotation that fails is retried; the active file starts over at twice its size, so the disk use
  stays bounded. The app does not remove the loose files an older version left.
- **Repeated failures (E-19, C-16):** `FailureLog` logs a failure in full once, then at powers of two. A keyboard that
  cannot be connected is retried after 2 s, doubling to 30 s; "disconnected" is logged for a connection that existed.
- **In use (A-10):** `FindAsync` throws `KeyboardInUseException`, which is logged and shown in the window. On the real
  keyboard an exclusive holder refuses even the open that reads the usage, so that open reports it too.
- **Where nothing was logged (C-16, D-09):** the sensor helper, the pipe feed, the GIF import and the animation load.
- **Verified:** 10 tests added, 125 of 125 pass. Isolated copy with a keyboard that never answers, 40 s: before, 20 errors
  with stack traces and 20 "disconnected" lines; after, 3 errors and none. AOT build on the real keyboard, held by
  another process: the window says so, and it connects when the holder lets go. Settings byte-identical.
- **Not verified:** a full disk, and the GIF log lines (no GIF was imported).
- **A trap:** Bash here runs inside the Claude app's package, where AppData writes go to a private copy under
  `Packages`. PowerShell sees the real folder; check AppData from there.

-----

## 2026-11-29 (unreleased) — Settings validation and crash loops, audit group G2 [G2-SETTINGS-2026-11-29]

- **Invalid values (E-03, E-04, E-20):** the settings are normalized on load (nulls, non-finite and out-of-range numbers,
  colours, key indices, zone count) and a change is logged. An unknown enum value costs only itself. Thresholds are not
  sorted: an unusual order is the user's.
- **Saving (E-05):** a background writer, at most one write per 400 ms, through a temporary file moved over the old one,
  flushed on exit. An unreadable file is set aside as `settings.json.corrupt-<time>`; one that cannot be opened is never
  replaced, and that session does not save. Failures are logged.
- **Layers (B-03, B-08, B-09, E-04, E-26):** a key mask ignores impossible indices; compositor, frame and profile sizes
  are checked against each other; the metric overlay checks its cells and thresholds; a failed rebuild is logged and the
  engine keeps its layers; a setup holds 256 zones.
- **Tests:** a new App test project; 38 tests added, 115 of 115 pass.
- **Verified:** twelve settings files on an isolated copy with a fake keyboard, before (JIT) and after (AOT). Before: six
  crashed at every start, two reconnected every 2 s, and an unknown effect or a truncated file lost the zones. After: all
  start and connect once, the unknown effect keeps the zones, and the truncated file is kept. The AOT build ran on the
  real keyboard and left the real settings byte-identical.
- **Not verified:** a power loss during a write, and a slider drag by hand.
- **Left open:** X-05 (zones stored by LED index), split from E-26.

-----

## 2026-11-29 (unreleased) — Shutdown and lifecycle, audit group G1 [G1-SHUTDOWN-2026-11-29]

- **Session end (E-01):** closing the window is cancelled only when the user closes it. On Avalonia 12 a logoff arrives
  as `ApplicationShutdown` and only a shutdown or restart as `OSShutdown`, so the test is for `WindowClosing` and not
  against `OSShutdown`. Nothing irreversible runs before the shutdown is certain.
- **Cleanup (E-02, C-17, E-14):** it moved from an `async void` `ShutdownRequested` handler to `Exit`, with a bounded
  wait (3 s). `Shutdown()`, which the tray's Exit calls, never raises `ShutdownRequested`, so that path cleaned up
  nothing. Disposal is idempotent, and `Program` owns the log sink.
- **Unhandled exceptions (E-07):** AppDomain, unobserved-task and UI-dispatcher handlers write to the log. A faulted
  keyboard lifecycle is logged and restarted.
- **Lifecycle (E-08, B-07, E-27, A-07):** the lifecycle task alone owns the device, hook and engine; the engine's token is
  linked to it and made first. The engine does not dispose the device. The hook can be restarted, and a cancelled start
  no longer leaks its thread. The audit's "refuse a second hook instance" was not taken: until a failed hook is
  non-fatal (A-05), refusing would keep the keyboard from connecting.
- **Verified:** on an isolated copy (own mutex, pipe and folders, fake keyboard), before and after. `WM_QUERYENDSESSION`
  answered 0 and left a zombie without tray or engine; now it answers 1 and the process ends, for logoff and shutdown.
  Tray exit stops the engine and helper. A UI exception and a lifecycle fault reach the log, and the latter reconnects.
  An exit during a 7 s device query ends without a timeout. Hook: 20 restarts and 200 cancelled starts, none leaked. The
  AOT build drove the real keyboard (fw 01.00.13, about 32 FPS) and ended cleanly on the session-end message. 77 of 77 tests.
- **Not verified:** a real Windows logoff or restart (the messages were sent to the process), and unplugging during exit.
- **Left open:** X-03 (the keyboard keeps its last frame after exit) and X-04 (no App or Windows test project).

-----

## 2026-11-29 (no source change) — Avalonia 12, xUnit 4, uv, comment gates, audit control table [ENV-REFRESH-2026-11-29]

- **Why:** the environment is brought up to date before the fixes of the 2026-11-28 audit start. No `.cs` or `.axaml`
  file under `src/` or `tests/` changed.
- **Avalonia 11.3.17 → 12.2.0**, the last stable 12. SkiaSharp (3.119.4) and HarfBuzzSharp (8.3.1.3) are left to flow
  from Avalonia.Skia and Avalonia.HarfBuzz: NuGet's newest SkiaSharp is 4.158.0, which Avalonia 12.2.0 is not built
  against. `Avalonia.Diagnostics` is removed: it has no version 12 and nothing called `AttachDevTools`.
  CommunityToolkit.Mvvm 8.4.0 → 8.4.2.
- **Tests:** xunit.v3 3.2.2 → 4.0.3, xunit.runner.visualstudio 3.1.4 → 4.0.1, Microsoft.NET.Test.Sdk 17.14.1 → 18.12.0.
  `global.json` selects Microsoft.Testing.Platform, which xunit.v3 4 needs on the .NET 10 SDK; the command is now
  `dotnet test --solution RSS_II_RGB.slnx` (build.ps1, the workflow and README follow). `coverlet.collector` is removed:
  it is a VSTest data collector and does nothing under that runner.
- **Python:** `pyproject.toml`, `uv.lock` and `.python-version` (3.12). The repo tracked no Python before, and neither
  `build.ps1` nor `build.cmd` nor the vendor script calls it, so no build script was broken. The tools import the
  standard library only, so no package of the old global set is needed here.
- **Comments:** [comment-rules.md](comment-rules.md) and its gates are ported from UE5CEDumper, with the C++ / Lua / CE
  parts left out and a plan-wording rule and a CLAUDE.md-rule check added. Baseline: 5 grandfathered lines in 4 files.
- **Audit:** [audit-control.md](audit-control.md) tracks the 132 findings plus X-01 (Magick.NET advisories) and X-02
  (SDK not pinned). F-14 is closed by this entry.
- **Verified:** full clean rebuild through `build.ps1 -Mode Publish -Clean`: 0 errors, 75 of 75 tests, no IL / AOT / AVLN
  warning; the remaining warnings are Magick.NET's NU1901 / NU1902. `RSS_II_RGB.App.exe` is 22.6 MB.
- **Not verified:** the app was not launched on Avalonia 12 (an instance was running), and the release workflow was not
  run. E-01 and E-02 describe Avalonia 11 lifetime behaviour and need re-checking on 12.
