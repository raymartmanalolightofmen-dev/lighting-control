import DMXEngine
import Foundation

// Runs a rainbow chase across a fully patched rig and reports frame timing.
//
//   swift run -c release dmx-demo [--universes N] [--protocol sacn|artnet]
//                                 [--target IP] [--seconds S] [--fps F] [--dry-run]

var universes = DMXEngine.defaultUniverseCount
var protocolName = "sacn"
var target: IPv4Address?
var seconds = 10.0
var fps = 44.0
var dryRun = false

var args = CommandLine.arguments.dropFirst().makeIterator()
func nextValue(for flag: String) -> String {
    guard let v = args.next() else {
        FileHandle.standardError.write("Missing value for \(flag)\n".data(using: .utf8)!)
        exit(2)
    }
    return v
}
while let arg = args.next() {
    switch arg {
    case "--universes": universes = Int(nextValue(for: arg)) ?? universes
    case "--protocol": protocolName = nextValue(for: arg)
    case "--target": target = IPv4Address(nextValue(for: arg))
    case "--seconds": seconds = Double(nextValue(for: arg)) ?? seconds
    case "--fps": fps = Double(nextValue(for: arg)) ?? fps
    case "--dry-run": dryRun = true
    default:
        print("Unknown option \(arg)")
        exit(2)
    }
}

let engine = DMXEngine(universeCount: universes)
var fixtures: [FixtureHandle] = []
for u in 0..<universes {
    var channel = 1
    while channel + 2 <= 512 {
        fixtures.append(try engine.patch(.rgb, at: DMXAddress(universe: u, channel: channel)))
        channel += 3
    }
}
print("Patched \(fixtures.count) RGB fixtures across \(universes) universes (\(universes * 512) channels)")

let sender: DatagramSender = dryRun ? NullSender() : try UDPSender(enableBroadcast: protocolName == "artnet")
let transport: DMXTransport
switch protocolName {
case "artnet":
    transport = ArtNetTransport(sender: sender, target: target ?? .broadcast)
default:
    transport = SACNTransport(sender: sender, sourceName: "dmx-demo", unicastTarget: target)
}
let scheduler = OutputScheduler(engine: engine, transports: [transport])
print("Output: \(protocolName)\(dryRun ? " (dry run)" : "") to \(target.map(String.init(describing:)) ?? "default addresses") at \(fps) fps for \(seconds) s")

func rgb(hue: Double) -> [Double] {
    let h = hue * 6
    let x = 1 - abs(h.truncatingRemainder(dividingBy: 2) - 1)
    switch Int(h) % 6 {
    case 0: return [1, x, 0]
    case 1: return [x, 1, 0]
    case 2: return [0, 1, x]
    case 3: return [0, x, 1]
    case 4: return [x, 0, 1]
    default: return [1, 0, x]
    }
}

let clock = ProcessInfo.processInfo
let start = clock.systemUptime
let frameInterval = 1 / fps
var nextFrame = start
var frames = 0, packets = 0, workTime = 0.0, worstFrame = 0.0
var lastReport = start
let count = Double(fixtures.count)

while clock.systemUptime - start < seconds {
    let frameStart = clock.systemUptime
    let t = frameStart - start
    for (i, fixture) in fixtures.enumerated() {
        let hue = (t * 0.25 + Double(i) / count).truncatingRemainder(dividingBy: 1)
        engine.setValues(rgb(hue: hue), on: fixture)
    }
    packets += try scheduler.tick(now: frameStart)
    let work = clock.systemUptime - frameStart
    workTime += work
    worstFrame = max(worstFrame, work)
    frames += 1

    if frameStart - lastReport >= 1 {
        print(String(format: "%d frames, avg %.1f ms, worst %.1f ms, %d packets",
                     frames, workTime / Double(frames) * 1000, worstFrame * 1000, packets))
        lastReport = frameStart
    }

    nextFrame += frameInterval
    let wait = nextFrame - clock.systemUptime
    if wait > 0 {
        Thread.sleep(forTimeInterval: wait)
    } else {
        nextFrame = clock.systemUptime   // fell behind; don't try to catch up
    }
}
print(String(format: "Done: %d frames, avg work %.1f ms per frame (budget %.1f ms)",
             frames, workTime / Double(max(frames, 1)) * 1000, frameInterval * 1000))
