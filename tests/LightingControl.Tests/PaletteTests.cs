using LightingControl.Engine;

namespace LightingControl.Tests;

public class PaletteTests
{
    private static (DmxEngine Engine, Show Show, ShowFixture A, ShowFixture B) Rig()
    {
        var e = new DmxEngine(1);
        var show = new Show(e);
        var a = show.Add(FixtureProfile.DimmerRgb, new DmxAddress(0, 1), "A", FixtureKind.Par, 0, 0);
        var b = show.Add(FixtureProfile.DimmerRgb, new DmxAddress(0, 5), "B", FixtureKind.Par, 0, 0);
        return (e, show, a, b);
    }

    [Fact]
    public void PresetLayerOverridesProgrammerAndReleases()
    {
        var (_, show, a, b) = Rig();
        show.Apply(new FixtureChange(Color: new Rgb(1, 1, 1), Dimmer: 1));
        var red = show.Palette.AddPreset("Red A", new() { [a.Id] = new PresetValues(Color: new Rgb(1, 0, 0)) });
        show.Activate(red.Id);
        show.Step(0.02);
        Assert.Equal(new Rgb(1, 0, 0), a.Output);
        Assert.Equal(new Rgb(1, 1, 1), b.Output);          // fixture not in the preset is untouched
        show.Deactivate(red.Id);
        show.Step(0.02);
        Assert.Equal(new Rgb(1, 1, 1), a.Output);
    }

    [Fact]
    public void NewestLayerWins()
    {
        var (_, show, a, _) = Rig();
        var red = show.Palette.AddPreset("Red", new() { [a.Id] = new PresetValues(Color: new Rgb(1, 0, 0)) });
        var blue = show.Palette.AddPreset("Blue", new() { [a.Id] = new PresetValues(Color: new Rgb(0, 0, 1), Dimmer: 0.5) });
        show.Activate(blue.Id);
        show.Activate(red.Id);
        show.Step(0.02);
        Assert.Equal(new Rgb(0.5, 0, 0), a.Output);          // red colour from the newest, dimmer from blue below it
    }

    [Fact]
    public void SequenceStepsAndCrossfades()
    {
        var (_, show, a, _) = Rig();
        var red = show.Palette.AddPreset("Red", new() { [a.Id] = new PresetValues(Color: new Rgb(1, 0, 0)) });
        var blue = show.Palette.AddPreset("Blue", new() { [a.Id] = new PresetValues(Color: new Rgb(0, 0, 1)) });
        var seq = show.Palette.AddSequence("Red/Blue", new[] { red.Id, blue.Id });
        seq.HoldSeconds = 1;
        seq.Fade = 0.5;
        show.Activate(seq.Id);
        show.Step(0.25);
        Assert.Equal(new Rgb(1, 0, 0), a.Output);            // first step, no fade in
        show.Step(1.0);                                      // t = 1.25: step 2, halfway through its fade
        Assert.Equal(0.5, a.Output.R, 3);
        Assert.Equal(0.5, a.Output.B, 3);
        show.Step(0.5);                                      // t = 1.75: fade done
        Assert.Equal(new Rgb(0, 0, 1), a.Output);
        show.Step(0.5);                                      // t = 2.25: loops back towards red
        Assert.Equal(0.5, a.Output.R, 3);
    }

    [Fact]
    public void BeatSyncedSequenceFollowsBpm()
    {
        var (_, show, a, _) = Rig();
        var red = show.Palette.AddPreset("Red", new() { [a.Id] = new PresetValues(Color: new Rgb(1, 0, 0)) });
        var blue = show.Palette.AddPreset("Blue", new() { [a.Id] = new PresetValues(Color: new Rgb(0, 0, 1)) });
        var seq = show.Palette.AddSequence("Beat", new[] { red.Id, blue.Id });
        seq.BeatSync = true;
        seq.StepBeats = 1;
        seq.Fade = 0;
        show.Bpm = 120;                                      // one beat = 0.5 s
        show.Activate(seq.Id);
        show.Step(0.6);
        Assert.Equal(new Rgb(0, 0, 1), a.Output);
    }

    [Fact]
    public void GroupFaderScalesIntensity()
    {
        var (_, show, a, b) = Rig();
        show.Panel.Add(new ControlItem { Name = "Front", Kind = ControlKind.GroupFader, Fixtures = { a.Id }, Value = 0.5 });
        show.Step(0.02);
        Assert.Equal(0.5, a.Output.R, 6);
        Assert.Equal(1, b.Output.R, 6);
    }

    [Fact]
    public void TapTempoAveragesTaps()
    {
        var tap = new TapTempo();
        Assert.Null(tap.Tap(0));
        Assert.Equal(120, tap.Tap(0.5)!.Value, 3);
        Assert.Equal(120, tap.Tap(1.0)!.Value, 3);
        Assert.Null(tap.Tap(10));                            // long pause starts over
    }

    [Fact]
    public void FoldersRemoveTheirContentsAndStopPlayback()
    {
        var (_, show, a, _) = Rig();
        var folder = show.Palette.AddFolder("Colours");
        var red = show.Palette.AddPreset("Red", new() { [a.Id] = new PresetValues(Color: new Rgb(1, 0, 0)) }, folder.Id);
        var seq = show.Palette.AddSequence("Seq", new[] { red.Id });
        show.Panel.Add(new ControlItem { Name = "Red", Kind = ControlKind.Button, Target = red.Id });
        show.Activate(red.Id);
        show.Palette.Move(folder.Id, folder.Id);             // can't move into itself
        Assert.Null(folder.ParentId);
        show.RemovePaletteItem(folder.Id);
        Assert.Null(show.Palette.Find(red.Id));
        Assert.Empty(seq.Steps);
        Assert.False(show.IsActive(red.Id));
        Assert.Null(show.Panel[0].Target);
    }

    [Fact]
    public void ControllerPanelRoundTripsThroughShowFile()
    {
        using var c = new LightingController(universeCount: 4);
        c.Apply(new FixtureChange(new[] { 0, 1 }, new Rgb(0, 1, 0), 0.8));
        var preset = c.CapturePreset("Green front", new[] { 0, 1 }, null);
        var folder = c.AddFolder("Looks", null);
        c.MovePaletteItem(preset, folder);
        var seq = c.AddSequence("Chase", new[] { preset }, folder);
        c.EditSequence(seq, beatSync: true, stepBeats: 2);
        var button = c.AddButton("Green", preset);
        c.AddFader("Front", ControlKind.GroupFader, new[] { 0, 1, 2 });
        c.SetTempo(bpm: 128, syncEffects: true);
        c.OperateControl(button);
        Assert.True(c.Snapshot().Panel[0].Active);

        string path = Path.Combine(Path.GetTempPath(), $"lc-{Guid.NewGuid()}.lcshow");
        try
        {
            c.RemoveFixtures(new[] { 5 });                   // leaves a gap in fixture ids
            c.SaveShow(path);
            c.NewShow();
            Assert.Empty(c.Snapshot().Palette);
            c.LoadShow(path);
            var s = c.Snapshot();
            Assert.Equal(3, s.Palette.Count);
            Assert.Equal(2, s.Palette.First(p => p.Name == "Green front").Fixtures);
            Assert.Equal(folder, s.Palette.First(p => p.Name == "Green front").ParentId);
            Assert.True(s.Palette.First(p => p.Name == "Chase").BeatSync);
            Assert.Equal(2, s.Panel.Count);
            Assert.Equal("Green front", s.Panel[0].TargetName);
            Assert.Equal(3, s.Panel[1].Fixtures);
            Assert.Equal(128, s.Show.Bpm);
            Assert.True(s.Show.SyncEffectsToBeat);
            Assert.False(s.Panel[0].Active);                 // playback isn't saved
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Version1ShowFilesStillLoad()
    {
        using var c = new LightingController(universeCount: 2);
        string path = Path.Combine(Path.GetTempPath(), $"lc-{Guid.NewGuid()}.lcshow");
        try
        {
            File.WriteAllText(path, """{"version":1,"fixtures":[{"name":"A","type":"par-rgb","universe":1,"channel":1,"x":0.5,"y":0.5}]}""");
            c.LoadShow(path);
            Assert.Single(c.Snapshot().Fixtures);
            Assert.Empty(c.Snapshot().Palette);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
