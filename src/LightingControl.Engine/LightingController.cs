using System.Diagnostics;

namespace LightingControl.Engine;

public enum OutputMode { DryRun, SacnMulticast, SacnUnicast, ArtNet }

public sealed record OutputSettings(OutputMode Mode = OutputMode.SacnMulticast, string? Target = null);

public sealed record FixtureState(
    int Id, string Name, string Kind, string Profile, int Universe, int Channel, int Footprint, double X, double Y,
    bool HasDimmer, bool HasColor, bool HasPosition, ColorState Color, double Dimmer, double Pan, double Tilt,
    ColorState Output, double LivePan, double LiveTilt);

public sealed record ColorState(double R, double G, double B);

public sealed record ShowState(double Master, string Effect, double Speed, bool Blackout, double Bpm, bool SyncEffectsToBeat, double BeatPhase);

public sealed record PaletteState(Guid Id, string Name, string Kind, Guid? ParentId, int Fixtures, IReadOnlyList<Guid> Steps,
    bool Active, bool Loop, bool BeatSync, double StepBeats, double HoldSeconds, double Fade);

public sealed record ControlState(Guid Id, string Name, string Kind, Guid? Target, string? TargetName, bool Active, double Value, int Fixtures);

public sealed record StatsState(double Fps, double FrameMs, long PacketsPerSecond, int UniversesInUse,
    int UniverseCount, int Fixtures, string Output, int Clients);

/// <summary>Everything a UI or remote needs to draw the current show.</summary>
public sealed record StateSnapshot(IReadOnlyList<FixtureState> Fixtures, ShowState Show, StatsState Stats,
    IReadOnlyList<PaletteState> Palette, IReadOnlyList<ControlState> Panel);

/// <summary>
/// Owns the engine, show and output, runs the frame loop on a background
/// thread, and gives thread-safe access to the UI and the phone remote.
/// </summary>
public sealed class LightingController : IDisposable
{
    private readonly object _sync = new();
    private readonly List<int> _loadFixtures = new();
    private readonly double[] _loadValues = new double[3];
    private Thread? _thread;
    private volatile bool _running;
    private UdpSender? _udp;
    private string _outputLabel = "Off";
    private double _fps, _frameMs;
    private long _packetsPerSecond;

    public LightingController(int universeCount = DmxEngine.DefaultUniverseCount, int loadUniverses = 0, double framesPerSecond = 44)
    {
        Engine = new DmxEngine(universeCount);
        Show = new Show(Engine);
        DemoRig.Patch(Show);
        int end = Math.Min(2 + loadUniverses, universeCount);
        for (int u = 2; u < end; u++)
            for (int c = 1; c + 2 <= DmxEngine.ChannelsPerUniverse; c += 3)
                _loadFixtures.Add(Engine.Patch(FixtureProfile.Rgb, new DmxAddress(u, c)));
        Scheduler = new OutputScheduler(Engine, Array.Empty<IDmxTransport>());
        FramesPerSecond = framesPerSecond;
    }

    public DmxEngine Engine { get; }
    public Show Show { get; }
    public OutputScheduler Scheduler { get; }
    public double FramesPerSecond { get; }
    public OutputSettings Output { get; private set; } = new(OutputMode.DryRun);

    /// <summary>Connected phone remotes, shown in the status bar.</summary>
    public int RemoteClients { get; set; }

    /// <summary>Switches network output. Safe to call while running.</summary>
    public void SetOutput(OutputSettings settings)
    {
        lock (_sync)
        {
            _udp?.Dispose();
            _udp = null;
            IDatagramSender sender;
            if (settings.Mode == OutputMode.DryRun)
            {
                sender = new NullSender();
            }
            else
            {
                _udp = new UdpSender(broadcast: settings.Mode == OutputMode.ArtNet);
                sender = _udp;
            }
            IDmxTransport transport = settings.Mode switch
            {
                OutputMode.ArtNet => new ArtNetTransport(sender, string.IsNullOrWhiteSpace(settings.Target) ? "255.255.255.255" : settings.Target.Trim()),
                OutputMode.SacnUnicast => new SacnTransport(sender, unicastTarget: RequireTarget(settings)),
                _ => new SacnTransport(sender),
            };
            Scheduler.Transports = new List<IDmxTransport> { transport };
            _outputLabel = settings.Mode == OutputMode.DryRun ? "Off (nothing sent)" : transport.Label;
            Output = settings;
        }
    }

    public void Apply(FixtureChange change)
    {
        lock (_sync) Show.Apply(change);
    }

    public void Apply(ShowChange change)
    {
        lock (_sync) Show.Apply(change);
    }

    public void Start()
    {
        if (_running) return;
        if (Scheduler.Transports.Count == 0) SetOutput(Output);
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "DMX output", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(1000);
        _thread = null;
    }

    public StateSnapshot Snapshot()
    {
        static double R(double v) => Math.Round(v, 3);
        static ColorState C(Rgb c) => new(R(c.R), R(c.G), R(c.B));
        lock (_sync)
        {
            var fixtures = Show.Fixtures.Select(f => new FixtureState(
                f.Id, f.Name, KindName(f.Kind), f.Profile.Name, f.Address.Universe + 1, f.Address.Channel, f.Profile.Footprint,
                f.X, f.Y, f.HasDimmer, f.HasColor, f.HasPosition, C(f.Color), R(f.Dimmer), R(f.Pan), R(f.Tilt),
                C(f.Output), R(f.LivePan), R(f.LiveTilt))).ToList();
            var show = new ShowState(Show.Master, Show.Effect.ToString().ToLowerInvariant(), Show.Speed, Show.Blackout,
                Show.Bpm, Show.SyncEffectsToBeat, R(Show.BeatPhase));
            var stats = new StatsState(R(_fps), R(_frameMs), _packetsPerSecond, Engine.UniversesInUse,
                Engine.UniverseCount, Engine.FixtureCount, _outputLabel, RemoteClients);
            var palette = Show.Palette.Items.Select(p => new PaletteState(p.Id, p.Name, p.Kind.ToString().ToLowerInvariant(), p.ParentId,
                p.Values.Count, p.Steps.ToList(), Show.IsActive(p.Id), p.Loop, p.BeatSync, p.StepBeats, p.HoldSeconds, p.Fade)).ToList();
            var panel = Show.Panel.Select(c => new ControlState(c.Id, c.Name, ControlKindName(c.Kind), c.Target,
                c.Target is { } t ? Show.Palette.Find(t)?.Name : null,
                c.Target is { } a && Show.IsActive(a), R(c.Value), c.Fixtures.Count)).ToList();
            return new StateSnapshot(fixtures, show, stats, palette, panel);
        }
    }

    // ---------- stage design ----------

    /// <summary>Places a new fixture from the library at the first free address. Returns its id.</summary>
    public int AddFixture(LibraryItem item, double x, double y)
    {
        lock (_sync) return Show.Add(item.Profile, null, Show.NextName(item.ShortName), item.Kind, x, y).Id;
    }

    public void RemoveFixtures(IEnumerable<int> ids)
    {
        lock (_sync)
            foreach (int id in ids.ToList()) Show.Remove(id);
    }

    /// <summary>Moves fixtures on the stage by a fraction of its width/height.</summary>
    public void MoveFixtures(IEnumerable<int> ids, double dx, double dy)
    {
        lock (_sync)
        {
            foreach (int id in ids)
                if (Show.Find(id) is { } f) Show.Move(id, f.X + dx, f.Y + dy);
        }
    }

    /// <summary>Renames and/or re-addresses one fixture. Throws PatchException if the address is taken.</summary>
    public void EditFixture(int id, string name, DmxAddress address)
    {
        lock (_sync)
        {
            if (Show.Find(id) is not { } f) return;
            if (f.Address != address) Show.Readdress(id, address);
            if (!string.IsNullOrWhiteSpace(name)) f.Name = name.Trim();
        }
    }

    // ---------- preset palette ----------

    public Guid AddFolder(string name, Guid? parent)
    {
        lock (_sync) return Show.Palette.AddFolder(name, parent).Id;
    }

    /// <summary>Saves the programmer values of the given fixtures (or all) as a new preset.</summary>
    public Guid CapturePreset(string name, IReadOnlyCollection<int>? fixtures, Guid? parent, bool color = true, bool dimmer = true, bool position = true)
    {
        lock (_sync)
        {
            var ids = fixtures is { Count: > 0 } ? fixtures : Show.Fixtures.Select(f => f.Id).ToList();
            return Show.Palette.AddPreset(name, Show.Capture(ids, color, dimmer, position), parent).Id;
        }
    }

    public Guid AddSequence(string name, IEnumerable<Guid> presetSteps, Guid? parent)
    {
        lock (_sync) return Show.Palette.AddSequence(name, presetSteps, parent).Id;
    }

    /// <summary>Changes sequence settings. Pass null to leave a setting unchanged.</summary>
    public void EditSequence(Guid id, IEnumerable<Guid>? steps = null, bool? loop = null, bool? beatSync = null,
        double? stepBeats = null, double? holdSeconds = null, double? fade = null)
    {
        lock (_sync)
        {
            if (Show.Palette.Find(id) is not { Kind: PaletteKind.Sequence } seq) return;
            if (steps is not null)
            {
                seq.Steps.Clear();
                seq.Steps.AddRange(steps.Where(s => Show.Palette.Find(s)?.Kind == PaletteKind.Preset));
            }
            if (loop is { } l) seq.Loop = l;
            if (beatSync is { } b) seq.BeatSync = b;
            if (stepBeats is { } sb) seq.StepBeats = Math.Clamp(sb, 0.125, 64);
            if (holdSeconds is { } h) seq.HoldSeconds = Math.Clamp(h, 0.05, 600);
            if (fade is { } f) seq.Fade = Math.Clamp(f, 0, 1);
        }
    }

    public void RenamePaletteItem(Guid id, string name)
    {
        lock (_sync)
            if (Show.Palette.Find(id) is { } item && !string.IsNullOrWhiteSpace(name)) item.Name = name.Trim();
    }

    public void MovePaletteItem(Guid id, Guid? folder)
    {
        lock (_sync) Show.Palette.Move(id, folder);
    }

    public void RemovePaletteItem(Guid id)
    {
        lock (_sync) Show.RemovePaletteItem(id);
    }

    /// <summary>Copies a preset into the programmer, or starts/stops a sequence.</summary>
    public void RecallPaletteItem(Guid id)
    {
        lock (_sync)
        {
            switch (Show.Palette.Find(id)?.Kind)
            {
                case PaletteKind.Preset:
                    Show.ApplyPresetToProgrammer(id);
                    break;
                case PaletteKind.Sequence:
                    Show.Toggle(id);
                    break;
            }
        }
    }

    // ---------- control panel ----------

    public Guid AddButton(string name, Guid target)
    {
        lock (_sync)
        {
            var c = new ControlItem { Name = name, Kind = ControlKind.Button, Target = target };
            Show.Panel.Add(c);
            return c.Id;
        }
    }

    public Guid AddFader(string name, ControlKind kind, IEnumerable<int>? fixtures = null)
    {
        if (kind == ControlKind.Button) throw new ArgumentException("Use AddButton for buttons.", nameof(kind));
        lock (_sync)
        {
            var c = new ControlItem
            {
                Name = name, Kind = kind,
                Fixtures = fixtures?.Where(id => Show.Find(id) is not null).Distinct().ToList() ?? new(),
                Value = kind == ControlKind.SpeedFader ? Show.Speed : 1,
            };
            Show.Panel.Add(c);
            return c.Id;
        }
    }

    public void RenameControl(Guid id, string name)
    {
        lock (_sync)
            if (Show.Panel.FirstOrDefault(c => c.Id == id) is { } c && !string.IsNullOrWhiteSpace(name)) c.Name = name.Trim();
    }

    public void RemoveControl(Guid id)
    {
        lock (_sync) Show.Panel.RemoveAll(c => c.Id == id);
    }

    /// <summary>Moves a control one place left (-1) or right (+1).</summary>
    public void MoveControl(Guid id, int delta)
    {
        lock (_sync)
        {
            int i = Show.Panel.FindIndex(c => c.Id == id);
            int j = i + delta;
            if (i < 0 || j < 0 || j >= Show.Panel.Count) return;
            (Show.Panel[i], Show.Panel[j]) = (Show.Panel[j], Show.Panel[i]);
        }
    }

    /// <summary>Button: toggles its preset or sequence. Fader: sets its value (0..1).</summary>
    public void OperateControl(Guid id, double? value = null)
    {
        lock (_sync)
        {
            if (Show.Panel.FirstOrDefault(c => c.Id == id) is not { } c) return;
            switch (c.Kind)
            {
                case ControlKind.Button when c.Target is { } t:
                    Show.Toggle(t);
                    break;
                case ControlKind.GroupFader when value is { } v:
                    c.Value = double.IsFinite(v) ? Math.Clamp(v, 0, 1) : c.Value;
                    break;
                case ControlKind.SpeedFader when value is { } v:
                    c.Value = double.IsFinite(v) ? Math.Clamp(v, 0, 1) : c.Value;
                    Show.Speed = c.Value;
                    break;
            }
        }
    }

    public void ReleaseAll()
    {
        lock (_sync) Show.ReleaseAll();
    }

    // ---------- tempo ----------

    public void TapTempo()
    {
        lock (_sync) Show.TapTempo();
    }

    public void SetTempo(double? bpm = null, bool? syncEffects = null)
    {
        lock (_sync)
        {
            if (bpm is { } b) Show.Bpm = b;
            if (syncEffects is { } s) Show.SyncEffectsToBeat = s;
        }
    }

    /// <summary>Removes every fixture (an empty stage).</summary>
    public void NewShow()
    {
        lock (_sync) Show.Clear();
    }

    public void SaveShow(string path)
    {
        string json;
        lock (_sync) json = ShowFile.Serialize(Show);
        File.WriteAllText(path, json);
    }

    /// <summary>Replaces the stage with the one in the file. On error the current stage is kept.</summary>
    public void LoadShow(string path)
    {
        var file = ShowFile.Parse(File.ReadAllText(path));
        lock (_sync)
        {
            var backup = ShowFile.Serialize(Show);
            Show.Clear();
            Show.ReleaseAll();
            try
            {
                ShowFile.Apply(file, Show);
            }
            catch
            {
                Show.Clear();
                ShowFile.Apply(ShowFile.Parse(backup), Show);
                throw;
            }
        }
    }

    /// <summary>Runs one frame immediately. Used by tests.</summary>
    public int RunFrame(double dt, double now)
    {
        lock (_sync)
        {
            Show.Step(dt);
            FillLoad(now);
            return Scheduler.Tick(now);
        }
    }

    public static string ControlKindName(ControlKind kind) => kind switch
    {
        ControlKind.Button => "button",
        ControlKind.GroupFader => "group-fader",
        _ => "speed-fader",
    };

    public static string KindName(FixtureKind kind) => kind switch
    {
        FixtureKind.Par => "par",
        FixtureKind.Pixel => "pixel",
        _ => "moving-head",
    };

    public void Dispose()
    {
        Stop();
        _udp?.Dispose();
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        double interval = 1.0 / FramesPerSecond;
        double next = 0, last = 0, windowStart = 0, work = 0;
        int frames = 0;
        long packets = 0;
        while (_running)
        {
            double now = clock.Elapsed.TotalSeconds;
            if (now < next)
            {
                double wait = next - now;
                if (wait > 0.002) Thread.Sleep(TimeSpan.FromSeconds(wait - 0.0015));
                else Thread.Yield();
                continue;
            }
            next += interval;
            if (now - next > interval) next = now + interval;   // fell behind: don't try to catch up

            packets += RunFrame(now - last, now);
            last = now;
            work += clock.Elapsed.TotalSeconds - now;
            frames++;
            if (now - windowStart >= 1)
            {
                double secs = now - windowStart;
                _fps = frames / secs;
                _frameMs = work / frames * 1000;
                _packetsPerSecond = (long)(packets / secs);
                windowStart = now;
                frames = 0;
                packets = 0;
                work = 0;
            }
        }
    }

    private void FillLoad(double t)
    {
        int n = _loadFixtures.Count;
        for (int i = 0; i < n; i++)
        {
            double h = (t * 0.2 + (double)i / n) % 1;
            _loadValues[0] = h;
            _loadValues[1] = 1 - h;
            _loadValues[2] = 0.5;
            Engine.SetValues(_loadFixtures[i], _loadValues);
        }
    }

    private static string RequireTarget(OutputSettings s) =>
        string.IsNullOrWhiteSpace(s.Target) ? throw new ArgumentException("Enter the IP address of the receiving device.") : s.Target.Trim();
}

/// <summary>A small demo stage: PARs, an LED pixel bar and moving heads.</summary>
public static class DemoRig
{
    public static void Patch(Show show)
    {
        for (int i = 0; i < 12; i++)
            show.Add(FixtureProfile.DimmerRgb, new DmxAddress(0, 1 + i * 4), $"PAR {i + 1}", FixtureKind.Par, 0.08 + i * 0.84 / 11, 0.78);
        for (int i = 0; i < 24; i++)
            show.Add(FixtureProfile.Rgb, new DmxAddress(0, 101 + i * 3), $"Pixel {i + 1}", FixtureKind.Pixel, 0.12 + i * 0.76 / 23, 0.52);
        for (int i = 0; i < 6; i++)
            show.Add(FixtureProfile.MovingHead16, new DmxAddress(1, 1 + i * 16), $"Head {i + 1}", FixtureKind.MovingHead, 0.15 + i * 0.7 / 5, 0.2);
    }
}
