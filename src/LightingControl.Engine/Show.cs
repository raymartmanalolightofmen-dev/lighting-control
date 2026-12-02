namespace LightingControl.Engine;

public readonly record struct Rgb(double R, double G, double B)
{
    public static readonly Rgb White = new(1, 1, 1);
    public static readonly Rgb Black = new(0, 0, 0);

    public Rgb Scale(double k) => new(R * k, G * k, B * k);
    public double Brightness => Math.Max(R, Math.Max(G, B));
    public Rgb Clamped() => new(Math.Clamp(R, 0, 1), Math.Clamp(G, 0, 1), Math.Clamp(B, 0, 1));

    public static Rgb FromHue(double h)
    {
        double x6 = (h - Math.Floor(h)) * 6;
        double x = 1 - Math.Abs(x6 % 2 - 1);
        return ((int)Math.Floor(x6) % 6) switch
        {
            0 => new(1, x, 0),
            1 => new(x, 1, 0),
            2 => new(0, 1, x),
            3 => new(0, x, 1),
            4 => new(x, 0, 1),
            _ => new(1, 0, x),
        };
    }
}

public enum Effect { None, Rainbow, Pulse, Chase, Circle }

public enum FixtureKind { Par, Pixel, MovingHead }

public sealed class ShowFixture
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required FixtureKind Kind { get; init; }
    public required DmxAddress Address { get; init; }
    /// <summary>Position on the stage preview, 0..1.</summary>
    public required double X { get; init; }
    public required double Y { get; init; }
    public required bool HasDimmer { get; init; }
    public required bool HasPosition { get; init; }
    public Rgb Color { get; set; } = Rgb.White;
    public double Dimmer { get; set; } = 1;
    public double Pan { get; set; } = 0.5;
    public double Tilt { get; set; } = 0.5;
    /// <summary>What the fixture shows after effects and master.</summary>
    public Rgb Output { get; set; } = Rgb.Black;
    public double LivePan { get; set; } = 0.5;
    public double LiveTilt { get; set; } = 0.5;
}

public sealed record FixtureChange(IReadOnlyList<int>? Ids = null, Rgb? Color = null, double? Dimmer = null, double? Pan = null, double? Tilt = null);

public sealed record ShowChange(double? Master = null, Effect? Effect = null, double? Speed = null, bool? Blackout = null);

/// <summary>
/// The show layer: what the operator asked for (colours, levels, positions,
/// effects), turned into logical fixture values in the engine every frame.
/// </summary>
public sealed class Show(DmxEngine engine)
{
    private double _phase;

    public DmxEngine Engine { get; } = engine;
    public List<ShowFixture> Fixtures { get; } = new();
    public double Master { get; set; } = 1;
    public Effect Effect { get; set; } = Effect.None;
    public double Speed { get; set; } = 0.4;
    public bool Blackout { get; set; }

    public ShowFixture Add(FixtureProfile profile, DmxAddress address, string name, FixtureKind kind, double x, double y)
    {
        int id = Engine.Patch(profile, address);
        if (id != Fixtures.Count) throw new InvalidOperationException("Show fixtures must be patched through the show.");
        var f = new ShowFixture
        {
            Id = id, Name = name, Kind = kind, Address = address, X = x, Y = y,
            HasDimmer = profile.Has(Attribute.Dimmer),
            HasPosition = profile.Has(Attribute.Pan),
        };
        Fixtures.Add(f);
        return f;
    }

    public void Apply(FixtureChange c)
    {
        var targets = c.Ids ?? Fixtures.Select(f => f.Id).ToList();
        foreach (int id in targets)
        {
            if (id < 0 || id >= Fixtures.Count) continue;
            var f = Fixtures[id];
            if (c.Color is { } color) f.Color = color.Clamped();
            if (c.Dimmer is { } d) f.Dimmer = Clamp01(d);
            if (c.Pan is { } p) f.Pan = Clamp01(p);
            if (c.Tilt is { } t) f.Tilt = Clamp01(t);
        }
    }

    public void Apply(ShowChange c)
    {
        if (c.Master is { } m) Master = Clamp01(m);
        if (c.Speed is { } s) Speed = Clamp01(s);
        if (c.Blackout is { } b) Blackout = b;
        if (c.Effect is { } e && Enum.IsDefined(e)) Effect = e;
    }

    /// <summary>Advances effects by <paramref name="dt"/> seconds and writes values into the engine.</summary>
    public void Step(double dt)
    {
        _phase += dt * (0.05 + Speed * 1.5);
        int count = Math.Max(Fixtures.Count, 1);
        double master = Blackout ? 0 : Master;
        int lit = (int)Math.Floor(_phase * count * 2) % count;
        foreach (var f in Fixtures)
        {
            var color = f.Color;
            double level = f.Dimmer, pan = f.Pan, tilt = f.Tilt;
            double offset = (double)f.Id / count;
            switch (Effect)
            {
                case Effect.Rainbow:
                    color = Rgb.FromHue(_phase + offset);
                    break;
                case Effect.Pulse:
                    level *= 0.5 + 0.5 * Math.Sin(2 * Math.PI * (_phase * 2 + offset));
                    break;
                case Effect.Chase:
                    level *= f.Id == lit ? 1 : 0.08;
                    break;
                case Effect.Circle when f.HasPosition:
                    double a = 2 * Math.PI * (_phase + offset);
                    pan = 0.5 + 0.2 * Math.Cos(a);
                    tilt = 0.5 + 0.2 * Math.Sin(a);
                    break;
            }
            double final = level * master;
            if (f.HasDimmer)
            {
                Engine.SetValue(f.Id, Attribute.Dimmer, final);
                Engine.SetValue(f.Id, Attribute.Red, color.R);
                Engine.SetValue(f.Id, Attribute.Green, color.G);
                Engine.SetValue(f.Id, Attribute.Blue, color.B);
            }
            else
            {
                Engine.SetValue(f.Id, Attribute.Red, color.R * final);
                Engine.SetValue(f.Id, Attribute.Green, color.G * final);
                Engine.SetValue(f.Id, Attribute.Blue, color.B * final);
            }
            if (f.HasPosition)
            {
                Engine.SetValue(f.Id, Attribute.Pan, pan);
                Engine.SetValue(f.Id, Attribute.Tilt, tilt);
            }
            f.Output = color.Scale(final);
            f.LivePan = pan;
            f.LiveTilt = tilt;
        }
    }

    private static double Clamp01(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
}
