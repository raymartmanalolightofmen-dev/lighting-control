using LightingControl.Engine;
using Attr = LightingControl.Engine.Attribute;

namespace LightingControl.Tests;

public class OutputTests
{
    private sealed class RecordingSender : IDatagramSender
    {
        public List<(byte[] Packet, string Address, int Port)> Sent { get; } = new();
        public void Send(byte[] packet, string address, int port) => Sent.Add((packet, address, port));
    }

    [Fact]
    public void SacnAddressingAndSequence()
    {
        var s = new RecordingSender();
        var t = new SacnTransport(s, cid: new byte[16]);
        var data = new byte[512];
        t.Send(1023, data);
        t.Send(1023, data);
        Assert.Equal("239.255.4.0", s.Sent[0].Address);
        Assert.Equal(5568, s.Sent[0].Port);
        Assert.Equal(0, s.Sent[0].Packet[111]);
        Assert.Equal(1, s.Sent[1].Packet[111]);
    }

    [Fact]
    public void ArtNetSkipsSequenceZero()
    {
        var s = new RecordingSender();
        var t = new ArtNetTransport(s, "10.0.0.5");
        var data = new byte[512];
        for (int i = 0; i < 256; i++) t.Send(1000, data);
        Assert.Equal(1, s.Sent[0].Packet[12]);
        Assert.Equal(255, s.Sent[254].Packet[12]);
        Assert.Equal(1, s.Sent[255].Packet[12]);
        Assert.Equal("10.0.0.5", s.Sent[0].Address);
        Assert.Equal(1000 & 0xFF, s.Sent[0].Packet[14]);
        Assert.Equal(1000 >> 8, s.Sent[0].Packet[15]);
    }

    [Fact]
    public void SchedulerSendsChangesAndKeepAlives()
    {
        var e = new DmxEngine(8);
        int a = e.Patch(FixtureProfile.Rgb, new DmxAddress(2, 1));
        e.Patch(FixtureProfile.Rgb, new DmxAddress(5, 1));
        var s = new RecordingSender();
        var sched = new OutputScheduler(e, new[] { new SacnTransport(s) }, keepAliveSeconds: 1.0);
        Assert.Equal(2, sched.Tick(0));
        Assert.Equal(0, sched.Tick(0.5));
        e.SetValue(a, Attr.Red, 1);
        Assert.Equal(1, sched.Tick(0.6));
        Assert.Equal(255, s.Sent[^1].Packet[126]);
        Assert.Equal(SacnPacket.MulticastAddress(3), s.Sent[^1].Address);
        Assert.Equal(1, sched.Tick(1.0));
        Assert.Equal(SacnPacket.MulticastAddress(6), s.Sent[^1].Address);
    }

    [Fact]
    public void FullRigFrameGoesOut()
    {
        var e = new DmxEngine();
        for (int u = 0; u < 1024; u++) e.Patch(FixtureProfile.Rgb, new DmxAddress(u, 1));
        var sender = new NullSender();
        var sched = new OutputScheduler(e, new[] { new SacnTransport(sender) });
        Assert.Equal(1024, sched.Tick(0));
        Assert.Equal(1024, sender.Datagrams);
        Assert.Equal(1024 * 638, sender.Bytes);
    }
}
