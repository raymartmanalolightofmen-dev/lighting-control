namespace LightingControl.Engine;

/// <summary>Where a fixture starts: universe (0-based) and DMX channel (1..512).</summary>
public readonly record struct DmxAddress(int Universe, int Channel)
{
    public override string ToString() => $"{Universe + 1}.{Channel}";
}

public enum PatchErrorKind { UniverseOutOfRange, ChannelOutOfRange, DoesNotFit, Overlap }

public sealed class PatchException(PatchErrorKind kind, string message, int? existingFixture = null)
    : Exception(message)
{
    public PatchErrorKind Kind { get; } = kind;
    public int? ExistingFixture { get; } = existingFixture;
}

/// <summary>
/// Holds the logical state of every patched fixture and renders it to DMX.
/// Sized for large rigs: 1,024 universes (524,288 channels) by default.
/// Patching compiles each fixture into flat render operations, so a frame is
/// one tight loop over plain arrays. Not thread-safe; callers serialize access.
/// </summary>
public sealed class DmxEngine
{
    public const int ChannelsPerUniverse = 512;
    public const int DefaultUniverseCount = 1024;

    private readonly record struct RenderOp(int ValueIndex, int Offset, bool Wide);

    private sealed record FixtureRecord(FixtureProfile Profile, DmxAddress Address, int FirstValue, Dictionary<Attribute, int> AttributeIndex);

    private readonly List<double> _values = new();
    private readonly List<RenderOp> _ops = new();
    private readonly List<FixtureRecord?> _fixtures = new();   // null = removed; ids are never reused
    private readonly HashSet<int> _pendingChanged = new();       // universes zeroed by unpatch/readdress
    private readonly int[] _occupancy;      // fixture id + 1 per channel, 0 = free
    private readonly bool[] _universeInUse;

    public DmxEngine(int universeCount = DefaultUniverseCount)
    {
        if (universeCount <= 0) throw new ArgumentOutOfRangeException(nameof(universeCount));
        UniverseCount = universeCount;
        Output = new byte[universeCount * ChannelsPerUniverse];
        _occupancy = new int[universeCount * ChannelsPerUniverse];
        _universeInUse = new bool[universeCount];
    }

    public int UniverseCount { get; }

    /// <summary>Rendered DMX bytes for all universes, back to back.</summary>
    public byte[] Output { get; }

    public int FixtureCount => _fixtures.Count(f => f is not null);

    public bool IsPatched(int fixture) => fixture >= 0 && fixture < _fixtures.Count && _fixtures[fixture] is not null;

    public int UniversesInUse => _universeInUse.Count(u => u);

    public bool IsUniverseInUse(int universe) => _universeInUse[universe];

    public DmxAddress AddressOf(int fixture) => Record(fixture).Address;

    public FixtureProfile ProfileOf(int fixture) => Record(fixture).Profile;

    /// <summary>Patches a fixture and returns its id.</summary>
    public int Patch(FixtureProfile profile, DmxAddress address)
    {
        int start = ValidateAddress(profile, address, ignoreFixture: null);
        int id = _fixtures.Count;
        int firstValue = _values.Count;
        var index = new Dictionary<Attribute, int>();
        int offset = start;
        for (int i = 0; i < profile.Channels.Count; i++)
        {
            var c = profile.Channels[i];
            index[c.Attribute] = firstValue + i;
            _values.Add(Clamp(c.Default));
            _ops.Add(new RenderOp(firstValue + i, offset, c.Wide));
            offset += c.Width;
        }
        Array.Fill(_occupancy, id + 1, start, profile.Footprint);
        _universeInUse[address.Universe] = true;
        _fixtures.Add(new FixtureRecord(profile, address, firstValue, index));
        return id;
    }

    /// <summary>Removes a fixture. Its channels are set to 0 on the next frame.</summary>
    public void Unpatch(int fixture)
    {
        var r = Record(fixture);
        int start = StartOf(r.Address);
        ReleaseChannels(r, start);
        int first = r.FirstValue, count = r.Profile.Channels.Count;
        _ops.RemoveAll(op => op.ValueIndex >= first && op.ValueIndex < first + count);
        _fixtures[fixture] = null;
        RefreshUniverseInUse(r.Address.Universe);
    }

    /// <summary>Moves a fixture to a new DMX address. Throws PatchException if it can't go there.</summary>
    public void Readdress(int fixture, DmxAddress address)
    {
        var r = Record(fixture);
        int newStart = ValidateAddress(r.Profile, address, ignoreFixture: fixture);
        int oldStart = StartOf(r.Address);
        ReleaseChannels(r, oldStart);
        int first = r.FirstValue, count = r.Profile.Channels.Count;
        for (int i = 0; i < _ops.Count; i++)
        {
            var op = _ops[i];
            if (op.ValueIndex >= first && op.ValueIndex < first + count)
                _ops[i] = op with { Offset = newStart + (op.Offset - oldStart) };
        }
        Array.Fill(_occupancy, fixture + 1, newStart, r.Profile.Footprint);
        _fixtures[fixture] = r with { Address = address };
        _universeInUse[address.Universe] = true;
        RefreshUniverseInUse(r.Address.Universe);
        _pendingChanged.Add(address.Universe);
    }

    /// <summary>First address with <paramref name="footprint"/> free consecutive channels, searching from <paramref name="startUniverse"/>.</summary>
    public DmxAddress? FindFreeAddress(int footprint, int startUniverse = 0)
    {
        for (int u = Math.Max(0, startUniverse); u < UniverseCount; u++)
        {
            int run = 0;
            for (int c = 0; c < ChannelsPerUniverse; c++)
            {
                run = _occupancy[u * ChannelsPerUniverse + c] == 0 ? run + 1 : 0;
                if (run == footprint) return new DmxAddress(u, c - footprint + 2);
            }
        }
        return null;
    }

    private int ValidateAddress(FixtureProfile profile, DmxAddress address, int? ignoreFixture)
    {
        var (universe, channel) = (address.Universe, address.Channel);
        if (universe < 0 || universe >= UniverseCount)
            throw new PatchException(PatchErrorKind.UniverseOutOfRange, $"Universe {universe + 1} does not exist.");
        if (channel < 1 || channel > ChannelsPerUniverse)
            throw new PatchException(PatchErrorKind.ChannelOutOfRange, $"Channel {channel} is outside 1-512.");
        if (channel + profile.Footprint - 1 > ChannelsPerUniverse)
            throw new PatchException(PatchErrorKind.DoesNotFit, $"{profile.Name} needs {profile.Footprint} channels and does not fit at {address}.");
        int start = StartOf(address);
        for (int o = start; o < start + profile.Footprint; o++)
        {
            int owner = _occupancy[o] - 1;
            if (owner >= 0 && owner != ignoreFixture)
                throw new PatchException(PatchErrorKind.Overlap, $"Channels at {address} are already used by fixture {owner}.", owner);
        }
        return start;
    }

    private static int StartOf(DmxAddress a) => a.Universe * ChannelsPerUniverse + (a.Channel - 1);

    private void ReleaseChannels(FixtureRecord r, int start)
    {
        Array.Clear(_occupancy, start, r.Profile.Footprint);
        Array.Clear(Output, start, r.Profile.Footprint);
        _pendingChanged.Add(r.Address.Universe);
    }

    private void RefreshUniverseInUse(int universe)
    {
        int start = universe * ChannelsPerUniverse;
        _universeInUse[universe] = Array.FindIndex(_occupancy, start, ChannelsPerUniverse, v => v != 0) >= 0;
    }

    /// <summary>Sets one property (0..1). Properties the fixture lacks are ignored.</summary>
    public void SetValue(int fixture, Attribute attribute, double value)
    {
        if (Record(fixture).AttributeIndex.TryGetValue(attribute, out int i)) _values[i] = Clamp(value);
    }

    /// <summary>Sets properties in the profile's channel order. Fast path for effects.</summary>
    public void SetValues(int fixture, ReadOnlySpan<double> values)
    {
        var r = Record(fixture);
        int n = Math.Min(values.Length, r.Profile.Channels.Count);
        for (int i = 0; i < n; i++) _values[r.FirstValue + i] = Clamp(values[i]);
    }

    public double? GetValue(int fixture, Attribute attribute) =>
        Record(fixture).AttributeIndex.TryGetValue(attribute, out int i) ? _values[i] : null;

    public bool HasAttribute(int fixture, Attribute attribute) => Record(fixture).AttributeIndex.ContainsKey(attribute);

    /// <summary>Turns logical values into DMX bytes. Returns universes whose bytes changed, ascending.</summary>
    public List<int> Render()
    {
        var output = Output;
        var changed = new bool[UniverseCount];
        foreach (int u in _pendingChanged) changed[u] = true;
        _pendingChanged.Clear();
        var values = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_values);
        var ops = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_ops);
        foreach (ref readonly var op in ops)
        {
            double v = values[op.ValueIndex];
            int o = op.Offset;
            if (op.Wide)
            {
                int x = (int)Math.Round(v * 65535, MidpointRounding.AwayFromZero);
                byte hi = (byte)(x >> 8), lo = (byte)(x & 0xFF);
                if (output[o] != hi || output[o + 1] != lo)
                {
                    output[o] = hi;
                    output[o + 1] = lo;
                    changed[o / ChannelsPerUniverse] = true;
                }
            }
            else
            {
                byte b = (byte)Math.Round(v * 255, MidpointRounding.AwayFromZero);
                if (output[o] != b)
                {
                    output[o] = b;
                    changed[o / ChannelsPerUniverse] = true;
                }
            }
        }
        var result = new List<int>();
        for (int u = 0; u < changed.Length; u++) if (changed[u]) result.Add(u);
        return result;
    }

    /// <summary>One universe's 512 rendered bytes (no copy).</summary>
    public ReadOnlyMemory<byte> Universe(int universe)
    {
        if (universe < 0 || universe >= UniverseCount) throw new ArgumentOutOfRangeException(nameof(universe));
        return new ReadOnlyMemory<byte>(Output, universe * ChannelsPerUniverse, ChannelsPerUniverse);
    }

    private FixtureRecord Record(int fixture) =>
        fixture >= 0 && fixture < _fixtures.Count && _fixtures[fixture] is { } r ? r : throw new ArgumentOutOfRangeException(nameof(fixture), $"No fixture with id {fixture}.");

    private static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);
}
