# Dev Log

Append-only history, newest first. Each entry is `## <date> (<version or "no code change">) — <title> [TAG-DATE]`, and
says why, what changed, what was verified and what was not. A code comment cites the `[TAG]` and nothing more
([comment-rules.md](comment-rules.md)).

**Reading tip:** grep `^## ` for the index. When the file gets long, older entries move to
`archive/dev-log-<yyyy-mm>.md`, and this paragraph names the ranges.

> Current state is elsewhere: the design in [ARCHITECTURE.md](ARCHITECTURE.md), open issues and their order in
> [audit-control.md](audit-control.md). This file records what shipped.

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
