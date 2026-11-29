# CLAUDE.md

> **Minimal index.** Detailed specs, history, and rules live elsewhere — this
> file points to them.

## Rule 0 — Minimalism

This file follows the **minimalism principle**. Anything that needs more than
one line of context belongs in a referenced doc, not here. Before treating
this file as the source of truth, always check:

- [`docs/`](docs/) — architecture, format specs, policies
- Sub-tree `CLAUDE.md` files, where a folder has one
- `README.md` in each folder (e.g. [`tools/README.md`](tools/README.md))

If a rule grows past one or two lines, move it to a referenced doc and leave a
one-line pointer here.

## Project

Strix Scope II RGB display. 

## Stack

- **App / UI**: Avalonia UI 12 on .NET 10, published as Native AOT trimmed binary
- **Tests**: xUnit v3 on Microsoft.Testing.Platform (C#); run `dotnet test --solution RSS_II_RGB.slnx`
- **Tools**: Python through uv

## Mandatory rules

1. **Language**: code, comments, and source UI strings in English. UI is localized at runtime (English + Traditional Chinese) from the OS display language — strings in `App/L.cs`, language picked via `Core/Localization`.
2. **Single instance**: UI uses a Mutex.
3. **Async everywhere**: all I/O, IPC, alerts are async.
4. **Platform abstraction**: any OS-specific call (P/Invoke, registry, OS commands) goes through an interface in the `Core` project. `Core` itself contains no platform-specific code.
5. **AOT-safe C#**: no reflection-based APIs. Source generators only (`[JsonSerializable]`, `[ObservableProperty]`, etc.).
6. **Logs**: `%LOCALAPPDATA%\RSS_II_RGB\Logs\`. 4-file rotation, 8 MB max each. Root `Logs/` has only subfolders, no loose files.
7. **Magic strings**: one centralised file per project, well-commented.
8. **Vendor deps**: cloned into [`vendor/`](vendor/), never git submodules. `vendor/<name>/` is **read-only**
9. **Comments**: say WHY; never restate code, enumerate, claim uniqueness, keep plan wording, cite line numbers or record history — [`docs/comment-rules.md`](docs/comment-rules.md).
10. **Python**: only `uv run python <script>` (`uv run --with <pkg>`, `uv add`); never a global `python` / `python3` / `py` / `pip`.
11. **Packages**: never pin SkiaSharp / HarfBuzzSharp directly; their versions flow from Avalonia.

## Workflow rules

- **Build verification**: after code changes, fully rebuild and inspect the actual build output before claiming success.
- **Refactoring**: when asked to refactor/rename, change the code (move files, update imports, rename classes) — not just docs.
- **Debugging**: verify fixes against actual memory layout / data structure; if the first attempt fails, re-examine fundamental assumptions before iterating.
- **Gates**: before a commit, run `uv run python tools/check_all.py`.
- **Dev log**: every shipped change gets an entry at the top of [`docs/dev-log.md`](docs/dev-log.md).
- **Audit fixes**: one group of [`docs/audit-control.md`](docs/audit-control.md) at a time, updating its rows; stop after each group.
- **PRs**: before `gh pr create`, run `git status` and `git log --oneline -5`; resolve any divergence.

## Pointers

- [`README.md`](README.md) — what the app is, features, requirements, build/run/publish, solution layout.
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — design: software render loop, layered compositor, platform abstraction, AOT, the non-AOT `SensorsHost` IPC seam.
- [`vendor/`](vendor/) — read-only dependency clones (rule 8); recreate with `vendor/update_vendors.ps1`.
- [`docs/audit-control.md`](docs/audit-control.md) — state and fix order of every audit finding and open issue.
- [`docs/dev-log.md`](docs/dev-log.md) — what shipped, newest first.
- [`tools/README.md`](tools/README.md) — the gates and how to run Python here.
