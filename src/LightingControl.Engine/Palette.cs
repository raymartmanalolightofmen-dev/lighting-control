namespace LightingControl.Engine;

/// <summary>Values a preset sets on one fixture. Missing values are left to lower layers.</summary>
public sealed record PresetValues(Rgb? Color = null, double? Dimmer = null, double? Pan = null, double? Tilt = null);

public enum PaletteKind { Folder, Preset, Sequence }

/// <summary>A folder, preset or sequence in the preset palette.</summary>
public sealed class PaletteItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required PaletteKind Kind { get; init; }
    public Guid? ParentId { get; set; }

    /// <summary>Preset: values per fixture id.</summary>
    public Dictionary<int, PresetValues> Values { get; init; } = new();

    /// <summary>Sequence: preset ids, one per step.</summary>
    public List<Guid> Steps { get; init; } = new();
    public bool Loop { get; set; } = true;
    /// <summary>Sequence timing follows the BPM (StepBeats per step) instead of HoldSeconds.</summary>
    public bool BeatSync { get; set; }
    public double StepBeats { get; set; } = 1;
    public double HoldSeconds { get; set; } = 1;
    /// <summary>Part of each step spent crossfading from the previous step, 0..1.</summary>
    public double Fade { get; set; } = 0.5;
}

/// <summary>Presets, sequences and the folders they're organised in.</summary>
public sealed class Palette
{
    public List<PaletteItem> Items { get; } = new();

    public PaletteItem? Find(Guid id) => Items.FirstOrDefault(i => i.Id == id);

    public IEnumerable<PaletteItem> Children(Guid? parentId) => Items.Where(i => i.ParentId == parentId);

    public PaletteItem AddFolder(string name, Guid? parent = null) =>
        Add(new PaletteItem { Name = name, Kind = PaletteKind.Folder, ParentId = ValidParent(parent) });

    public PaletteItem AddPreset(string name, Dictionary<int, PresetValues> values, Guid? parent = null) =>
        Add(new PaletteItem { Name = name, Kind = PaletteKind.Preset, ParentId = ValidParent(parent), Values = values });

    public PaletteItem AddSequence(string name, IEnumerable<Guid> steps, Guid? parent = null) =>
        Add(new PaletteItem
        {
            Name = name, Kind = PaletteKind.Sequence, ParentId = ValidParent(parent),
            Steps = steps.Where(s => Find(s)?.Kind == PaletteKind.Preset).ToList(),
        });

    /// <summary>Removes an item; folders take their contents with them. Returns removed ids.</summary>
    public List<Guid> Remove(Guid id)
    {
        var removed = new List<Guid>();
        void Collect(Guid i)
        {
            removed.Add(i);
            foreach (var child in Children(i).ToList()) Collect(child.Id);
        }
        if (Find(id) is null) return removed;
        Collect(id);
        Items.RemoveAll(i => removed.Contains(i.Id));
        foreach (var seq in Items.Where(i => i.Kind == PaletteKind.Sequence)) seq.Steps.RemoveAll(removed.Contains);
        return removed;
    }

    /// <summary>Moves an item into a folder (or the top level). Refuses to move a folder into itself.</summary>
    public void Move(Guid id, Guid? newParent)
    {
        if (Find(id) is not { } item) return;
        for (var p = newParent; p is not null; p = Find(p.Value)?.ParentId)
            if (p == id) return;
        item.ParentId = ValidParent(newParent);
    }

    /// <summary>Forgets values for fixtures that no longer exist.</summary>
    public void ForgetFixture(int fixtureId)
    {
        foreach (var p in Items) p.Values.Remove(fixtureId);
    }

    private PaletteItem Add(PaletteItem item)
    {
        Items.Add(item);
        return item;
    }

    private Guid? ValidParent(Guid? parent) => parent is { } p && Find(p)?.Kind == PaletteKind.Folder ? p : null;
}

public enum ControlKind { Button, GroupFader, SpeedFader }

/// <summary>A button or fader on the control panel.</summary>
public sealed class ControlItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required ControlKind Kind { get; init; }
    /// <summary>Button: the preset or sequence it toggles.</summary>
    public Guid? Target { get; set; }
    /// <summary>Group fader: the fixtures whose intensity it scales.</summary>
    public List<int> Fixtures { get; init; } = new();
    public double Value { get; set; } = 1;
}

/// <summary>Running playback of a preset or sequence on the control panel.</summary>
internal sealed record ActivePlayback(Guid ItemId, double StartedAt);

/// <summary>Tap tempo: averages the last few taps into a BPM.</summary>
public sealed class TapTempo
{
    private readonly List<double> _taps = new();

    /// <summary>Records a tap at <paramref name="now"/> seconds. Returns the new BPM once there are 2+ taps.</summary>
    public double? Tap(double now)
    {
        if (_taps.Count > 0 && now - _taps[^1] > 2.5) _taps.Clear();   // long pause starts a new count
        _taps.Add(now);
        if (_taps.Count > 5) _taps.RemoveAt(0);
        if (_taps.Count < 2) return null;
        double avg = (_taps[^1] - _taps[0]) / (_taps.Count - 1);
        return avg > 0 ? Math.Clamp(60 / avg, 20, 300) : null;
    }
}
