using LightingControl.Engine;

namespace LightingControl.Tests;

public class PacketTests
{
    private static byte[] Universe(Func<int, byte> fill) => Enumerable.Range(0, 512).Select(fill).ToArray();

    [Fact]
    public void SacnPacketLayout()
    {
        var data = Universe(i => (byte)(i % 256));
        var cid = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var p = SacnPacket.Build(cid, "Test", 150, 42, 1024, data);
        Assert.Equal(638, p.Length);
        Assert.Equal(new byte[] { 0x00, 0x10, 0x00, 0x00 }, p[0..4]);
        Assert.Equal("ASC-E1.17\0\0\0"u8.ToArray(), p[4..16]);
        Assert.Equal(new byte[] { 0x72, 0x6E }, p[16..18]);
        Assert.Equal(new byte[] { 0, 0, 0, 4 }, p[18..22]);
        Assert.Equal(cid, p[22..38]);
        Assert.Equal(new byte[] { 0x72, 0x58 }, p[38..40]);
        Assert.Equal(new byte[] { 0, 0, 0, 2 }, p[40..44]);
        Assert.Equal("Test"u8.ToArray(), p[44..48]);
        Assert.Equal(0, p[48]);
        Assert.Equal(150, p[108]);
        Assert.Equal(42, p[111]);
        Assert.Equal(new byte[] { 0x04, 0x00 }, p[113..115]);
        Assert.Equal(new byte[] { 0x72, 0x0B }, p[115..117]);
        Assert.Equal(0x02, p[117]);
        Assert.Equal(0xA1, p[118]);
        Assert.Equal(new byte[] { 0x00, 0x01 }, p[121..123]);
        Assert.Equal(new byte[] { 0x02, 0x01 }, p[123..125]);
        Assert.Equal(0, p[125]);
        Assert.Equal(data, p[126..]);
    }

    [Fact]
    public void SacnMulticastAddresses()
    {
        Assert.Equal("239.255.0.1", SacnPacket.MulticastAddress(1));
        Assert.Equal("239.255.4.0", SacnPacket.MulticastAddress(1024));
    }

    [Fact]
    public void ArtDmxLayout()
    {
        var data = Universe(_ => 7);
        var p = ArtNetPacket.Build(9, 0x0123, data);
        Assert.Equal(530, p.Length);
        Assert.Equal("Art-Net\0"u8.ToArray(), p[0..8]);
        Assert.Equal(new byte[] { 0x00, 0x50 }, p[8..10]);
        Assert.Equal(new byte[] { 0x00, 0x0E }, p[10..12]);
        Assert.Equal(9, p[12]);
        Assert.Equal(0x23, p[14]);
        Assert.Equal(0x01, p[15]);
        Assert.Equal(new byte[] { 0x02, 0x00 }, p[16..18]);
        Assert.Equal(data, p[18..]);
    }
}
