# Lighting Control

A Windows lighting controller built to scale to **1,024 DMX universes**
(524,288 channels), with a **phone and tablet remote** built in.

```
Windows app (engine + interface) ──sACN / Art-Net──▶ Lights
        │
        └── built-in web server ──Wi-Fi──▶ Phone / tablet remote (any browser)
```

## Try it

1. Open the latest successful **CI** run under the repository's **Actions** tab.
2. Download **LightingControl-Windows-x64** from the Artifacts section and unzip it.
3. Run **LightingControl.exe**. It's a single self-contained file, so .NET doesn't need to be installed.
   - Windows SmartScreen may warn because the app isn't signed yet. Choose *More info*, then *Run anyway*.
   - When Windows Firewall asks, allow access on **private networks**. That lets the lights and the phone remote reach the app.
4. To use a phone as the remote, open the address shown under **Phone remote** in the app. The phone must be on the same Wi-Fi.

## What's in it

| Part | State |
| --- | --- |
| DMX engine: patching, 0-1 logical values rendered to 8/16-bit DMX, change tracking, 1,024 universes | Working |
| sACN (multicast or unicast) and Art-Net output with keep-alives | Working |
| Windows app: stage preview, selection, colour, intensity, pan/tilt, effects, master, blackout, output settings | First version |
| Stage designer: drag fixtures from a library onto the stage, auto-patching, drag to arrange, rename and re-address, delete, save/open `.lcshow` files | First version |
| Preset palette: presets and sequences in folders, layered on the programmer (newest wins), crossfades, BPM-synced sequences | First version |
| Control panel: cue buttons, group and speed faders, master, BPM with tap tempo, release all (also on the phone remote) | First version |
| Context-aware shortcuts panel and keyboard shortcuts | First version |
| Phone remote served by the app, live-synced over WebSocket | Working |
| Full fixture library, cue lists with timing, installer | Planned |

## Project layout

- `src/LightingControl.Engine`: engine, packets, output, show logic and the controller that runs the 44 fps output loop. Cross-platform .NET 8.
- `src/LightingControl.Remote`: built-in web server and phone remote page (`wwwroot`).
- `src/LightingControl.App`: the WPF Windows application.
- `tests/LightingControl.Tests`: xUnit tests, including a full 1,024-universe render and a remote round trip.

## Develop

Needs the .NET 8 SDK. On Windows:

```sh
dotnet test
dotnet run --project src/LightingControl.App
```

The engine, remote and tests also build and run on macOS and Linux. The WPF app needs Windows.
