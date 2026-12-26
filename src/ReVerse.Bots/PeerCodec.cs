using System.Buffers.Binary;

namespace ReVerse.Bots;

internal static class PeerCodec
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xff] ^ (crc >> 8);
        return crc;
    }

    public static byte[] Encode(ReadOnlySpan<byte> body)
    {
        var buffer = new byte[4 + body.Length];
        body.CopyTo(buffer.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(buffer, Crc(buffer));
        byte previous = 0x25;
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] ^= previous;
            previous = buffer[i];
        }
        return buffer;
    }

    public static byte[]? Decode(ReadOnlySpan<byte> wire)
    {
        if (wire.Length < 4) return null;
        var copy = wire.ToArray();
        byte previous = 0x25;
        for (var i = 0; i < copy.Length; i++)
        {
            var encoded = copy[i];
            copy[i] ^= previous;
            previous = encoded;
        }
        var supplied = BinaryPrimitives.ReadUInt32BigEndian(copy);
        copy.AsSpan(0, 4).Clear();
        return Crc(copy) == supplied ? copy[4..] : null;
    }

    public static byte[] Control(byte subtype, params byte[] fields) => [1, 2, subtype, .. fields];

    public static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] U16(ushort value) => [(byte)(value >> 8), (byte)value];

    public static byte[] Stream(byte kind, uint sender, uint destination, ushort ack,
        IEnumerable<(ushort Sequence, byte[] Record)> records)
    {
        var output = new List<byte> { kind, 1 };
        output.AddRange(U32(sender));
        output.AddRange(U32(destination));
        output.AddRange(U16(ack));
        foreach (var (sequence, record) in records)
        {
            output.AddRange(U16(sequence));
            output.AddRange(U16((ushort)record.Length));
            output.AddRange(record);
        }
        return [.. output];
    }

    public static byte[] PeerData(uint sender, uint destination, ReadOnlySpan<byte> data) =>
        [4, 2, .. U32(sender), .. U32(destination), .. U16((ushort)data.Length), .. data];
}
