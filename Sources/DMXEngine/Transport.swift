/// Sends raw UDP datagrams. `UDPSender` is the real one; tests use fakes.
public protocol DatagramSender: AnyObject {
    func send(_ bytes: UnsafeRawBufferPointer, to address: IPv4Address, port: UInt16) throws
}

/// Puts one rendered universe on the wire.
public protocol DMXTransport: AnyObject {
    func send(universe: Int, data: UnsafeBufferPointer<UInt8>) throws
}

/// Discards everything. Useful for dry runs and benchmarks.
public final class NullSender: DatagramSender {
    public private(set) var datagramCount = 0
    public private(set) var byteCount = 0

    public init() {}

    public func send(_ bytes: UnsafeRawBufferPointer, to address: IPv4Address, port: UInt16) throws {
        datagramCount += 1
        byteCount += bytes.count
    }
}

public enum TransportError: Error, Equatable {
    case universeNotAddressable(Int)
}

/// sACN (E1.31) output. Engine universe 0 goes out as sACN universe
/// `universeOffset` (1 by default), so 1,024 universes use sACN 1...1024.
public final class SACNTransport: DMXTransport {
    public let sender: DatagramSender
    public let cid: [UInt8]
    public var sourceName: String
    public var priority: UInt8
    public var universeOffset: Int
    /// Send to this address instead of the universe's multicast group.
    public var unicastTarget: IPv4Address?

    private var sequences: [Int: UInt8] = [:]
    private var buffer = [UInt8](repeating: 0, count: SACNPacket.size)

    public init(sender: DatagramSender,
                cid: [UInt8] = SACNTransport.randomCID(),
                sourceName: String = "Lighting Control",
                priority: UInt8 = SACNPacket.defaultPriority,
                universeOffset: Int = 1,
                unicastTarget: IPv4Address? = nil) {
        self.sender = sender
        self.cid = cid
        self.sourceName = sourceName
        self.priority = priority
        self.universeOffset = universeOffset
        self.unicastTarget = unicastTarget
    }

    public static func randomCID() -> [UInt8] {
        var rng = SystemRandomNumberGenerator()
        var cid = (0..<16).map { _ in UInt8.random(in: 0...255, using: &rng) }
        cid[6] = (cid[6] & 0x0F) | 0x40   // RFC 4122 version 4
        cid[8] = (cid[8] & 0x3F) | 0x80   // RFC 4122 variant
        return cid
    }

    public func send(universe: Int, data: UnsafeBufferPointer<UInt8>) throws {
        let wire = universe + universeOffset
        guard wire >= Int(SACNPacket.universeRange.lowerBound),
              wire <= Int(SACNPacket.universeRange.upperBound) else {
            throw TransportError.universeNotAddressable(universe)
        }
        let sacnUniverse = UInt16(wire)
        let sequence = sequences[universe, default: 0]
        sequences[universe] = sequence &+ 1
        SACNPacket.build(into: &buffer, cid: cid, sourceName: sourceName, priority: priority,
                         sequence: sequence, universe: sacnUniverse, data: data)
        let target = unicastTarget ?? SACNPacket.multicastAddress(universe: sacnUniverse)
        try buffer.withUnsafeBytes { try sender.send($0, to: target, port: SACNPacket.port) }
    }
}

/// Art-Net output to one node (or a broadcast address). Engine universe 0
/// goes out as port address `portAddressOffset`, allowing up to 32,768.
public final class ArtNetTransport: DMXTransport {
    public let sender: DatagramSender
    public var target: IPv4Address
    public var portAddressOffset: Int

    private var sequences: [Int: UInt8] = [:]
    private var buffer = [UInt8](repeating: 0, count: ArtNetPacket.size)

    public init(sender: DatagramSender, target: IPv4Address, portAddressOffset: Int = 0) {
        self.sender = sender
        self.target = target
        self.portAddressOffset = portAddressOffset
    }

    public func send(universe: Int, data: UnsafeBufferPointer<UInt8>) throws {
        let wire = universe + portAddressOffset
        guard wire >= 0, wire <= Int(ArtNetPacket.portAddressRange.upperBound) else {
            throw TransportError.universeNotAddressable(universe)
        }
        // Art-Net reserves sequence 0 for "sequencing disabled", so cycle 1...255.
        let previous = sequences[universe, default: 0]
        let sequence: UInt8 = previous == 255 ? 1 : previous + 1
        sequences[universe] = sequence
        ArtNetPacket.build(into: &buffer, sequence: sequence, portAddress: UInt16(wire), data: data)
        try buffer.withUnsafeBytes { try sender.send($0, to: target, port: ArtNetPacket.port) }
    }
}
