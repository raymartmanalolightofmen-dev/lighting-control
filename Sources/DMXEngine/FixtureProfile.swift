/// A logical fixture property. The engine stores every property as a
/// normalized value from 0 to 1 and only turns it into DMX bytes at the
/// very end of each frame.
public enum Attribute: Hashable, Sendable {
    case dimmer
    case red, green, blue, white, amber, ultraviolet
    case cyan, magenta, yellow
    case colorTemperature
    case pan, tilt
    case focus, zoom, iris
    case strobe
    case custom(String)
}

/// How many DMX channels a property uses.
public enum Resolution: Sendable {
    /// One channel, 256 steps.
    case bit8
    /// Two channels (coarse then fine), 65,536 steps.
    case bit16

    public var width: Int {
        switch self {
        case .bit8: return 1
        case .bit16: return 2
        }
    }
}

/// One property in a fixture profile, in DMX channel order.
public struct ProfileChannel: Hashable, Sendable {
    public var attribute: Attribute
    public var resolution: Resolution
    /// Normalized value (0...1) the property starts at when patched.
    public var defaultValue: Double

    public init(_ attribute: Attribute, _ resolution: Resolution = .bit8, default defaultValue: Double = 0) {
        self.attribute = attribute
        self.resolution = resolution
        self.defaultValue = defaultValue
    }
}

/// Describes the DMX layout of one fixture mode.
public struct FixtureProfile: Hashable, Sendable {
    public var name: String
    public var channels: [ProfileChannel]

    public init(name: String, channels: [ProfileChannel]) {
        precondition(!channels.isEmpty, "A profile needs at least one channel")
        precondition(Set(channels.map(\.attribute)).count == channels.count,
                     "Each attribute may appear only once in a profile")
        self.name = name
        self.channels = channels
    }

    /// Number of consecutive DMX channels the fixture occupies.
    public var footprint: Int {
        channels.reduce(0) { $0 + $1.resolution.width }
    }
}

extension FixtureProfile {
    /// 3-channel RGB fixture (LED pixel, simple PAR).
    public static let rgb = FixtureProfile(name: "Generic RGB", channels: [
        ProfileChannel(.red), ProfileChannel(.green), ProfileChannel(.blue),
    ])

    /// 4-channel dimmer + RGB fixture.
    public static let dimmerRGB = FixtureProfile(name: "Generic Dimmer RGB", channels: [
        ProfileChannel(.dimmer), ProfileChannel(.red), ProfileChannel(.green), ProfileChannel(.blue),
    ])

    /// Moving head with 16-bit pan/tilt and dimmer.
    public static let movingHead16 = FixtureProfile(name: "Generic Moving Head 16-bit", channels: [
        ProfileChannel(.pan, .bit16, default: 0.5),
        ProfileChannel(.tilt, .bit16, default: 0.5),
        ProfileChannel(.dimmer, .bit16),
        ProfileChannel(.red), ProfileChannel(.green), ProfileChannel(.blue), ProfileChannel(.white),
        ProfileChannel(.strobe),
    ])
}
