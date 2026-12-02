import XCTest
@testable import DMXEngine

final class PacketTests: XCTestCase {
    private func universe(_ fill: (Int) -> UInt8) -> [UInt8] {
        (0..<512).map(fill)
    }

    func testSACNPacketLayout() {
        let data = universe { UInt8($0 % 256) }
        let cid = [UInt8](0..<16)
        var packet: [UInt8] = []
        data.withUnsafeBufferPointer {
            SACNPacket.build(into: &packet, cid: cid, sourceName: "Test", priority: 150,
                             sequence: 42, universe: 1024, data: $0)
        }
        XCTAssertEqual(packet.count, 638)
        XCTAssertEqual(Array(packet[0...3]), [0x00, 0x10, 0x00, 0x00])
        XCTAssertEqual(Array(packet[4...15]), Array("ASC-E1.17".utf8) + [0, 0, 0])
        XCTAssertEqual(Array(packet[16...17]), [0x72, 0x6E])            // 0x7000 | 622
        XCTAssertEqual(Array(packet[18...21]), [0, 0, 0, 4])
        XCTAssertEqual(Array(packet[22...37]), cid)
        XCTAssertEqual(Array(packet[38...39]), [0x72, 0x58])            // 0x7000 | 600
        XCTAssertEqual(Array(packet[40...43]), [0, 0, 0, 2])
        XCTAssertEqual(Array(packet[44...47]), Array("Test".utf8))
        XCTAssertEqual(packet[48], 0)
        XCTAssertEqual(packet[108], 150)
        XCTAssertEqual(packet[111], 42)
        XCTAssertEqual(Array(packet[113...114]), [0x04, 0x00])          // universe 1024
        XCTAssertEqual(Array(packet[115...116]), [0x72, 0x0B])          // 0x7000 | 523
        XCTAssertEqual(packet[117], 0x02)
        XCTAssertEqual(packet[118], 0xA1)
        XCTAssertEqual(Array(packet[121...122]), [0x00, 0x01])
        XCTAssertEqual(Array(packet[123...124]), [0x02, 0x01])          // 513
        XCTAssertEqual(packet[125], 0)
        XCTAssertEqual(Array(packet[126...]), data)
    }

    func testSACNMulticastAddress() {
        XCTAssertEqual(SACNPacket.multicastAddress(universe: 1), IPv4Address(239, 255, 0, 1))
        XCTAssertEqual(SACNPacket.multicastAddress(universe: 1024), IPv4Address(239, 255, 4, 0))
    }

    func testArtNetPacketLayout() {
        let data = universe { _ in 7 }
        var packet: [UInt8] = []
        data.withUnsafeBufferPointer {
            ArtNetPacket.build(into: &packet, sequence: 9, portAddress: 0x0123, data: $0)
        }
        XCTAssertEqual(packet.count, 530)
        XCTAssertEqual(Array(packet[0...7]), Array("Art-Net".utf8) + [0])
        XCTAssertEqual(Array(packet[8...9]), [0x00, 0x50])
        XCTAssertEqual(Array(packet[10...11]), [0x00, 0x0E])
        XCTAssertEqual(packet[12], 9)
        XCTAssertEqual(packet[14], 0x23)    // SubUni
        XCTAssertEqual(packet[15], 0x01)    // Net
        XCTAssertEqual(Array(packet[16...17]), [0x02, 0x00])
        XCTAssertEqual(Array(packet[18...]), data)
    }

    func testIPv4Parsing() {
        XCTAssertEqual(IPv4Address("192.168.1.20"), IPv4Address(192, 168, 1, 20))
        XCTAssertNil(IPv4Address("192.168.1"))
        XCTAssertNil(IPv4Address("300.1.1.1"))
        XCTAssertEqual(IPv4Address(10, 0, 0, 1).description, "10.0.0.1")
    }
}
