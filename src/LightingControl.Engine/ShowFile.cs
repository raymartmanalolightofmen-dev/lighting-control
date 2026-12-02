using System.Text.Json;

namespace LightingControl.Engine;

/// <summary>Saved stage: which fixtures are patched where, and where they sit on the stage.</summary>
public static class ShowFile
{
    public const int CurrentVersion = 1;
    public const string Extension = ".lcshow";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public sealed record FixtureEntry(string Name, string Type, int Universe, int Channel, double X, double Y);

    public sealed record Document(int Version, List<FixtureEntry> Fixtures);

    public static string Serialize(Show show)
    {
        var entries = show.Fixtures.Select(f => new FixtureEntry(
            f.Name,
            FixtureLibrary.Match(f.Profile, f.Kind)?.Key ?? throw new InvalidOperationException($"{f.Name} uses a fixture type that can't be saved yet."),
            f.Address.Universe + 1, f.Address.Channel, Math.Round(f.X, 4), Math.Round(f.Y, 4))).ToList();
        return JsonSerializer.Serialize(new Document(CurrentVersion, entries), Options);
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

    /// <summary>Patches every fixture in the document into an (empty) show.</summary>
    public static void Apply(Document doc, Show show)
    {
        foreach (var e in doc.Fixtures)
        {
            var item = FixtureLibrary.Find(e.Type) ?? throw new InvalidDataException($"Unknown fixture type \"{e.Type}\".");
            show.Add(item.Profile, new DmxAddress(e.Universe - 1, e.Channel), e.Name, item.Kind, e.X, e.Y);
        }
    }
}
