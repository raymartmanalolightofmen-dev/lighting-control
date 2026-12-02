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
    private readonly List<ActivePlayback> _active = new();
    private readonly TapTempo _tap = new();
    private double _phase;
    private double _beatPhase;

    public DmxEngine Engine { get; } = engine;
    /// <summary>Fixtures in stage order. Ids are stable and never reused.</summary>
    public List<ShowFixture> Fixtures { get; } = new();
    public double Master { get; set; } = 1;
    public Effect Effect { get; set; } = Effect.None;
    public double Speed { get; set; } = 0.4;
    public bool Blackout { get; set; }

    public Palette Palette { get; } = new();
    public List<ControlItem> Panel { get; } = new();

    private double _bpm = 120;
    public double Bpm
    {
        get => _bpm;
        set => _bpm = double.IsFinite(value) ? Math.Clamp(value, 20, 300) : 120;
    }

    /// <summary>When on, effects run one cycle per bar (4 beats) at the current BPM instead of using Speed.</summary>
    public bool SyncEffectsToBeat { get; set; }

    /// <summary>Show clock in seconds (advances with Step).</summary>
    public double Time { get; private set; }

    /// <summary>Position within the current beat, 0..1, for blinking the BPM light.</summary>
    public double BeatPhase => _beatPhase - Math.Floor(_beatPhase);

    public IReadOnlyList<Guid> ActiveItems => _active.Select(a => a.ItemId).ToList();

    public bool IsActive(Guid id) => _active.Any(a => a.ItemId == id);

    /// <summary>Starts a preset or sequence as a layer above the programmer. The newest layer wins.</summary>
    public void Activate(Guid id)
    {
        if (Palette.Find(id) is not { Kind: not PaletteKind.Folder }) return;
        _active.RemoveAll(a => a.ItemId == id);
        _active.Add(new ActivePlayback(id, Time));
    }

    public void Deactivate(Guid id) => _active.RemoveAll(a => a.ItemId == id);

    public bool Toggle(Guid id)
    {
        if (IsActive(id))
        {
            Deactivate(id);
            return false;
        }
        Activate(id);
        return IsActive(id);
    }

    public void ReleaseAll() => _active.Clear();

    public void TapTempo()
    {
        if (_tap.Tap(Time) is { } bpm) Bpm = Math.Round(bpm, 1);
    }

    /// <summary>Copies a preset's values into the programmer (the base layer).</summary>
    public void ApplyPresetToProgrammer(Guid id)
    {
        if (Palette.Find(id) is not { Kind: PaletteKind.Preset } preset) return;
        foreach (var (fixtureId, v) in preset.Values)
        {
            if (Find(fixtureId) is not { } f) continue;
            if (v.Color is { } c) f.Color = c;
            if (v.Dimmer is { } d) f.Dimmer = d;
            if (v.Pan is { } p) f.Pan = p;
            if (v.Tilt is { } t) f.Tilt = t;
        }
    }

    /// <summary>Builds preset values from the programmer for the given fixtures.</summary>
    public Dictionary<int, PresetValues> Capture(IEnumerable<int> fixtureIds, bool color = true, bool dimmer = true, bool position = true)
    {
        var values = new Dictionary<int, PresetValues>();
        foreach (int id in fixtureIds)
        {
            if (Find(id) is not { } f) continue;
            values[id] = new PresetValues(
                color && f.HasColor ? f.Color : null,
                dimmer ? f.Dimmer : null,
                position && f.HasPosition ? f.Pan : null,
                position && f.HasPosition ? f.Tilt : null);
        }
        return values;
    }

    /// <summary>Removes a palette item and stops it, along with buttons that pointed at it.</summary>
    public void RemovePaletteItem(Guid id)
    {
        foreach (var removed in Palette.Remove(id))
        {
            Deactivate(removed);
            foreach (var b in Panel.Where(c => c.Target == removed)) b.Target = null;
        }
    }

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
        Palette.ForgetFixture(id);
        foreach (var c in Panel) c.Fixtures.Remove(id);
    }

    /// <summary>Removes every fixture, preset, sequence and control.</summary>
    public void Clear()
    {
        foreach (var f in Fixtures.ToList()) Remove(f.Id);
        _active.Clear();
        Palette.Items.Clear();
        Panel.Clear();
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
        Time += dt;
        _beatPhase += dt * Bpm / 60;
        _phase += SyncEffectsToBeat ? dt * Bpm / 60 / 4 : dt * (0.05 + Speed * 1.5);
        int count = Math.Max(Fixtures.Count, 1);
        double master = Blackout ? 0 : Master;
        int lit = (int)Math.Floor(_phase * count * 2) % count;
        var layers = _active.Select(a => (Playback: a, Item: Palette.Find(a.ItemId))).Where(l => l.Item is not null).ToList();
        var faders = Panel.Where(c => c.Kind == ControlKind.GroupFader && c.Fixtures.Count > 0).ToList();
        for (int index = 0; index < Fixtures.Count; index++)
        {
            var f = Fixtures[index];
            var color = f.Color;
            double level = f.Dimmer, pan = f.Pan, tilt = f.Tilt;
            foreach (var (playback, item) in layers)
            {
                var v = Evaluate(item!, playback, f.Id, new PresetValues(color, level, pan, tilt));
                if (v is null) continue;
                color = v.Color ?? color;
                level = v.Dimmer ?? level;
                pan = v.Pan ?? pan;
                tilt = v.Tilt ?? tilt;
            }
            foreach (var fader in faders)
                if (fader.Fixtures.Contains(f.Id)) level *= Math.Clamp(fader.Value, 0, 1);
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

    /// <summary>Values a preset or sequence layer sets on one fixture right now, or null if none.</summary>
    private PresetValues? Evaluate(PaletteItem item, ActivePlayback playback, int fixtureId, PresetValues below)
    {
        if (item.Kind == PaletteKind.Preset) return item.Values.GetValueOrDefault(fixtureId);
        if (item.Kind != PaletteKind.Sequence) return null;

        var steps = item.Steps.Select(Palette.Find).Where(p => p is { Kind: PaletteKind.Preset }).ToList();
        if (steps.Count == 0) return null;
        double stepLength = item.BeatSync ? Math.Max(item.StepBeats, 0.125) * 60 / Bpm : Math.Max(item.HoldSeconds, 0.05);
        double t = Math.Max(0, Time - playback.StartedAt);
        int index = (int)Math.Floor(t / stepLength);
        if (!item.Loop && index >= steps.Count) return steps[^1]!.Values.GetValueOrDefault(fixtureId);
        double within = t / stepLength - index;
        var current = steps[index % steps.Count]!.Values.GetValueOrDefault(fixtureId);
        var previous = index == 0 ? null : steps[(index - 1) % steps.Count]!.Values.GetValueOrDefault(fixtureId);
        double k = item.Fade <= 0 || index == 0 ? 1 : Math.Min(1, within / item.Fade);
        if (k >= 1 || (current is null && previous is null)) return current;

        // Crossfade from the previous step to this one; values missing from a step fall back to the layer below.
        var from = Merge(previous, below);
        var to = Merge(current, below);
        return new PresetValues(
            Lerp(from.Color!.Value, to.Color!.Value, k),
            Lerp(from.Dimmer!.Value, to.Dimmer!.Value, k),
            Lerp(from.Pan!.Value, to.Pan!.Value, k),
            Lerp(from.Tilt!.Value, to.Tilt!.Value, k));
    }

    private static PresetValues Merge(PresetValues? top, PresetValues below) =>
        new(top?.Color ?? below.Color, top?.Dimmer ?? below.Dimmer, top?.Pan ?? below.Pan, top?.Tilt ?? below.Tilt);

    private static double Lerp(double a, double b, double k) => a + (b - a) * k;

    private static Rgb Lerp(Rgb a, Rgb b, double k) => new(Lerp(a.R, b.R, k), Lerp(a.G, b.G, k), Lerp(a.B, b.B, k));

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
