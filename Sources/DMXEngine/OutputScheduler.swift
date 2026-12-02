/// Drives one output frame: render, then send the universes that need it.
///
/// A universe is sent when its bytes changed or when its keep-alive interval
/// has passed (receivers drop sources that go quiet for about 2.5 seconds).
/// Universes with no fixtures patched are never sent.
public final class OutputScheduler {
    public let engine: DMXEngine
    public var transports: [DMXTransport]
    public var keepAliveInterval: Double

    private var lastSent: [Double]

    public init(engine: DMXEngine, transports: [DMXTransport], keepAliveInterval: Double = 0.8) {
        self.engine = engine
        self.transports = transports
        self.keepAliveInterval = keepAliveInterval
        self.lastSent = [Double](repeating: -Double.infinity, count: engine.universeCount)
    }

    /// Runs one frame at time `now` (seconds, any monotonic clock).
    /// Returns how many universes were sent.
    @discardableResult
    public func tick(now: Double) throws -> Int {
        let changed = engine.render()
        var due = [Bool](repeating: false, count: engine.universeCount)
        for u in changed { due[u] = true }
        var sent = 0
        for u in 0..<engine.universeCount where engine.isUniverseInUse(u) {
            guard due[u] || now - lastSent[u] >= keepAliveInterval else { continue }
            try engine.withUniverse(u) { data in
                for transport in transports {
                    try transport.send(universe: u, data: data)
                }
            }
            lastSent[u] = now
            sent += 1
        }
        return sent
    }
}
