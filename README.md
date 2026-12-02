# Lighting Control

A web-based DMX lighting controller built to scale to **1,024 universes**
(524,288 channels). The whole interface runs in a browser, so any computer,
tablet or phone on the same network can be the control surface or the remote.

```
 Browser (Mac, PC, phone, tablet) ──WebSocket──▶ Engine service ──sACN / Art-Net──▶ Lights
```

Browsers can't send lighting data to the network themselves, so a small
**engine service** runs on one computer. It serves the web app, keeps the show
state, and sends DMX over sACN (E1.31) or Art-Net.

## Run it

Needs [Node.js](https://nodejs.org) 22 or later (download the LTS installer).

```sh
git clone https://github.com/raymartmanalolightofmen-dev/lighting-control.git
cd lighting-control
npm install
npm start
```

Then open **http://localhost:8080**. To use a phone or tablet as a remote,
open the "Phone or tablet" address the terminal prints. It must be on the same
Wi-Fi network.

Options (add after `npm start --`):

| Option | What it does |
| --- | --- |
| `--dry-run` | Run everything but send nothing to the network |
| `--protocol artnet --target 192.168.1.50` | Art-Net to one node instead of sACN multicast |
| `--target 192.168.1.50` | sACN unicast to one device |
| `--load 1022` | Fill all remaining universes with test pixels (full 1,024-universe load test) |
| `--port 9000` | Use a different web port |

## What's in it

| Part | State |
| --- | --- |
| DMX engine: patching, logical values rendered to 8/16-bit DMX, change tracking | Working |
| sACN and Art-Net output with keep-alives | Working |
| Engine service: serves the web app, live sync to every browser | Working |
| Web app: stage preview, selection, colour, intensity, pan/tilt, effects, master, blackout | First version |
| Patch editor, fixture library, presets, cues, cuelists, live pages | Planned |

## How the engine works

- Fixtures are patched from a profile (8-bit or 16-bit channels) at a universe
  and start channel. Overlaps and out-of-range addresses are rejected.
- Every property is stored as a value from 0 to 1. DMX bytes are only produced
  at the last step, in `DMXEngine.render()`.
- Patching compiles fixtures into flat render operations, so a frame is one
  loop over plain arrays. A full 1,024-universe rig renders in a few
  milliseconds.
- `OutputScheduler` sends only patched universes. Each one goes out when it
  changes, plus a keep-alive every 0.8 s.

## Develop

```sh
npm test        # compile and run all tests
npm run demo    # start with --dry-run
```
