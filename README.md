# RSS_II_RGB — Strix Scope II RGB

A lightweight, focused RGB controller for the **ASUS ROG Strix Scope II**
keyboard — a simpler alternative to Armoury Crate / OpenRGB. It treats the
keyboard as a 107‑pixel display and renders smooth software effects (including a
**Wave** the firmware itself can't do), reactive keypress lighting, an audio
spectrum, and system‑metric bars — all streamed live to the keyboard.

It runs quietly in the **system tray** and keeps your lighting on in the
background.

## Supported keyboards

| Keyboard | PID | Status |
| --- | --- | --- |
| ROG Strix Scope II **RX** | `0x1AB5` | ✅ Built & hardware-verified (ANSI/US, fw `01.00.13`) |
| ROG Strix Scope II **NX** | `0x1AB3` | ✅ Detected — identical 107‑LED layout, but **untested on hardware** |

Other ASUS / Razer / etc. keyboards are **not** supported (different layouts or a
different vendor protocol entirely). See [Notes & limitations](#notes--limitations)
if you have a second keyboard from another brand connected.

## Download & run

1. Grab the latest `RSS_II_RGB-vX.Y.Z-win-x64.zip` from the
   [**Releases**](../../releases) page and unzip it anywhere.
2. **Close Armoury Crate / OpenRGB first** — only one app can control the
   keyboard at a time.
3. Run `RSS_II_RGB.App.exe`. The lighting is a self-contained native build — no
   .NET install needed. (The audio + system‑metric features use a small helper
   that needs the .NET 10 Runtime; see [Requirements](#requirements).)

The app starts in the system tray. **Closing or minimising** the window hides it
to the tray (your lighting keeps running); **right‑click the tray icon → Show**
to bring it back, or **Exit** to quit. Launching the app again simply surfaces the
already‑running window.

It **auto‑detects the keyboard**: if it isn't found at launch (or you unplug it),
the app keeps polling and **reconnects automatically** when the keyboard is back —
no restart needed. The status line shows whether it's connected or searching.

## Using the app

- **Effect** — pick a base look for the whole keyboard: Off, Solid, Breathing,
  Rainbow, Wave, or **GIF** (see below). Set its **Colour** and **Brightness**.
  Brightness dims the **base effect only** — the overlays below (Starlight, audio,
  reactive, metrics) stay at full visibility on top, so you can run a dim base and
  still read the keycaps while bright stars twinkle over it.
- **GIF animation** — **Import GIF…**, then drag a 4:1 box over the part you want
  on the keys (the box is locked to the keyboard's shape). The GIF is pixelated to
  the 24×6 key grid and loops — great for custom colour‑shifting animations the
  built‑in effects can't make (rainbow sweeps, fireworks, etc.). Make a GIF that
  plays several looks in sequence and the keyboard plays them in sequence too.
- **Overlays** — independent tick‑boxes layered on top of the base effect:
  - **Reactive** — keys flare and ripple as you type.
  - **Starlight** — a twinkling night sky over your effect: stars wink on across
    the keys with varied flicker styles (steady, shimmer, sparkle, blink), fade
    out, and reappear elsewhere in a new colour. Neighbouring keys never light at
    once and stars favour open space, so the field stays sparse and drifting. No
    colour to set — each star picks its own. It sits just above the base effect
    (and the base brightness), so the gaps between stars show your dimmed base —
    great in a dark room where you still want to read the keycaps. For pure stars
    on black, set the base **Effect** to **Off**. (Still available as a per-key
    effect in the Zone Editor too.)
  - **Audio** — reacts to whatever is playing. Two mutually-exclusive layouts:
    a per-key **frequency spectrum** (sensitivity slider), or **three-region
    bars** — bass / mid / treble as horizontal VU bars across the Z, A and Tab
    rows (the louder a band, the further its row fills), with a separate
    multiplier per region. Lit keys show clearly on top of any base effect.
- **System metrics** — show CPU %, memory %, GPU % and GPU temperature as 1–4 lit
  cells (green→red) on a chosen key group. **No administrator rights needed.**
- **Zone editor** — select keys (click or drag a box) and give them their own
  effect or audio mode, layered on top of the global effect.
- **Start with Windows** — tick this to launch the app automatically when you log
  in; it comes up **minimised to the tray** so your lighting is on from boot.
  (Per-user registry Run key — no admin rights needed.)

Everything you set is **saved** and restored next launch.

The interface language follows Windows: a **Traditional Chinese** display language
shows a Chinese UI, otherwise English.

### Display priority

When more than one thing wants the same key, a fixed top‑to‑bottom order decides
what you see:

```
System metrics  →  Reactive  →  Audio zones  →  other zones  →  Audio  →  Starlight  →  base effect
   (top)                                                                                  (bottom)
```

So metrics always win, reactive shows over audio, Starlight twinkles just above the
base, and the base effect fills anything nothing else is touching. Brightness dims
only that base layer, so everything above it stays at full intensity.

## Requirements

- Windows 10/11 (x64).
- An ASUS ROG Strix Scope II **RX** (or **NX**) keyboard.
- **Close Armoury Crate / OpenRGB first.**
- **.NET runtime for audio + metrics + GIF import:** the keyboard **lighting** is a
  self‑contained native (AOT) build and needs nothing installed. The
  **audio‑reactive** and **system‑metric** features (`sensorshost\`) and the
  **GIF‑import** step (`gifbakehost\`) run in small helper processes that are *not*
  AOT — they need the **.NET 10 Runtime** (`dotnet-runtime-10.0`, the base runtime —
  not the Desktop or SDK) installed. Without it, those features are simply
  unavailable; **all lighting still works** (a GIF imported earlier keeps playing —
  only re‑importing needs the runtime).
- GPU **utilisation and temperature** use NVIDIA **NVML** (`nvml.dll`, installed
  with the driver). On non‑NVIDIA systems those two metrics show no data; CPU %,
  memory %, and all lighting still work.

## Notes & limitations

- **Multiple keyboards / other brands:** the app only ever touches the ASUS Scope
  II (vendor `0x0B05`). A keyboard from another brand — e.g. a **Razer**
  controlled by Synapse — is invisible to this app, so the two run side by side
  without conflict.
- **Several users logged on:** the app of the session at the computer drives the keyboard; the others pause, as
  does one whose session is used over Remote Desktop.
- **Reactive reacts to *any* keyboard:** the keypress effect uses a global
  system‑wide hook, so typing on a *second* keyboard still triggers flares/ripples
  on the Scope II. (Audio and metrics are unaffected — they read sensors, not
  keys.)
- The render loop streams ~32 FPS; timer granularity caps it below the device's
  ~42 FPS ceiling. Smooth in practice.
- ISO keyboards get an ISO layout (chosen by what the keyboard reports); untested on hardware.
- Reactive keypress effects (fade/ripple) are global, not per‑zone.
- Reactive effects ignore input that a program synthesises (a password manager that types,
  an on‑screen keyboard, a key remapper).
- The zone editor's keyboard is a uniform grid, not a pixel‑accurate shape.

## Build from source

```sh
# Run (debug)
dotnet run --project src/RSS_II_RGB.App

# Run the test suite
dotnet test --solution RSS_II_RGB.slnx

# Publish a Native AOT, trimmed build (~22 MB self-contained exe)
dotnet publish src/RSS_II_RGB.App -r win-x64 -c Release
```

Requires the **.NET 10 SDK**. The build also compiles the `SensorsHost` and
`GifBakeHost` helpers and copies them into `sensorshost\` / `gifbakehost\`
subfolders next to the app, where the app launches them from. CI runs only when you
push a `vYYYYMMDD` tag (a second one that day: `-v2`): it builds, tests, and — if
those pass — publishes a release zip automatically (see
[`.github/workflows`](.github/workflows)). The tag is the program's version. Normal pushes/merges don't trigger it.

### Solution layout

| Project | Role |
| --- | --- |
| `src/RSS_II_RGB.Core` | Platform‑agnostic engine: per‑device `KeyboardProfile`, framebuffer, Direct‑packet builder, layered compositor, effects, render loop, and all interfaces. No OS calls. |
| `src/RSS_II_RGB.Windows` | The only project that calls native OS APIs — raw Win32 HID (`hid.dll`/`setupapi.dll`) and the `WH_KEYBOARD_LL` hook (`user32.dll`), plus the rotating file log. All `[LibraryImport]`, AOT‑safe. |
| `src/RSS_II_RGB.App` | Avalonia 12 host (single‑instance, tray icon, MVVM, compiled bindings), published as Native AOT. |
| `src/RSS_II_RGB.SensorsHost` | A separate **non‑AOT** helper that hosts the reflection‑heavy sensor/audio libraries (NAudio for audio; NVML/Win32 for metrics) and streams samples to the app over a named pipe. |
| `src/RSS_II_RGB.GifBakeHost` | A separate **non‑AOT** helper that uses Magick.NET to decode/crop/downsample a GIF into a tiny `.kbanim` the app plays back. Keeps the native image library out of the AOT app. |
| `tests/RSS_II_RGB.Core.Tests` | xUnit 3 unit tests for the pure logic. |
| `tests/RSS_II_RGB.App.Tests` | xUnit v3 unit tests for the app logic (settings). |

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the design rationale.

## Files & configuration

- **Settings:** `%LOCALAPPDATA%\RSS_II_RGB\settings.json` (effect, overlays,
  colour, brightness, audio sensitivity, zones, and metric overlay config).
- **Logs:** `%LOCALAPPDATA%\RSS_II_RGB\Logs\App\` and `…\Logs\SensorsHost\` — 4‑file rotation, 8 MB each.

> `vendor/openrgb` is a read‑only reference clone (the Direct/HID protocol came
> from its TUF‑keyboard driver); recreate it with `vendor/update_vendors.ps1`. It
> is **not** committed — see [CLAUDE.md](CLAUDE.md) rule 8.
