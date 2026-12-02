# Lighting Control

A macOS lighting control app built to scale to **1,024 DMX universes**
(524,288 channels) over the network, with a **web remote** that runs in any
phone or tablet browser.

## Status

Early prototype. This first piece is the DMX engine, which has no UI yet.

| Part | State |
| --- | --- |
| DMX engine (patching, logical values → DMX, change tracking) | Prototype |
| sACN (E1.31) and Art-Net output | Prototype |
| Built-in web server + web remote | Planned |
| Fixture library (Open Fixture Library import) | Planned |
| Mac app UI (SwiftUI) | Planned |

## How the engine works

- Fixtures are patched from a `FixtureProfile` (8-bit or 16-bit channels) to
  a universe and start channel. Overlaps and out-of-range addresses are rejected.
- Every fixture property is stored as a normalized value from 0 to 1. DMX bytes
  are produced only at the last step, in `DMXEngine.render()`.
- Patching compiles fixtures into a flat list of render operations, so a
  frame is a single loop over plain arrays. `render()` reports which universes
  changed.
- `OutputScheduler` sends only patched universes. Each one goes out when it
  changes, plus a keep-alive packet every 0.8 seconds.
- `SACNTransport` maps engine universe 0 to sACN universe 1, using multicast
  by default or a single unicast target. `ArtNetTransport` maps engine
  universe 0 to port address 0, with up to 32,768 port addresses.

## Run it

Requires Xcode 14 or later, or the Command Line Tools (Swift 5.7+), on macOS 13 or later.

If `swift run` fails with "Invalid manifest", build without the package manager instead:

```sh
./build.sh
.build/manual/dmx-demo --universes 4
```

```sh
swift test
# Rainbow chase across a fully patched 1,024-universe rig, without sending packets:
swift run -c release dmx-demo --dry-run
# Send sACN multicast on the local network:
swift run -c release dmx-demo --universes 4
# Art-Net to one node:
swift run -c release dmx-demo --protocol artnet --target 192.168.1.50 --universes 4
```
