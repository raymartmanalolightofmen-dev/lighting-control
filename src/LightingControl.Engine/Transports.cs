using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace LightingControl.Engine;

/// <summary>Sends raw UDP datagrams. <see cref="UdpSender"/> is the real one; tests use fakes.</summary>
public interface IDatagramSender
{
    void Send(byte[] packet, string address, int port);
}

/// <summary>Puts one rendered universe on the wire.</summary>
public interface IDmxTransport
{
    string Label { get; }
    void Send(int universe, ReadOnlySpan<byte> data);
}

/// <summary>Discards everything. Used for dry runs and benchmarks.</summary>
public sealed class NullSender : IDatagramSender
{
    public long Datagrams { get; private set; }
    public long Bytes { get; private set; }

    public void Send(byte[] packet, string address, int port)
    {
        Datagrams++;
        Bytes += packet.Length;
    }
}

/// <summary>IPv4 UDP socket for sACN multicast/unicast and Art-Net output.</summary>
public sealed class UdpSender : IDatagramSender, IDisposable
{
    private readonly Socket _socket;
    private readonly Dictionary<string, IPEndPoint> _endpoints = new();

    public long Errors { get; private set; }
    public string? LastError { get; private set; }

    public UdpSender(int multicastTtl = 1, bool broadcast = false)
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, multicastTtl);
        if (broadcast) _socket.EnableBroadcast = true;
    }

    public void Send(byte[] packet, string address, int port)
    {
        string key = $"{address}:{port}";
        if (!_endpoints.TryGetValue(key, out var endpoint))
        {
            endpoint = new IPEndPoint(IPAddress.Parse(address), port);
            _endpoints[key] = endpoint;
        }
        try
        {
            _socket.SendTo(packet, endpoint);
        }
        catch (SocketException e)
        {
            Errors++;
            LastError = e.Message;
        }
    }

    public void Dispose() => _socket.Dispose();
}

public sealed class SacnTransport(IDatagramSender sender, string sourceName = "Lighting Control",
    byte priority = SacnPacket.DefaultPriority, int universeOffset = 1, string? unicastTarget = null, byte[]? cid = null)
    : IDmxTransport
{
    private readonly Dictionary<int, byte> _sequences = new();

    public byte[] Cid { get; } = cid ?? RandomCid();
    public string? UnicastTarget { get; } = unicastTarget;

    public string Label => UnicastTarget is null ? "sACN multicast" : $"sACN to {UnicastTarget}";

    public void Send(int universe, ReadOnlySpan<byte> data)
    {
        int wire = universe + universeOffset;
        if (wire < 1 || wire > SacnPacket.MaxUniverse) throw new ArgumentOutOfRangeException(nameof(universe), "Universe is not addressable over sACN.");
        _sequences.TryGetValue(universe, out byte sequence);
        _sequences[universe] = unchecked((byte)(sequence + 1));
        var packet = SacnPacket.Build(Cid, sourceName, priority, sequence, wire, data);
        sender.Send(packet, UnicastTarget ?? SacnPacket.MulticastAddress(wire), SacnPacket.Port);
    }

    public static byte[] RandomCid()
    {
        var cid = RandomNumberGenerator.GetBytes(16);
        cid[6] = (byte)((cid[6] & 0x0F) | 0x40);   // RFC 4122 version 4
        cid[8] = (byte)((cid[8] & 0x3F) | 0x80);   // RFC 4122 variant
        return cid;
    }
}

public sealed class ArtNetTransport(IDatagramSender sender, string target, int portAddressOffset = 0) : IDmxTransport
{
    private readonly Dictionary<int, byte> _sequences = new();

    public string Label => $"Art-Net to {target}";

    public void Send(int universe, ReadOnlySpan<byte> data)
    {
        int wire = universe + portAddressOffset;
        if (wire < 0 || wire > ArtNetPacket.MaxPortAddress) throw new ArgumentOutOfRangeException(nameof(universe), "Universe is not addressable over Art-Net.");
        // Sequence 0 means "sequencing disabled", so cycle 1..255.
        _sequences.TryGetValue(universe, out byte previous);
        byte sequence = previous == 255 ? (byte)1 : (byte)(previous + 1);
        _sequences[universe] = sequence;
        sender.Send(ArtNetPacket.Build(sequence, wire, data), target, ArtNetPacket.Port);
    }
}

/// <summary>
/// Drives one output frame: render, then send universes that changed or whose
/// keep-alive is due. Universes with no fixtures are never sent.
/// </summary>
public sealed class OutputScheduler
{
    private readonly double[] _lastSent;

    public OutputScheduler(DmxEngine engine, IEnumerable<IDmxTransport> transports, double keepAliveSeconds = 0.8)
    {
        Engine = engine;
        Transports = transports.ToList();
        KeepAliveSeconds = keepAliveSeconds;
        _lastSent = Enumerable.Repeat(double.NegativeInfinity, engine.UniverseCount).ToArray();
    }

    public DmxEngine Engine { get; }
    public List<IDmxTransport> Transports { get; set; }
    public double KeepAliveSeconds { get; set; }

    /// <summary>Runs one frame at time <paramref name="now"/> (seconds). Returns universes sent.</summary>
    public int Tick(double now)
    {
        var due = new bool[Engine.UniverseCount];
        foreach (int u in Engine.Render()) due[u] = true;
        int sent = 0;
        for (int u = 0; u < Engine.UniverseCount; u++)
        {
            if (!Engine.IsUniverseInUse(u)) continue;
            if (!due[u] && now - _lastSent[u] < KeepAliveSeconds) continue;
            var data = Engine.Universe(u).Span;
            foreach (var t in Transports) t.Send(u, data);
            _lastSent[u] = now;
            sent++;
        }
        return sent;
    }
}
