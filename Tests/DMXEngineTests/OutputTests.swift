import XCTest
@testable import DMXEngine

final class RecordingSender: DatagramSender {
    struct Datagram {
        var bytes: [UInt8]
        var address: IPv4Address
        var port: UInt16
    }
    var datagrams: [Datagram] = []

    func send(_ bytes: UnsafeRawBufferPointer, to address: IPv4Address, port: UInt16) throws {
        datagrams.append(Datagram(bytes: Array(bytes), address: address, port: port))
    }
}

final class OutputTests: XCTestCase {
    func testSACNTransportAddressingAndSequence() throws {
        let sender = RecordingSender()
        let transport = SACNTransport(sender: sender, cid: [UInt8](repeating: 1, count: 16))
        let data = [UInt8](repeating: 0, count: 512)
        try data.withUnsafeBufferPointer {
            try transport.send(universe: 1023, data: $0)
            try transport.send(universe: 1023, data: $0)
        }
        XCTAssertEqual(sender.datagrams.count, 2)
        XCTAssertEqual(sender.datagrams[0].address, IPv4Address(239, 255, 4, 0))
        XCTAssertEqual(sender.datagrams[0].port, 5568)
        XCTAssertEqual(sender.datagrams[0].bytes[111], 0)
        XCTAssertEqual(sender.datagrams[1].bytes[111], 1)
    }

    func testArtNetTransportSkipsSequenceZero() throws {
        let sender = RecordingSender()
        let transport = ArtNetTransport(sender: sender, target: IPv4Address(10, 0, 0, 5))
        let data = [UInt8](repeating: 0, count: 512)
        try data.withUnsafeBufferPointer {
            for _ in 0..<256 { try transport.send(universe: 1000, data: $0) }
        }
        XCTAssertEqual(sender.datagrams.first?.bytes[12], 1)
        XCTAssertEqual(sender.datagrams[254].bytes[12], 255)
        XCTAssertEqual(sender.datagrams[255].bytes[12], 1)
        XCTAssertEqual(sender.datagrams[0].address, IPv4Address(10, 0, 0, 5))
        XCTAssertEqual(sender.datagrams[0].bytes[14], UInt8(1000 & 0xFF))
        XCTAssertEqual(sender.datagrams[0].bytes[15], UInt8(1000 >> 8))
    }

    func testSchedulerSendsChangesAndKeepAlives() throws {
        let engine = DMXEngine(universeCount: 8)
        let a = try engine.patch(.rgb, at: DMXAddress(universe: 2, channel: 1))
        _ = try engine.patch(.rgb, at: DMXAddress(universe: 5, channel: 1))
        let sender = RecordingSender()
        let scheduler = OutputScheduler(engine: engine,
                                        transports: [SACNTransport(sender: sender)],
                                        keepAliveInterval: 1.0)

        // First frame: both patched universes go out, unpatched ones never do.
        XCTAssertEqual(try scheduler.tick(now: 0), 2)
        // Nothing changed and keep-alive not due.
        XCTAssertEqual(try scheduler.tick(now: 0.5), 0)
        // A change on universe 2 only.
        engine.setValue(1, for: .red, on: a)
        XCTAssertEqual(try scheduler.tick(now: 0.6), 1)
        XCTAssertEqual(sender.datagrams.last?.bytes[126], 255)
        XCTAssertEqual(sender.datagrams.last?.address, SACNPacket.multicastAddress(universe: 3))
        // Keep-alive: universe 5 is due (last sent at 0), universe 2 is not (0.6).
        XCTAssertEqual(try scheduler.tick(now: 1.0), 1)
        XCTAssertEqual(sender.datagrams.last?.address, SACNPacket.multicastAddress(universe: 6))
    }

    func testFullRigFrameThroughSACN() throws {
        let engine = DMXEngine()
        for u in 0..<engine.universeCount {
            try engine.patch(.rgb, at: DMXAddress(universe: u, channel: 1))
        }
        let sender = NullSender()
        let scheduler = OutputScheduler(engine: engine, transports: [SACNTransport(sender: sender)])
        XCTAssertEqual(try scheduler.tick(now: 0), 1024)
        XCTAssertEqual(sender.datagramCount, 1024)
        XCTAssertEqual(sender.byteCount, 1024 * 638)
    }
}
