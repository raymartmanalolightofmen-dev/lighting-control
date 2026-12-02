using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LightingControl.Engine;
using LightingControl.Remote;

namespace LightingControl.Tests;

public class ShowAndRemoteTests
{
    [Fact]
    public void ShowWritesColourDimmerAndMaster()
    {
        var e = new DmxEngine(1);
        var show = new Show(e);
        var par = show.Add(FixtureProfile.DimmerRgb, new DmxAddress(0, 1), "P", FixtureKind.Par, 0, 0);
        var px = show.Add(FixtureProfile.Rgb, new DmxAddress(0, 10), "X", FixtureKind.Pixel, 0, 0);
        show.Apply(new FixtureChange(Color: new Rgb(1, 0, 0), Dimmer: 0.5));
        show.Apply(new ShowChange(Master: 0.5));
        show.Step(0.02);
        e.Render();
        var u = e.Universe(0).Span;
        Assert.Equal(new byte[] { 64, 255, 0, 0 }, u[0..4].ToArray());
        Assert.Equal(new byte[] { 64, 0, 0 }, u[9..12].ToArray());
        Assert.Equal(0.25, par.Output.R);
        show.Apply(new ShowChange(Blackout: true));
        show.Step(0.02);
        e.Render();
        Assert.Equal(0, e.Universe(0).Span[0]);
        Assert.Equal(0, e.Universe(0).Span[9]);
        Assert.Equal(0, px.Output.R);
    }

    [Fact]
    public void CircleEffectMovesHeadsOnly()
    {
        var e = new DmxEngine(1);
        var show = new Show(e);
        var head = show.Add(FixtureProfile.MovingHead16, new DmxAddress(0, 1), "H", FixtureKind.MovingHead, 0, 0);
        show.Apply(new ShowChange(Effect: Effect.Circle));
        show.Step(0.1);
        Assert.NotEqual(0.5, head.LivePan);
        Assert.Equal(0.5, head.Pan);
    }

    [Fact]
    public void ControllerRunsDemoRigAtFullScale()
    {
        using var c = new LightingController(loadUniverses: 1022);
        c.SetOutput(new OutputSettings(OutputMode.DryRun));
        Assert.Equal(1024, c.RunFrame(0.02, 0));
        var s = c.Snapshot();
        Assert.Equal(42, s.Fixtures.Count);
        Assert.Equal(1024, s.Stats.UniversesInUse);
    }

    [Fact]
    public async Task RemoteServesPageAndAppliesCommands()
    {
        using var c = new LightingController();
        c.SetOutput(new OutputSettings(OutputMode.DryRun));
        await using var server = await RemoteServer.StartAsync(c, port: 0, host: "127.0.0.1");
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        var page = await http.GetStringAsync("/");
        Assert.Contains("Lighting Control", page);
        Assert.Contains("WebSocket", await http.GetStringAsync("/app.js"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync("/secret.txt")).StatusCode);

        using var state = JsonDocument.Parse(await http.GetStringAsync("/api/state"));
        Assert.Equal(42, state.RootElement.GetProperty("fixtures").GetArrayLength());
        Assert.Equal("moving-head", state.RootElement.GetProperty("fixtures")[41].GetProperty("kind").GetString());
        Assert.Equal(1024, state.RootElement.GetProperty("stats").GetProperty("universeCount").GetInt32());

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws"), CancellationToken.None);
        async Task Send(string s) => await ws.SendAsync(Encoding.UTF8.GetBytes(s), WebSocketMessageType.Text, true, CancellationToken.None);
        await Send("""{"type":"show","effect":"rainbow","master":0.3}""");
        await Send("""{"type":"fixtures","ids":[0],"color":{"r":0,"g":1,"b":0}}""");
        await Send("not json");
        await Send("""{"type":"show","effect":"7"}""");

        var buffer = new byte[256 * 1024];
        var received = await ws.ReceiveAsync(buffer, new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Contains("\"type\":\"state\"", Encoding.UTF8.GetString(buffer, 0, received.Count));

        var preset = c.CapturePreset("All red", null, null);
        var button = c.AddButton("Red", preset);
        await Send($$"""{"type":"control","id":"{{button}}"}""");
        await Send("""{"type":"tempo","bpm":140}""");
        await Send("""{"type":"control","id":"not-a-guid"}""");

        await Task.Delay(200);
        Assert.True(c.Show.IsActive(preset));
        Assert.Equal(140, c.Show.Bpm);
        Assert.Equal(Effect.Rainbow, c.Show.Effect);
        Assert.Equal(0.3, c.Show.Master);
        Assert.Equal(new Rgb(0, 1, 0), c.Show.Fixtures[0].Color);
    }
}
