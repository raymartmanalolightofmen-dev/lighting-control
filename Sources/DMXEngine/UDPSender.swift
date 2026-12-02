#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

public enum UDPError: Error, Equatable {
    case socketFailed(errno: Int32)
    case sendFailed(errno: Int32)
}

/// Plain IPv4 UDP socket for sACN multicast/unicast and Art-Net output.
public final class UDPSender: DatagramSender {
    private let fd: Int32

    /// - Parameters:
    ///   - multicastTTL: hops multicast may travel (1 keeps it on the local network).
    ///   - enableBroadcast: allow sending to broadcast addresses (needed for Art-Net broadcast).
    public init(multicastTTL: UInt8 = 1, enableBroadcast: Bool = false) throws {
        #if canImport(Darwin)
        fd = socket(AF_INET, SOCK_DGRAM, Int32(IPPROTO_UDP))
        #else
        fd = socket(AF_INET, Int32(SOCK_DGRAM.rawValue), Int32(IPPROTO_UDP))
        #endif
        guard fd >= 0 else { throw UDPError.socketFailed(errno: errno) }

        var ttl = multicastTTL
        _ = setsockopt(fd, Int32(IPPROTO_IP), IP_MULTICAST_TTL, &ttl, socklen_t(MemoryLayout<UInt8>.size))
        if enableBroadcast {
            var on: Int32 = 1
            _ = setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &on, socklen_t(MemoryLayout<Int32>.size))
        }
    }

    deinit {
        close(fd)
    }

    public func send(_ bytes: UnsafeRawBufferPointer, to address: IPv4Address, port: UInt16) throws {
        var addr = sockaddr_in()
        #if canImport(Darwin)
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        #endif
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = port.bigEndian
        addr.sin_addr = in_addr(s_addr: address.networkOrder)
        let result = withUnsafePointer(to: &addr) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                sendto(fd, bytes.baseAddress, bytes.count, 0, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        if result < 0 {
            throw UDPError.sendFailed(errno: errno)
        }
    }
}
