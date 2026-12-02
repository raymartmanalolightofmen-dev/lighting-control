using System.Diagnostics;
using LightingControl.Engine;
using Xunit.Abstractions;
using Attr = LightingControl.Engine.Attribute;

namespace LightingControl.Tests;

public class EngineTests(ITestOutputHelper output)
{
    [Fact]
    public void DefaultsTo1024Universes()
    {
        var e = new DmxEngine();
        Assert.Equal(1024, e.UniverseCount);
        Assert.Equal(1024 * 512, e.Output.Length);
    }

    [Fact]
    public void Renders8BitValues()
    {
        var e = new DmxEngine(2);
        int f = e.Patch(FixtureProfile.Rgb, new DmxAddress(1, 10));
        e.SetValue(f, Attr.Red, 1);
        e.SetValue(f, Attr.Green, 0.5);
        e.SetValue(f, Attr.Blue, 0);
        Assert.Equal(new[] { 1 }, e.Render());
        Assert.Equal(new byte[] { 255, 128, 0 }, e.Universe(1).Span[9..12].ToArray());
        Assert.All(e.Universe(0).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Renders16BitCoarseThenFine()
    {
        var e = new DmxEngine(1);
        int head = e.Patch(FixtureProfile.MovingHead16, new DmxAddress(0, 1));
        e.SetValue(head, Attr.Pan, 1);
        e.Render();
        var u = e.Universe(0).Span;
        Assert.Equal(new byte[] { 0xFF, 0xFF }, u[0..2].ToArray());
        Assert.Equal(new byte[] { 0x80, 0x00 }, u[2..4].ToArray());   // tilt default 0.5
    }

    [Fact]
    public void ClampsValues()
    {
        var e = new DmxEngine(1);
        int f = e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 1));
        e.SetValues(f, new[] { 2.0, -1.0, double.NaN });
        e.Render();
        Assert.Equal(new byte[] { 255, 0, 0 }, e.Universe(0).Span[0..3].ToArray());
    }

    [Fact]
    public void ReportsOnlyChangedUniverses()
    {
        var e = new DmxEngine(4);
        int f = e.Patch(FixtureProfile.Rgb, new DmxAddress(3, 1));
        e.SetValue(f, Attr.Red, 1);
        Assert.Equal(new[] { 3 }, e.Render());
        Assert.Empty(e.Render());
        e.SetValue(f, Attr.Blue, 0.2);
        Assert.Equal(new[] { 3 }, e.Render());
    }

    [Fact]
    public void LastUniverseAndLastChannel()
    {
        var e = new DmxEngine();
        int f = e.Patch(FixtureProfile.Rgb, new DmxAddress(1023, 510));
        e.SetValues(f, new[] { 1.0, 1, 1 });
        Assert.Equal(new[] { 1023 }, e.Render());
        Assert.Equal(new byte[] { 255, 255, 255 }, e.Universe(1023).Span[509..512].ToArray());
    }

    [Fact]
    public void RejectsBadPatches()
    {
        var e = new DmxEngine(2);
        int first = e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 1));
        Assert.Equal(PatchErrorKind.UniverseOutOfRange, Assert.Throws<PatchException>(() => e.Patch(FixtureProfile.Rgb, new DmxAddress(2, 1))).Kind);
        Assert.Equal(PatchErrorKind.ChannelOutOfRange, Assert.Throws<PatchException>(() => e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 0))).Kind);
        Assert.Equal(PatchErrorKind.DoesNotFit, Assert.Throws<PatchException>(() => e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 511))).Kind);
        var overlap = Assert.Throws<PatchException>(() => e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 3)));
        Assert.Equal(PatchErrorKind.Overlap, overlap.Kind);
        Assert.Equal(first, overlap.ExistingFixture);
        e.Patch(FixtureProfile.Rgb, new DmxAddress(0, 4));
        Assert.Equal(2, e.FixtureCount);
    }

    [Fact]
    public void RendersFullRigQuickly()
    {
        var e = new DmxEngine();
        var ids = new List<int>();
        for (int u = 0; u < 1024; u++)
            for (int c = 1; c + 2 <= 512; c += 3)
                ids.Add(e.Patch(FixtureProfile.Rgb, new DmxAddress(u, c)));
        Assert.Equal(1024 * 170, ids.Count);
        for (int i = 0; i < ids.Count; i++)
        {
            double v = i % 256 / 255.0;
            e.SetValues(ids[i], new[] { v, 1 - v, 0.5 });
        }
        var sw = Stopwatch.StartNew();
        var changed = e.Render();
        sw.Stop();
        output.WriteLine($"Rendered {ids.Count} fixtures / 1024 universes in {sw.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Equal(1024, changed.Count);
        Assert.True(sw.Elapsed.TotalMilliseconds < 500, $"render took {sw.Elapsed.TotalMilliseconds} ms");
    }
}
