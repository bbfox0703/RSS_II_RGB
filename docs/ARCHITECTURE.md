# Architecture

## The core idea: the keyboard is a 107‑pixel display

The keyboard's firmware effects are a fixed menu, and some don't even work on
this device (hardware Wave is dead). So instead of driving firmware modes, the
app renders **everything in software**:

1. A render loop ticks ~40×/sec.
2. It composites a stack of **effect layers** into a 107‑LED frame buffer.
3. It serialises that frame into the vendor HID **Direct** command and streams
   it to the keyboard.

This was validated by a proof of concept (`tools/ScopeIIProbe`) before any
production code: the device sustains ~42 FPS of Direct writes, which is the
enabler for software‑driven effects — including the wave the firmware can't do,
plus reactive, audio, and metric effects the firmware will never have.

## Layered compositor

A frame is built by a `Compositor` from an ordered list of `IEffectLayer`s:

- Each layer has a **generator** (`Render`), a **key mask** (which LEDs it
  applies to), a **blend mode** (see `BlendMode`), and a
  **z‑order**.
- The compositor renders each layer (z ascending) into a scratch buffer, then
  blends it into the frame using the layer's mask + blend.

One abstraction expresses both "one global effect over all keys" (a single
layer, mask = all) and "different effects on different key groups" (multiple
masked layers — the Synapse‑style zone editor). The metric overlay and reactive
overlays are simply higher‑z layers that touch only their own keys.

`KeyboardController` assigns z‑orders from **fixed priority bands** so the stack
reads top‑down regardless of how many zones exist:

| z band | layer | notes |
| --- | --- | --- |
| 500 000 | System metrics | top — always visible |
| 30 000 | Reactive overlay | global keypress flare + ripple (Additive) |
| 20 000+ | Audio zones | zone spectrum/volume |
| 10 000+ | Other zones | static zone effects |
| 1 000 | Audio overlay | global spectrum or bars (Over) |
| 500 | Starlight overlay | twinkling stars over the base (Alpha) |
| 250 | Base brightness | Multiply dimming the base effect only |
| 0 | Base effect | main‑UI effect over every key |

Reactive, Starlight and the global Audio overlay are independent main‑UI toggles,
not effect modes. Reactive composites **Additive** (flares add light, idle frames
stay transparent); Audio uses **`Over`** (a non‑black source replaces the base so the
spectrum/bars stay legible even on bright effects, while black is transparent);
Starlight uses **`Alpha`** (each star mixes with the base by its intensity, so it fades
in and out of it). Reactive outranks Audio outranks Starlight; all stay below the
metric bars.

**Base brightness** is itself a layer: a `Multiply` of a grey at z 250, masked to
all keys, so it dims only what is below it — the base effect at z 0. Everything
above (Starlight, Audio, Reactive, metrics) is composited afterwards and keeps its
full intensity. That is what lets a dim base sit under bright twinkling stars: turn
the base **Effect** down to, say, 20 % so the keycap legends stay faintly readable
in a dark room, and enable the Starlight overlay on top.

Effects in `Core/Effects/Layers`: Solid, Breathing, Rainbow, Wave (by column),
Starlight (twinkling stars; one per key, neighbours excluded, distance-weighted
spawning), Gif (baked `.kbanim` playback), KeypressFade, Ripple, TempIndicator,
AudioReactive (spectrum), AudioVolume (loudness), AudioBars (bass/mid/treble VU
bars on three key rows), MetricOverlay (CPU/Mem/GPU bars).

## Render loop & threading

Three threads:

- **UI** (Avalonia) — selection/status only; never touches the device.
- **Engine** (`RenderEngine.RunAsync`, one long‑running task) — drains queued key
  events, composites, and writes the frame. The device write is the natural throttle;
  a `Task.Delay` tops up to the target period. The write is overlapped and has a time
  limit, so a keyboard that takes no data counts as lost.
- **Hook** (`Win32KeyboardHook`) — a dedicated thread with a `GetMessage` pump
  (required for `WH_KEYBOARD_LL`). Key events are handed to the engine through a
  lock‑free `ConcurrentQueue`. It runs while the Reactive overlay is on, renews a hook
  that Windows may have dropped, and leaves out input a program synthesised.

Effect changes are applied by swapping the compositor's layer set on the engine
thread (an exchanged "pending layers" reference), so the compositor is only ever
mutated by one thread. A layer with a history (`IStatefulLayer`: stars, key fades,
ripples) takes it over from its predecessor, so a settings change does not restart it.
A layer that throws is left out of the frame and logged.

**Connection lifecycle.** `KeyboardController` runs a fourth background loop that
detects the keyboard, drives it, and reconnects after an unplug. It polls
`FindAsync` every ~2 s while disconnected; on success it opens the device and
starts the engine + hook. A failed frame write makes the engine log once and
exit, which the loop treats as a lost device — it tears the engine/hook/device
down and goes back to polling. The UI follows a `StateChanged` event. So a missing
keyboard at launch, or a mid‑session unplug, self‑heals without a restart or log
spam.

## Platform abstraction (CLAUDE.md rule 4)

`Core` defines interfaces and contains **no** OS‑specific code:

- `IKeyboardDevice` / `IKeyboardDeviceFactory` — open (which reads the firmware and
  layout id and picks the profile), write a frame, apply a firmware effect.
- `IKeyboardHook` — global key events.
- `ILogSink` — logging.
- `ISensorFeed` — the IPC sensor stream contract.

`Windows` is the only project that names native libraries, implementing those
interfaces with raw Win32:

- **HID:** `SetupAPI` enumeration filtered by usage page `0xFF00` + the `mi_01`
  interface, then `CreateFile`/`WriteFile`/`ReadFile`. (Raw `ReadFile` keeps the
  leading report‑id byte, unlike hidapi — read offsets are `+1`.)
- **Hook:** `SetWindowsHookEx(WH_KEYBOARD_LL)` with an `[UnmanagedCallersOnly]`
  proc, scan‑code → LED mapping in `Core/Input/ScancodeMap`.

## AOT design (rule 5)

The app publishes as **Native AOT, trimmed, with zero IL/trim warnings**:

- All P/Invoke uses source‑generated `[LibraryImport]`; native structs are read
  via blittable layouts, not reflection marshalling.
- MVVM uses CommunityToolkit source generators; Avalonia uses **compiled XAML
  bindings** (`x:DataType`); settings use `System.Text.Json` source generation.

The reflection‑heavy sensor/audio libraries (and the native GIF decoder) can't be
AOT‑trimmed, so they live in **separate non‑AOT processes** — `SensorsHost` and
`GifBakeHost` — kept out of the main app entirely.

## Sensors: the IPC seam

`SensorsHost` is a small console process the app launches and keeps running. A job
object (and the helper's own watch on the app's PID) ends it with the app. It hosts
pluggable providers:

- `SystemMetricsProvider` — CPU % (`GetSystemTimes`), memory % (`GlobalMemory
  StatusEx`), GPU % and GPU temperature (NVML). No admin required.
- `AudioProvider` — WASAPI loopback capture. `Core/Audio/AudioAnalyzer` turns the
  samples into 24 logarithmic frequency bands with two FFT windows (a long one for the
  low bands), per‑band auto‑gain, an RMS silence gate, and fast‑attack / slow‑release
  smoothing, all in seconds, so every sample rate behaves alike. The capture
  **self‑heals**: it is rebuilt (with a back‑off) when it stops, when Windows reports a
  change of the default device or of the bound one (a USB DAC whose power is toggled),
  and when a periodic check finds another default device or one that plays while no
  data comes. One worker thread owns the audio objects; if a driver hangs it, the
  helper ends and the app starts a new one.

It writes `SensorSample` JSON lines to a named pipe. `Windows/SensorHelperFeed` is the
pipe's server: each start of the helper gets a fresh random name, the pipe admits the
current user, and the connecting process must be the one just started. It starts the
helper again (with a back‑off) when it ends, hangs or does not connect, and gives up when
the .NET runtime is missing. `App/SensorService` pumps the samples into a thread‑safe
`Core/Sensors/SensorState` that the sensor effect layers read each frame; a value that is
not renewed expires.

```
SensorsHost (non-AOT)  --named pipe-->  App (AOT)  -->  SensorState  -->  effect layers  -->  frame
   NAudio, NVML, Win32                   SensorHelperFeed
```

## GIF animation: the bake seam

Playing a GIF on the keys reuses the same "keep the heavy library out of the AOT
app" trick, but as a **one‑shot** bake rather than a stream. `GifBakeHost` is a
second non‑AOT console helper that uses **Magick.NET**. It takes a `GifBakeRequest` as
JSON on its standard input and answers with a `GifBakeResult`: a **preview** (the first
frame as a PNG, for the crop window) or a **bake** (every frame cropped and downsampled
to the profile's grid, as a `.kbanim`).

The GIF is untrusted. The app never decodes it; the helper checks the signature and the
size first, lets the library read GIF and write PNG and nothing else, and limits its
memory. `IHelperRunner` limits its time and ends it with the app.

`App/GifCropWindow` is an Avalonia window with a selection box locked to the grid's
aspect (`Core/Animation/GifGeometry` has the pixel arithmetic). `MainViewModel` drives
the flow, `App/GifImporter` the two helper runs. A bake goes to a temporary file, which
replaces `%LOCALAPPDATA%\RSS_II_RGB\anims\current.kbanim` once it has been read back.
`Core/Effects/Layers/GifLayer` plays it from its first frame, looping, and maps each grid
cell to an LED by its `(Row, Col)`.

```
GifBakeHost (non-AOT)  --.kbanim file-->  App (AOT)  -->  GifLayer  -->  frame
   Magick.NET: decode/crop/resize          KbAnim (pure bytes)
```

## Persistence

`App/SettingsService` loads/saves `AppSettings` to
`%LOCALAPPDATA%\RSS_II_RGB\settings.json` via a source‑generated JSON context
(enums as readable strings). The controller restores the global effect, audio
sensitivity, zones, and metric overlay config on launch; every UI change saves.

## Per-device layout (`KeyboardProfile`)

Everything device-specific — LED count, matrix geometry, the ordered key table
(render order + key ids), and the scan-code → index map — lives in a
`Core/Layout/KeyboardProfile`. The render path is driven entirely by a profile
instance: the engine threads it through `EffectContext.Layout`, the device sizes
its frame buffer and Direct packets from it, and the hook resolves presses with a
per-profile `ScancodeResolver`. The Direct command itself (15 LEDs/packet,
65-byte report, `0xC0 0x81`) is shared across the whole ASUS TUF keyboard family,
so adding a keyboard is data: define its `KeyboardProfile` and map its PID to it
in the device factory. `ScopeIILayout.Profile` is the one concrete profile today
(used by both Scope II RX and the layout-identical NX).

## Reference

The Direct/HID protocol, key‑id ↔ name map, and the 6×24 matrix were ported from
the read‑only `vendor/openrgb` TUF‑keyboard driver and baked into
`Core/Layout/ScopeIILayout.cs` as committed data (no runtime dependency on
`vendor/`).
