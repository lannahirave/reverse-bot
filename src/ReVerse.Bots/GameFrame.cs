using System.Buffers.Binary;

namespace ReVerse.Bots;

internal sealed record GameFrame(byte Flags, uint Sequence, byte FirstReliable, byte Acknowledged, ushort ReceiveBits,
    IReadOnlyList<(byte Op, byte[] Payload)> Records)
{
    private const int LengthBit8 = 0x04;

    public static GameFrame Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2 || data[0] is not (0x20 or 0xa0)) throw new FormatException("unknown game frame flags");
        ReadOnlySpan<byte> body = data[0] == 0xa0 ? GamePacking.Unpack(data[1..]) : data[1..];
        if (body.Length < 8) throw new FormatException("short game frame");
        var records = new List<(byte, byte[])>();
        for (var p = 8; p < body.Length;)
        {
            if (p + 2 > body.Length) throw new FormatException("record header");
            var op = body[p];
            var length = body[p + 1] | (op & LengthBit8) << 6;
            p += 2;
            if (p + length > body.Length) throw new FormatException("record overruns the frame");
            records.Add((op, body.Slice(p, length).ToArray()));
            p += length;
        }
        return new(data[0], BinaryPrimitives.ReadUInt32BigEndian(body), body[4], body[5],
            BinaryPrimitives.ReadUInt16BigEndian(body[6..]), records);
    }
}
