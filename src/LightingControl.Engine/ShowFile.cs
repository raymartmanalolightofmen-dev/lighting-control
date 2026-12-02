using System.Text.Json;
using System.Text.Json.Serialization;

namespace LightingControl.Engine;

/// <summary>
/// Saved show: patched fixtures and their stage positions, the preset palette,
/// the control panel and the tempo. Fixtures are referenced by their position
/// in the file, so ids can differ after loading.
/// </summary>
public static class ShowFile
{
    public const int CurrentVersion = 2;
    public const string Extension = ".lcshow";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public sealed record FixtureEntry(string Name, string Type, int Universe, int Channel, double X, double Y);

    public sealed record ValueEntry(int Fixture, double? R = null, double? G = null, double? B = null,
        double? Dimmer = null, double? Pan = null, double? Tilt = null);

    public sealed record PaletteEntry(Guid Id, string Name, PaletteKind Kind, Guid? Parent = null,
        List<ValueEntry>? Values = null, List<Guid>? Steps = null, bool Loop = true, bool BeatSync = false,
        double StepBeats = 1, double HoldSeconds = 1, double Fade = 0.5);

    public sealed record ControlEntry(Guid Id, string Name, ControlKind Kind, Guid? Target = null, List<int>? Fixtures = null, double Value = 1);

    public sealed record Document(int Version, List<FixtureEntry> Fixtures, List<PaletteEntry>? Palette = null,
        List<ControlEntry>? Panel = null, double Bpm = 120, bool SyncEffectsToBeat = false);

    public static string Serialize(Show show)
    {
        var indexOf = show.Fixtures.Select((f, i) => (f.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var fixtures = show.Fixtures.Select(f => new FixtureEntry(
            f.Name,
            FixtureLibrary.Match(f.Profile, f.Kind)?.Key ?? throw new InvalidOperationException($"{f.Name} uses a fixture type that can't be saved yet."),
            f.Address.Universe + 1, f.Address.Channel, Math.Round(f.X, 4), Math.Round(f.Y, 4))).ToList();

        var palette = show.Palette.Items.Select(p => new PaletteEntry(
            p.Id, p.Name, p.Kind, p.ParentId,
            p.Kind == PaletteKind.Preset
                ? p.Values.Where(kv => indexOf.ContainsKey(kv.Key)).Select(kv => new ValueEntry(indexOf[kv.Key],
                    kv.Value.Color?.R, kv.Value.Color?.G, kv.Value.Color?.B, kv.Value.Dimmer, kv.Value.Pan, kv.Value.Tilt)).ToList()
                : null,
            p.Kind == PaletteKind.Sequence ? p.Steps.ToList() : null,
            p.Loop, p.BeatSync, p.StepBeats, p.HoldSeconds, p.Fade)).ToList();

        var panel = show.Panel.Select(c => new ControlEntry(c.Id, c.Name, c.Kind, c.Target,
            c.Kind == ControlKind.GroupFader ? c.Fixtures.Where(indexOf.ContainsKey).Select(id => indexOf[id]).ToList() : null,
            c.Value)).ToList();

        return JsonSerializer.Serialize(new Document(CurrentVersion, fixtures, palette, panel, show.Bpm, show.SyncEffectsToBeat), Options);
    }

    public static Document Parse(string json)
    {
        Document? doc;
        try
        {
            doc = JsonSerializer.Deserialize<Document>(json, Options);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("This isn't a valid show file.", e);
        }
        if (doc?.Fixtures is null) throw new InvalidDataException("This isn't a valid show file.");
        if (doc.Version > CurrentVersion) throw new InvalidDataException("This show was saved by a newer version of the app.");
        return doc;
    }

    /// <summary>Loads the document into an (empty) show.</summary>
    public static void Apply(Document doc, Show show)
    {
        var ids = new List<int>();
        foreach (var e in doc.Fixtures)
        {
            var item = FixtureLibrary.Find(e.Type) ?? throw new InvalidDataException($"Unknown fixture type \"{e.Type}\".");
            ids.Add(show.Add(item.Profile, new DmxAddress(e.Universe - 1, e.Channel), e.Name, item.Kind, e.X, e.Y).Id);
        }
        int? Fixture(int index) => index >= 0 && index < ids.Count ? ids[index] : null;

        foreach (var p in doc.Palette ?? new())
        {
            var item = new PaletteItem
            {
                Id = p.Id, Name = p.Name, Kind = p.Kind, ParentId = p.Parent,
                Loop = p.Loop, BeatSync = p.BeatSync, StepBeats = p.StepBeats, HoldSeconds = p.HoldSeconds, Fade = p.Fade,
                Steps = p.Steps?.ToList() ?? new(),
            };
            foreach (var v in p.Values ?? new())
            {
                if (Fixture(v.Fixture) is not { } id) continue;
                Rgb? color = v.R is { } r && v.G is { } g && v.B is { } b ? new Rgb(r, g, b) : null;
                item.Values[id] = new PresetValues(color, v.Dimmer, v.Pan, v.Tilt);
            }
            show.Palette.Items.Add(item);
        }
        foreach (var c in doc.Panel ?? new())
        {
            show.Panel.Add(new ControlItem
            {
                Id = c.Id, Name = c.Name, Kind = c.Kind, Target = c.Target, Value = c.Value,
                Fixtures = (c.Fixtures ?? new()).Select(Fixture).OfType<int>().ToList(),
            });
        }
        show.Bpm = doc.Bpm;
        show.SyncEffectsToBeat = doc.SyncEffectsToBeat;
    }
}
