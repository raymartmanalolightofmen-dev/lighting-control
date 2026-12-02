using LightingControl.Engine;
using Attr = LightingControl.Engine.Attribute;

namespace LightingControl.Tests;

public class DesignTests
{
    [Fact]
    public void UnpatchFreesChannelsAndSendsZeros()
    {
        var e = new DmxEngine(2);
        int a = e.Patch(FixtureProfile.Rgb, new DmxAddress(1, 1));
        e.SetValues(a, new[] { 1.0, 1, 1 });
        e.Render();
        e.Unpatch(a);
        Assert.False(e.IsPatched(a));
        Assert.Equal(new[] { 1 }, e.Render());               // zeros go out once
        Assert.All(e.Universe(1).ToArray()[0..3], b => Assert.Equal(0, b));
        Assert.False(e.IsUniverseInUse(1));
        int b = e.Patch(FixtureProfile.Rgb, new DmxAddress(1, 1));   // channels are free again
        Assert.NotEqual(a, b);                                         // ids are not reused
        Assert.Equal(1, e.FixtureCount);
    }

    [Fact]
    public void ReaddressMovesOutput()
    {
        var e = new DmxEngine(2);
        int a = e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 1));
        int other = e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 10));
        e.SetValue(a, Attr.Red, 1);
        e.Render();
        e.Readdress(a, new DmxAddress(1, 5));
        Assert.Equal(new[] { 0, 1 }, e.Render());
        Assert.Equal(0, e.Universe(0).Span[0]);
        Assert.Equal(255, e.Universe(1).Span[4]);
        Assert.Equal(PatchErrorKind.Overlap, Assert.Throws<PatchException>(() => e.Readdress(a, new DmxAddress(0, 9))).Kind);
        e.Readdress(a, new DmxAddress(1, 6));                     // overlapping only itself is fine
        Assert.Equal(new DmxAddress(1, 6), e.AddressOf(a));
        Assert.True(e.IsPatched(other));
    }

    [Fact]
    public void FindsFreeAddresses()
    {
        var e = new DmxEngine(2);
        Assert.Equal(new DmxAddress(0, 1), e.FindFreeAddress(4));
        e.Patch(FixtureProfile.DimmerRgb, new DmxAddress(0, 1));
        e.Patch(FixtureProfile.DimmerRgb, new DmxAddress(0, 8));
        Assert.Equal(new DmxAddress(0, 5), e.FindFreeAddress(3));
        Assert.Equal(new DmxAddress(0, 12), e.FindFreeAddress(4));
        e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 510));
        Assert.Equal(new DmxAddress(1, 1), e.FindFreeAddress(13, startUniverse: 1));
    }

    [Fact]
    public void ControllerAddsMovesEditsAndRemoves()
    {
        using var c = new LightingController(universeCount: 4);
        c.NewShow();
        var par = FixtureLibrary.Find("par-dimmer-rgb")!;
        int a = c.AddFixture(par, 0.3, 0.4);
        int b = c.AddFixture(par, 0.6, 0.4);
        var s = c.Snapshot();
        Assert.Equal(new[] { "PAR 1", "PAR 2" }, s.Fixtures.Select(f => f.Name));
        Assert.Equal(1, s.Fixtures[0].Channel);
        Assert.Equal(5, s.Fixtures[1].Channel);

        c.MoveFixtures(new[] { a, b }, 0.1, -0.5);
        s = c.Snapshot();
        Assert.Equal(0.4, s.Fixtures[0].X, 6);
        Assert.Equal(0, s.Fixtures[0].Y);                         // clamped to the stage

        c.EditFixture(a, "Front left", new DmxAddress(2, 101));
        Assert.Throws<PatchException>(() => c.EditFixture(b, "x", new DmxAddress(2, 102)));
        s = c.Snapshot();
        Assert.Equal("Front left", s.Fixtures[0].Name);
        Assert.Equal(3, s.Fixtures[0].Universe);
        Assert.Equal("PAR 2", s.Fixtures[1].Name);                // failed edit changed nothing

        c.RemoveFixtures(new[] { a });
        s = c.Snapshot();
        Assert.Single(s.Fixtures);
        Assert.Equal(b, s.Fixtures[0].Id);
        c.Apply(new FixtureChange(new[] { a, b }, Dimmer: 0.2));   // stale id is ignored
        Assert.Equal(0.2, c.Snapshot().Fixtures[0].Dimmer);
        c.SetOutput(new OutputSettings(OutputMode.DryRun));
        c.RunFrame(0.02, 0);
    }

    [Fact]
    public void ShowFileRoundTrip()
    {
        using var c = new LightingController(universeCount: 4);
        string path = Path.Combine(Path.GetTempPath(), $"lc-{Guid.NewGuid()}.lcshow");
        try
        {
            c.EditFixture(0, "Front 1", new DmxAddress(3, 200));
            c.MoveFixtures(new[] { 0 }, 0.05, 0);
            var before = c.Snapshot().Fixtures;
            c.SaveShow(path);
            c.NewShow();
            Assert.Empty(c.Snapshot().Fixtures);
            c.LoadShow(path);
            var after = c.Snapshot().Fixtures;
            Assert.Equal(before.Count, after.Count);
            Assert.Equal(before.Select(f => (f.Name, f.Kind, f.Universe, f.Channel, Math.Round(f.X, 4), f.Y)),
                         after.Select(f => (f.Name, f.Kind, f.Universe, f.Channel, Math.Round(f.X, 4), f.Y)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BadShowFileKeepsCurrentStage()
    {
        using var c = new LightingController(universeCount: 4);
        string path = Path.Combine(Path.GetTempPath(), $"lc-{Guid.NewGuid()}.lcshow");
        try
        {
            File.WriteAllText(path, """{"version":1,"fixtures":[{"name":"A","type":"par-rgb","universe":1,"channel":1,"x":0,"y":0},{"name":"B","type":"par-rgb","universe":1,"channel":2,"x":0,"y":0}]}""");
            Assert.Throws<PatchException>(() => c.LoadShow(path));
            Assert.Equal(42, c.Snapshot().Fixtures.Count);
            File.WriteAllText(path, "not json");
            Assert.Throws<InvalidDataException>(() => c.LoadShow(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
