/// Builds Art-Net ArtDmx packets carrying a full 512-channel universe.
public enum ArtNetPacket {
    public static let port: UInt16 = 6454
    public static let size = 18 + 512
    public static let protocolVersion: UInt16 = 14
    /// Art-Net port addresses are 15 bits: Net (7) / Sub-Net (4) / Universe (4).
    public static let portAddressRange: ClosedRange<UInt16> = 0...0x7FFF

    private static let header: [UInt8] = [0x41, 0x72, 0x74, 0x2D, 0x4E, 0x65, 0x74, 0x00] // "Art-Net\0"

    public static func build(into buffer: inout [UInt8],
                             sequence: UInt8,
                             physical: UInt8 = 0,
                             portAddress: UInt16,
                             data: UnsafeBufferPointer<UInt8>) {
        precondition(portAddressRange.contains(portAddress), "Art-Net port address must be 0...32767")
        if buffer.count != size {
            buffer = [UInt8](repeating: 0, count: size)
        }
        buffer.withUnsafeMutableBufferPointer { p in
            for i in 0..<8 { p[i] = header[i] }
            p[8] = 0x00                                   // OpOutput / OpDmx 0x5000, little-endian
            p[9] = 0x50
            p[10] = UInt8(protocolVersion >> 8)           // protocol version, big-endian
            p[11] = UInt8(protocolVersion & 0xFF)
            p[12] = sequence
            p[13] = physical
            p[14] = UInt8(portAddress & 0xFF)             // SubUni
            p[15] = UInt8((portAddress >> 8) & 0x7F)      // Net
            p[16] = 0x02                                  // length 512, big-endian
            p[17] = 0x00
            for i in 0..<512 { p[18 + i] = i < data.count ? data[i] : 0 }
        }
    }
}
