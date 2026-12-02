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
    public required string Name { get; set; }
    public required FixtureKind Kind { get; init; }
    public required FixtureProfile Profile { get; init; }
    public required DmxAddress Address { get; set; }
    /// <summary>Position on the stage preview, 0..1.</summary>
    public required double X { get; set; }
    public required double Y { get; set; }
    public bool HasDimmer => Profile.Has(Attribute.Dimmer);
    public bool HasColor => Profile.Has(Attribute.Red);
    public bool HasPosition => Profile.Has(Attribute.Pan);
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
/// The show layer: the patched stage (fixtures, names, positions) and what the
/// operator asked for (colours, levels, positions, effects), turned into
/// logical fixture values in the engine every frame.
/// </summary>
public sealed class Show(DmxEngine engine)
{
    private readonly Dictionary<int, ShowFixture> _byId = new();
    private double _phase;

    public DmxEngine Engine { get; } = engine;
    /// <summary>Fixtures in stage order. Ids are stable and never reused.</summary>
    public List<ShowFixture> Fixtures { get; } = new();
    public double Master { get; set; } = 1;
    public Effect Effect { get; set; } = Effect.None;
    public double Speed { get; set; } = 0.4;
    public bool Blackout { get; set; }

    public ShowFixture? Find(int id) => _byId.GetValueOrDefault(id);

    /// <summary>Patches a fixture. With no address, uses the first free one.</summary>
    public ShowFixture Add(FixtureProfile profile, DmxAddress? address, string name, FixtureKind kind, double x, double y)
    {
        var at = address ?? Engine.FindFreeAddress(profile.Footprint)
            ?? throw new PatchException(PatchErrorKind.DoesNotFit, "There are no free channels left for this fixture.");
        int id = Engine.Patch(profile, at);
        var f = new ShowFixture { Id = id, Name = name, Kind = kind, Profile = profile, Address = at, X = Clamp01(x), Y = Clamp01(y) };
        Fixtures.Add(f);
        _byId[id] = f;
        return f;
    }

    public ShowFixture Add(FixtureProfile profile, DmxAddress address, string name, FixtureKind kind, double x, double y) =>
        Add(profile, (DmxAddress?)address, name, kind, x, y);

    public void Remove(int id)
    {
        if (!_byId.Remove(id, out var f)) return;
        Engine.Unpatch(id);
        Fixtures.Remove(f);
    }

    public void Clear()
    {
        foreach (var f in Fixtures.ToList()) Remove(f.Id);
    }

    public void Move(int id, double x, double y)
    {
        if (Find(id) is { } f)
        {
            f.X = Clamp01(x);
            f.Y = Clamp01(y);
        }
    }

    public void Readdress(int id, DmxAddress address)
    {
        if (Find(id) is not { } f) return;
        Engine.Readdress(id, address);
        f.Address = address;
    }

    /// <summary>Next unused name like "PAR 7" for a new fixture.</summary>
    public string NextName(string prefix)
    {
        int n = 1;
        var names = Fixtures.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        while (names.Contains($"{prefix} {n}")) n++;
        return $"{prefix} {n}";
    }

    public void Apply(FixtureChange c)
    {
        var targets = c.Ids ?? Fixtures.Select(f => f.Id).ToList();
        foreach (int id in targets)
        {
            if (Find(id) is not { } f) continue;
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
        for (int index = 0; index < Fixtures.Count; index++)
        {
            var f = Fixtures[index];
            var color = f.Color;
            double level = f.Dimmer, pan = f.Pan, tilt = f.Tilt;
            double offset = (double)index / count;
            switch (Effect)
            {
                case Effect.Rainbow:
                    color = Rgb.FromHue(_phase + offset);
                    break;
                case Effect.Pulse:
                    level *= 0.5 + 0.5 * Math.Sin(2 * Math.PI * (_phase * 2 + offset));
                    break;
                case Effect.Chase:
                    level *= index == lit ? 1 : 0.08;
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
            f.Output = (f.HasColor ? color : Rgb.White).Scale(final);
            f.LivePan = pan;
            f.LiveTilt = tilt;
        }
    }

    private static double Clamp01(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
}

/// <summary>A fixture type the designer can place on the stage.</summary>
public sealed record LibraryItem(string Key, string Label, string ShortName, FixtureKind Kind, FixtureProfile Profile);

/// <summary>Built-in generic fixture types. A full fixture library comes later.</summary>
public static class FixtureLibrary
{
    public static readonly FixtureProfile Dimmer = new("Generic Dimmer", new ProfileChannel(Attribute.Dimmer));

    public static readonly IReadOnlyList<LibraryItem> Items = new LibraryItem[]
    {
        new("par-dimmer-rgb", "LED PAR (Dimmer + RGB, 4 ch)", "PAR", FixtureKind.Par, FixtureProfile.DimmerRgb),
        new("par-rgb", "LED PAR (RGB, 3 ch)", "PAR", FixtureKind.Par, FixtureProfile.Rgb),
        new("pixel-rgb", "LED pixel (RGB, 3 ch)", "Pixel", FixtureKind.Pixel, FixtureProfile.Rgb),
        new("moving-head", "Moving head (16-bit, 13 ch)", "Head", FixtureKind.MovingHead, FixtureProfile.MovingHead16),
        new("dimmer", "Dimmer channel (1 ch)", "Dimmer", FixtureKind.Par, Dimmer),
    };

    public static LibraryItem? Find(string key) => Items.FirstOrDefault(i => i.Key == key);

    /// <summary>Library entry for an existing fixture, used when saving.</summary>
    public static LibraryItem? Match(FixtureProfile profile, FixtureKind kind) =>
        Items.FirstOrDefault(i => i.Profile == profile && i.Kind == kind) ?? Items.FirstOrDefault(i => i.Profile == profile);
}
