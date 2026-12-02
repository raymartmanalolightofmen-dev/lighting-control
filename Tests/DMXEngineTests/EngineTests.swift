import XCTest
@testable import DMXEngine

final class EngineTests: XCTestCase {
    func testDefaultsToTenTwentyFourUniverses() {
        let engine = DMXEngine()
        XCTAssertEqual(engine.universeCount, 1024)
        XCTAssertEqual(engine.output.count, 1024 * 512)
    }

    func testRenders8BitValues() throws {
        let engine = DMXEngine(universeCount: 2)
        let fixture = try engine.patch(.rgb, at: DMXAddress(universe: 1, channel: 10))
        engine.setValue(1.0, for: .red, on: fixture)
        engine.setValue(0.5, for: .green, on: fixture)
        engine.setValue(0.0, for: .blue, on: fixture)
        XCTAssertEqual(engine.render(), [1])
        let bytes = engine.universeBytes(1)
        XCTAssertEqual(Array(bytes[9...11]), [255, 128, 0])
        XCTAssertEqual(engine.universeBytes(0), [UInt8](repeating: 0, count: 512))
    }

    func testRenders16BitCoarseThenFine() throws {
        let engine = DMXEngine(universeCount: 1)
        let head = try engine.patch(.movingHead16, at: DMXAddress(universe: 0, channel: 1))
        engine.setValue(1.0, for: .pan, on: head)
        engine.render()
        let bytes = engine.universeBytes(0)
        XCTAssertEqual(Array(bytes[0...1]), [0xFF, 0xFF])        // pan full
        XCTAssertEqual(Array(bytes[2...3]), [0x80, 0x00])        // tilt default 0.5 -> 32768
    }

    func testValuesAreClamped() throws {
        let engine = DMXEngine(universeCount: 1)
        let fixture = try engine.patch(.rgb, at: DMXAddress(universe: 0, channel: 1))
        engine.setValues([2.0, -1.0, .nan], on: fixture)
        engine.render()
        XCTAssertEqual(Array(engine.universeBytes(0)[0...2]), [255, 0, 0])
    }

    func testSecondRenderReportsNoChanges() throws {
        let engine = DMXEngine(universeCount: 4)
        let fixture = try engine.patch(.rgb, at: DMXAddress(universe: 3, channel: 1))
        engine.setValue(1, for: .red, on: fixture)
        XCTAssertEqual(engine.render(), [3])
        XCTAssertEqual(engine.render(), [])
        engine.setValue(0.2, for: .blue, on: fixture)
        XCTAssertEqual(engine.render(), [3])
    }

    func testLastUniverseAndLastChannel() throws {
        let engine = DMXEngine()
        let fixture = try engine.patch(.rgb, at: DMXAddress(universe: 1023, channel: 510))
        engine.setValues([1, 1, 1], on: fixture)
        XCTAssertEqual(engine.render(), [1023])
        XCTAssertEqual(Array(engine.universeBytes(1023)[509...511]), [255, 255, 255])
    }

    func testPatchErrors() throws {
        let engine = DMXEngine(universeCount: 2)
        let first = try engine.patch(.rgb, at: DMXAddress(universe: 0, channel: 1))

        XCTAssertThrowsError(try engine.patch(.rgb, at: DMXAddress(universe: 2, channel: 1))) {
            XCTAssertEqual($0 as? PatchError, .universeOutOfRange(2))
        }
        XCTAssertThrowsError(try engine.patch(.rgb, at: DMXAddress(universe: 0, channel: 0))) {
            XCTAssertEqual($0 as? PatchError, .channelOutOfRange(0))
        }
        XCTAssertThrowsError(try engine.patch(.rgb, at: DMXAddress(universe: 0, channel: 511))) {
            XCTAssertEqual($0 as? PatchError, .doesNotFit(address: DMXAddress(universe: 0, channel: 511), footprint: 3))
        }
        XCTAssertThrowsError(try engine.patch(.rgb, at: DMXAddress(universe: 0, channel: 3))) {
            XCTAssertEqual($0 as? PatchError, .overlap(existing: first))
        }
        XCTAssertNoThrow(try engine.patch(.rgb, at: DMXAddress(universe: 0, channel: 4)))
        XCTAssertEqual(engine.fixtureCount, 2)
    }

    func testFullRigRenderPerformance() throws {
        // Every channel of all 1,024 universes patched with RGB fixtures.
        let engine = DMXEngine()
        var fixtures: [FixtureHandle] = []
        for u in 0..<engine.universeCount {
            var channel = 1
            while channel + 2 <= 512 {
                fixtures.append(try engine.patch(.rgb, at: DMXAddress(universe: u, channel: channel)))
                channel += 3
            }
        }
        XCTAssertEqual(fixtures.count, 1024 * 170)

        for (i, f) in fixtures.enumerated() {
            let v = Double(i % 256) / 255
            engine.setValues([v, 1 - v, 0.5], on: f)
        }
        let start = Date()
        let changed = engine.render()
        let elapsed = Date().timeIntervalSince(start)
        XCTAssertEqual(changed.count, 1024)
        print("Rendered \(fixtures.count) fixtures / 1024 universes in \(String(format: "%.2f", elapsed * 1000)) ms")
        // Debug builds are slow; a release build is far faster. This only
        // guards against an accidental order-of-magnitude regression.
        XCTAssertLessThan(elapsed, 1.0)
    }
}
