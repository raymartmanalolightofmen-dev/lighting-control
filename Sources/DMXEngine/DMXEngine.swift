/// Where a fixture starts: a universe (0-based) and a DMX channel (1...512).
public struct DMXAddress: Hashable, Sendable, CustomStringConvertible {
    public var universe: Int
    public var channel: Int

    public init(universe: Int, channel: Int) {
        self.universe = universe
        self.channel = channel
    }

    public var description: String { "\(universe + 1).\(channel)" }
}

/// Identifies a patched fixture.
public struct FixtureHandle: Hashable, Sendable {
    public let id: Int
}

public enum PatchError: Error, Equatable {
    case universeOutOfRange(Int)
    case channelOutOfRange(Int)
    /// The fixture would run past channel 512 of its universe.
    case doesNotFit(address: DMXAddress, footprint: Int)
    /// The channels are already used by another fixture.
    case overlap(existing: FixtureHandle)
}

/// Holds the logical state of every patched fixture and renders it to DMX.
///
/// Sized for large rigs: the default is 1,024 universes (524,288 channels).
/// Patching compiles each fixture into a flat list of render operations, so a
/// frame is one tight loop over plain arrays with no lookups.
public final class DMXEngine {
    public static let channelsPerUniverse = 512
    public static let defaultUniverseCount = 1024

    public let universeCount: Int

    /// Rendered DMX bytes for all universes, back to back (512 per universe).
    public private(set) var output: [UInt8]

    private struct RenderOp {
        var valueIndex: Int32
        var offset: Int32
        var is16Bit: Bool
    }

    private struct FixtureRecord {
        var profile: FixtureProfile
        var address: DMXAddress
        var firstValue: Int
        var attributeIndex: [Attribute: Int]
    }

    private var values: [Double] = []
    private var ops: [RenderOp] = []
    private var fixtures: [FixtureRecord] = []
    /// Fixture id + 1 for each occupied channel, 0 when free.
    private var occupancy: [Int32]
    private var universeInUse: [Bool]

    public init(universeCount: Int = DMXEngine.defaultUniverseCount) {
        precondition(universeCount > 0, "universeCount must be positive")
        self.universeCount = universeCount
        let total = universeCount * DMXEngine.channelsPerUniverse
        self.output = [UInt8](repeating: 0, count: total)
        self.occupancy = [Int32](repeating: 0, count: total)
        self.universeInUse = [Bool](repeating: false, count: universeCount)
    }

    public var fixtureCount: Int { fixtures.count }

    /// True when at least one fixture is patched into the universe.
    public func isUniverseInUse(_ universe: Int) -> Bool {
        universeInUse[universe]
    }

    public func address(of fixture: FixtureHandle) -> DMXAddress {
        fixtures[fixture.id].address
    }

    public func profile(of fixture: FixtureHandle) -> FixtureProfile {
        fixtures[fixture.id].profile
    }

    /// Patches a fixture. Throws if the address is invalid or already used.
    @discardableResult
    public func patch(_ profile: FixtureProfile, at address: DMXAddress) throws -> FixtureHandle {
        guard (0..<universeCount).contains(address.universe) else {
            throw PatchError.universeOutOfRange(address.universe)
        }
        guard (1...DMXEngine.channelsPerUniverse).contains(address.channel) else {
            throw PatchError.channelOutOfRange(address.channel)
        }
        let footprint = profile.footprint
        guard address.channel + footprint - 1 <= DMXEngine.channelsPerUniverse else {
            throw PatchError.doesNotFit(address: address, footprint: footprint)
        }

        let base = address.universe * DMXEngine.channelsPerUniverse + (address.channel - 1)
        for offset in base..<(base + footprint) where occupancy[offset] != 0 {
            throw PatchError.overlap(existing: FixtureHandle(id: Int(occupancy[offset]) - 1))
        }

        let handle = FixtureHandle(id: fixtures.count)
        let firstValue = values.count
        var attributeIndex: [Attribute: Int] = [:]
        var offset = base
        for (i, channel) in profile.channels.enumerated() {
            let valueIndex = firstValue + i
            attributeIndex[channel.attribute] = valueIndex
            values.append(Self.clamp(channel.defaultValue))
            ops.append(RenderOp(valueIndex: Int32(valueIndex), offset: Int32(offset),
                                is16Bit: channel.resolution == .bit16))
            offset += channel.resolution.width
        }
        for o in base..<(base + footprint) {
            occupancy[o] = Int32(handle.id + 1)
        }
        universeInUse[address.universe] = true
        fixtures.append(FixtureRecord(profile: profile, address: address,
                                      firstValue: firstValue, attributeIndex: attributeIndex))
        return handle
    }

    /// Sets one property (0...1). Properties the fixture lacks are ignored.
    public func setValue(_ value: Double, for attribute: Attribute, on fixture: FixtureHandle) {
        guard let index = fixtures[fixture.id].attributeIndex[attribute] else { return }
        values[index] = Self.clamp(value)
    }

    /// Sets properties in the profile's channel order. Fast path for effects.
    public func setValues(_ newValues: [Double], on fixture: FixtureHandle) {
        let record = fixtures[fixture.id]
        let count = min(newValues.count, record.profile.channels.count)
        for i in 0..<count {
            values[record.firstValue + i] = Self.clamp(newValues[i])
        }
    }

    public func value(for attribute: Attribute, on fixture: FixtureHandle) -> Double? {
        fixtures[fixture.id].attributeIndex[attribute].map { values[$0] }
    }

    /// Turns logical values into DMX bytes. Returns the universes whose bytes
    /// changed since the last render, in ascending order.
    @discardableResult
    public func render() -> [Int] {
        var changed = [Bool](repeating: false, count: universeCount)
        let ops = self.ops
        let values = self.values
        let perUniverse = DMXEngine.channelsPerUniverse
        output.withUnsafeMutableBufferPointer { out in
            values.withUnsafeBufferPointer { vals in
                changed.withUnsafeMutableBufferPointer { flags in
                    for op in ops {
                        let v = vals[Int(op.valueIndex)]
                        let o = Int(op.offset)
                        if op.is16Bit {
                            let x = UInt16((v * 65535).rounded())
                            let hi = UInt8(truncatingIfNeeded: x >> 8)
                            let lo = UInt8(truncatingIfNeeded: x)
                            if out[o] != hi || out[o + 1] != lo {
                                out[o] = hi
                                out[o + 1] = lo
                                flags[o / perUniverse] = true
                            }
                        } else {
                            let b = UInt8((v * 255).rounded())
                            if out[o] != b {
                                out[o] = b
                                flags[o / perUniverse] = true
                            }
                        }
                    }
                }
            }
        }
        return changed.indices.filter { changed[$0] }
    }

    /// Gives read access to one universe's 512 rendered bytes.
    public func withUniverse<R>(_ universe: Int, _ body: (UnsafeBufferPointer<UInt8>) throws -> R) rethrows -> R {
        precondition((0..<universeCount).contains(universe), "universe out of range")
        let start = universe * DMXEngine.channelsPerUniverse
        return try output.withUnsafeBufferPointer { all in
            try body(UnsafeBufferPointer(rebasing: all[start..<(start + DMXEngine.channelsPerUniverse)]))
        }
    }

    /// Copy of one universe's bytes. Handy for tests and monitoring.
    public func universeBytes(_ universe: Int) -> [UInt8] {
        withUniverse(universe) { Array($0) }
    }

    private static func clamp(_ v: Double) -> Double {
        v.isNaN ? 0 : min(max(v, 0), 1)
    }
}
