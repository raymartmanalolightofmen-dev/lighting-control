namespace LightingControl.Engine;

/// <summary>A logical fixture property. Stored as 0..1, converted to DMX only when rendering.</summary>
public enum Attribute
{
    Dimmer,
    Red, Green, Blue, White, Amber, Ultraviolet,
    Cyan, Magenta, Yellow,
    ColorTemperature,
    Pan, Tilt,
    Focus, Zoom, Iris,
    Strobe,
}

/// <summary>One property in a fixture profile, in DMX channel order.</summary>
/// <param name="Wide">16-bit (coarse then fine) when true, otherwise 8-bit.</param>
public sealed record ProfileChannel(Attribute Attribute, bool Wide = false, double Default = 0)
{
    public int Width => Wide ? 2 : 1;
}

/// <summary>The DMX layout of one fixture mode.</summary>
public sealed record FixtureProfile
{
    public string Name { get; }
    public IReadOnlyList<ProfileChannel> Channels { get; }
    public int Footprint { get; }

    public FixtureProfile(string name, params ProfileChannel[] channels)
    {
        if (channels.Length == 0) throw new ArgumentException("A profile needs at least one channel.", nameof(channels));
        if (channels.Select(c => c.Attribute).Distinct().Count() != channels.Length)
            throw new ArgumentException($"Profile \"{name}\" lists an attribute twice.", nameof(channels));
        Name = name;
        Channels = channels;
        Footprint = channels.Sum(c => c.Width);
    }

    public bool Has(Attribute attribute) => Channels.Any(c => c.Attribute == attribute);

    public static readonly FixtureProfile Rgb = new("Generic RGB",
        new(Attribute.Red), new(Attribute.Green), new(Attribute.Blue));

    public static readonly FixtureProfile DimmerRgb = new("Generic Dimmer RGB",
        new(Attribute.Dimmer), new(Attribute.Red), new(Attribute.Green), new(Attribute.Blue));

    public static readonly FixtureProfile MovingHead16 = new("Generic Moving Head 16-bit",
        new(Attribute.Pan, Wide: true, Default: 0.5),
        new(Attribute.Tilt, Wide: true, Default: 0.5),
        new(Attribute.Dimmer, Wide: true),
        new(Attribute.Red), new(Attribute.Green), new(Attribute.Blue), new(Attribute.White),
        new(Attribute.Strobe));
}
