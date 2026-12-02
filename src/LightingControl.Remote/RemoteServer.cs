using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LightingControl.Engine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LightingControl.Remote;

/// <summary>
/// Serves the phone/tablet remote page and keeps every connected remote in
/// sync with the controller over WebSocket.
/// </summary>
public sealed class RemoteServer : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, string> ContentTypes = new()
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["style.css"] = "text/css; charset=utf-8",
    };

    private readonly WebApplication _app;
    private readonly LightingController _controller;
    private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _broadcastLoop;

    private RemoteServer(WebApplication app, LightingController controller)
    {
        _app = app;
        _controller = controller;
    }

    public int Port { get; private set; }

    public int ClientCount => _clients.Count;

    /// <summary>Starts listening on all network interfaces (or <paramref name="host"/>).</summary>
    public static async Task<RemoteServer> StartAsync(LightingController controller, int port = 8080, string host = "0.0.0.0")
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{host}:{port}");
        var app = builder.Build();
        var server = new RemoteServer(app, controller);
        server.Configure();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.Port = new Uri(address.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost")).Port;
        server._broadcastLoop = Task.Run(server.BroadcastLoop);
        return server;
    }

    /// <summary>Addresses other devices on the network can use to reach this computer.</summary>
    public static IReadOnlyList<string> LanAddresses()
    {
        var result = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                    result.Add(a.Address.ToString());
            }
        }
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        foreach (var ws in _clients.Values) ws.Abort();
        if (_broadcastLoop is not null) await _broadcastLoop.ConfigureAwait(false);
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private void Configure()
    {
        _app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        _app.MapGet("/api/state", () => Results.Text(SerializeState(), "application/json"));
        _app.Map("/ws", HandleWebSocket);
        _app.MapGet("/", () => Asset("index.html"));
        _app.MapGet("/{file}", (string file) => Asset(file));
    }

    private static IResult Asset(string file)
    {
        if (!ContentTypes.TryGetValue(file, out var type)) return Results.NotFound();
        var stream = typeof(RemoteServer).Assembly.GetManifestResourceStream($"wwwroot/{file}");
        return stream is null ? Results.NotFound() : Results.Stream(stream, type);
    }

    private string SerializeState()
    {
        _controller.RemoteClients = _clients.Count;
        var s = _controller.Snapshot();
        return JsonSerializer.Serialize(new { type = "state", fixtures = s.Fixtures, show = s.Show, stats = s.Stats, palette = s.Palette, panel = s.Panel }, Json);
    }

    private async Task HandleWebSocket(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        var id = Guid.NewGuid();
        _clients[id] = ws;
        try
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(buffer, _cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, result.Count);
                if (message.Length > 256 * 1024) break;
                if (!result.EndOfMessage) continue;
                HandleCommand(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                message.SetLength(0);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // Client went away or server is stopping.
        }
        finally
        {
            _clients.TryRemove(id, out _);
        }
    }

    /// <summary>Parses and applies one command from a remote. Invalid input is ignored.</summary>
    public void HandleCommand(string text)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)) return;
            switch (type.GetString())
            {
                case "fixtures":
                {
                    List<int>? ids = null;
                    if (root.TryGetProperty("ids", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
                        ids = idsEl.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _)).Select(e => e.GetInt32()).ToList();
                    Rgb? color = null;
                    if (root.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.Object
                        && Num(c, "r") is { } r && Num(c, "g") is { } g && Num(c, "b") is { } b)
                        color = new Rgb(r, g, b);
                    _controller.Apply(new FixtureChange(ids, color, Num(root, "dimmer"), Num(root, "pan"), Num(root, "tilt")));
                    break;
                }
                case "show":
                {
                    Effect? effect = null;
                    if (root.TryGetProperty("effect", out var e) && e.ValueKind == JsonValueKind.String
                        && Enum.TryParse<Effect>(e.GetString(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                        && !int.TryParse(e.GetString(), out _))
                        effect = parsed;
                    bool? blackout = root.TryGetProperty("blackout", out var bo) && bo.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? bo.GetBoolean() : null;
                    _controller.Apply(new ShowChange(Num(root, "master"), effect, Num(root, "speed"), blackout));
                    break;
                }
                case "control" when Id(root) is { } control:
                    _controller.OperateControl(control, Num(root, "value"));
                    break;
                case "recall" when Id(root) is { } item:
                    _controller.RecallPaletteItem(item);
                    break;
                case "tap":
                    _controller.TapTempo();
                    break;
                case "tempo":
                    _controller.SetTempo(Num(root, "bpm"));
                    break;
                case "release":
                    _controller.ReleaseAll();
                    break;
            }
        }
    }

    private static Guid? Id(JsonElement obj) =>
        obj.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var g) ? g : null;

    private static double? Num(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private async Task BroadcastLoop()
    {
        var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
            {
                if (_clients.IsEmpty) continue;
                var bytes = Encoding.UTF8.GetBytes(SerializeState());
                foreach (var (id, ws) in _clients)
                {
                    if (ws.State != WebSocketState.Open) continue;
                    try
                    {
                        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, _cts.Token);
                    }
                    catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
                    {
                        _clients.TryRemove(id, out _);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
