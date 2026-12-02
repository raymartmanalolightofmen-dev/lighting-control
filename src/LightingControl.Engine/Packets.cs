using System.Buffers.Binary;
using System.Text;

namespace LightingControl.Engine;

/// <summary>ANSI E1.31 (sACN) data packets carrying a full 512-slot universe.</summary>
public static class SacnPacket
{
    public const int Port = 5568;
    public const int Size = 638;
    public const byte DefaultPriority = 100;
    public const int MaxUniverse = 63999;

    private static readonly byte[] AcnIdentifier = "ASC-E1.17\0\0\0"u8.ToArray();

    /// <summary>Multicast group for a universe: 239.255.high.low.</summary>
    public static string MulticastAddress(int universe) => $"239.255.{(universe >> 8) & 0xFF}.{universe & 0xFF}";

    public static byte[] Build(ReadOnlySpan<byte> cid, string sourceName, byte priority, byte sequence, int universe, ReadOnlySpan<byte> data)
    {
        if (cid.Length != 16) throw new ArgumentException("CID must be 16 bytes.", nameof(cid));
        if (universe < 1 || universe > MaxUniverse) throw new ArgumentOutOfRangeException(nameof(universe), "sACN universe must be 1-63999.");
        var p = new byte[Size];
        var s = p.AsSpan();
        // Root layer
        BinaryPrimitives.WriteUInt16BigEndian(s[0..], 0x0010);
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], 0x0000);
        AcnIdentifier.CopyTo(s[4..]);
        BinaryPrimitives.WriteUInt16BigEndian(s[16..], (ushort)(0x7000 | (Size - 16)));
        BinaryPrimitives.WriteUInt32BigEndian(s[18..], 0x00000004);
        cid.CopyTo(s[22..]);
        // Framing layer
        BinaryPrimitives.WriteUInt16BigEndian(s[38..], (ushort)(0x7000 | (Size - 38)));
        BinaryPrimitives.WriteUInt32BigEndian(s[40..], 0x00000002);
        var name = Encoding.UTF8.GetBytes(sourceName);
        name.AsSpan(0, Math.Min(name.Length, 63)).CopyTo(s[44..]);
        p[108] = priority;
        BinaryPrimitives.WriteUInt16BigEndian(s[109..], 0);       // synchronization address
        p[111] = sequence;
        p[112] = 0;                                              // options
        BinaryPrimitives.WriteUInt16BigEndian(s[113..], (ushort)universe);
        // DMP layer
        BinaryPrimitives.WriteUInt16BigEndian(s[115..], (ushort)(0x7000 | (Size - 115)));
        p[117] = 0x02;
        p[118] = 0xA1;
        BinaryPrimitives.WriteUInt16BigEndian(s[119..], 0x0000);
        BinaryPrimitives.WriteUInt16BigEndian(s[121..], 0x0001);
        BinaryPrimitives.WriteUInt16BigEndian(s[123..], 513);
        p[125] = 0x00;                                           // DMX start code
        data[..Math.Min(data.Length, 512)].CopyTo(s[126..]);
        return p;
    }
}

/// <summary>Art-Net ArtDmx packets carrying a full 512-channel universe.</summary>
public static class ArtNetPacket
{
    public const int Port = 6454;
    public const int Size = 18 + 512;
    public const ushort ProtocolVersion = 14;
    public const int MaxPortAddress = 0x7FFF;

    public static byte[] Build(byte sequence, int portAddress, ReadOnlySpan<byte> data, byte physical = 0)
    {
        if (portAddress < 0 || portAddress > MaxPortAddress) throw new ArgumentOutOfRangeException(nameof(portAddress), "Art-Net port address must be 0-32767.");
        var p = new byte[Size];
        var s = p.AsSpan();
        "Art-Net\0"u8.CopyTo(s);
        BinaryPrimitives.WriteUInt16LittleEndian(s[8..], 0x5000);   // OpDmx
        BinaryPrimitives.WriteUInt16BigEndian(s[10..], ProtocolVersion);
        p[12] = sequence;
        p[13] = physical;
        p[14] = (byte)(portAddress & 0xFF);                        // SubUni
        p[15] = (byte)((portAddress >> 8) & 0x7F);                 // Net
        BinaryPrimitives.WriteUInt16BigEndian(s[16..], 512);
        data[..Math.Min(data.Length, 512)].CopyTo(s[18..]);
        return p;
    }
}
