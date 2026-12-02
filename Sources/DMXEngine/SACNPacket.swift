/// Builds ANSI E1.31 (sACN) data packets carrying a full 512-slot universe.
public enum SACNPacket {
    public static let port: UInt16 = 5568
    public static let size = 638
    public static let defaultPriority: UInt8 = 100
    /// Valid sACN universe numbers.
    public static let universeRange: ClosedRange<UInt16> = 1...63999

    private static let acnIdentifier: [UInt8] = [
        0x41, 0x53, 0x43, 0x2D, 0x45, 0x31, 0x2E, 0x31, 0x37, 0x00, 0x00, 0x00,
    ]

    /// Multicast group for a universe: 239.255.<high byte>.<low byte>.
    public static func multicastAddress(universe: UInt16) -> IPv4Address {
        IPv4Address(239, 255, UInt8(universe >> 8), UInt8(universe & 0xFF))
    }

    /// Writes a packet into `buffer` (resized to `size`).
    /// - Parameters:
    ///   - cid: 16-byte component identifier of this sender.
    ///   - data: up to 512 slot values; missing slots are sent as 0.
    public static func build(into buffer: inout [UInt8],
                             cid: [UInt8],
                             sourceName: String,
                             priority: UInt8 = defaultPriority,
                             sequence: UInt8,
                             universe: UInt16,
                             data: UnsafeBufferPointer<UInt8>) {
        precondition(cid.count == 16, "CID must be 16 bytes")
        precondition(universeRange.contains(universe), "sACN universe must be 1...63999")
        if buffer.count != size {
            buffer = [UInt8](repeating: 0, count: size)
        }
        buffer.withUnsafeMutableBufferPointer { p in
            func put16(_ v: UInt16, at i: Int) {
                p[i] = UInt8(v >> 8)
                p[i + 1] = UInt8(v & 0xFF)
            }
            func put32(_ v: UInt32, at i: Int) {
                p[i] = UInt8(v >> 24)
                p[i + 1] = UInt8((v >> 16) & 0xFF)
                p[i + 2] = UInt8((v >> 8) & 0xFF)
                p[i + 3] = UInt8(v & 0xFF)
            }

            // Root layer
            put16(0x0010, at: 0)                         // preamble size
            put16(0x0000, at: 2)                         // postamble size
            for i in 0..<12 { p[4 + i] = acnIdentifier[i] }
            put16(0x7000 | UInt16(size - 16), at: 16)    // flags & length
            put32(0x0000_0004, at: 18)                   // VECTOR_ROOT_E131_DATA
            for i in 0..<16 { p[22 + i] = cid[i] }

            // Framing layer
            put16(0x7000 | UInt16(size - 38), at: 38)
            put32(0x0000_0002, at: 40)                   // VECTOR_E131_DATA_PACKET
            let name = Array(sourceName.utf8.prefix(63))
            for i in 0..<64 { p[44 + i] = i < name.count ? name[i] : 0 }
            p[108] = priority
            put16(0, at: 109)                            // synchronization address
            p[111] = sequence
            p[112] = 0                                   // options
            put16(universe, at: 113)

            // DMP layer
            put16(0x7000 | UInt16(size - 115), at: 115)
            p[117] = 0x02                                // VECTOR_DMP_SET_PROPERTY
            p[118] = 0xA1                                // address & data type
            put16(0x0000, at: 119)                       // first property address
            put16(0x0001, at: 121)                       // address increment
            put16(513, at: 123)                          // start code + 512 slots
            p[125] = 0x00                                // DMX start code
            for i in 0..<512 { p[126 + i] = i < data.count ? data[i] : 0 }
        }
    }
}
