using System.Buffers.Binary;
using System.Text;

namespace ReVerse.Bots;

internal static class NetId
{
    public static uint Message(string typeName) => Hash(Encoding.UTF8.GetBytes(typeName));

    public static uint Object(string tag, string name) => Hash(Encoding.Unicode.GetBytes(tag + name));

    private static uint Hash(ReadOnlySpan<byte> data)
    {
        const uint c1 = 0xcc9e2d51, c2 = 0x1b873593;
        var h = uint.MaxValue;
        var blocks = data.Length & ~3;
        for (var i = 0; i < blocks; i += 4)
        {
            var k = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]) * c1;
            h ^= uint.RotateLeft(k, 15) * c2;
            h = uint.RotateLeft(h, 13) * 5 + 0xe6546b64;
        }
        uint tail = 0;
        for (var i = data.Length - 1; i >= blocks; i--) tail = tail << 8 | data[i];
        if (data.Length != blocks) h ^= uint.RotateLeft(tail * c1, 15) * c2;
        h ^= (uint)data.Length;
        h = (h ^ h >> 16) * 0x85ebca6b;
        h = (h ^ h >> 13) * 0xc2b2ae35;
        return h ^ h >> 16;
    }
}

internal static class Pack
{
    public static byte[] Array(params object?[] values)
    {
        var output = new List<byte>();
        Write(output, values);
        return [.. output];
    }

    public static void Write(List<byte> o, object? value)
    {
        switch (value)
        {
            case null: o.Add(0xc0); break;
            case bool b: o.Add(b ? (byte)0xc3 : (byte)0xc2); break;
            case Dictionary<int, uint> map:
                o.Add(0xdf);
                o.AddRange(PeerCodec.U32((uint)map.Count));
                foreach (var (key, number) in map) { Write(o, key); o.Add(0xce); o.AddRange(PeerCodec.U32(number)); }
                break;
            case byte[] bytes:
                if (bytes.Length < 256) { o.Add(0xc4); o.Add((byte)bytes.Length); }
                else { o.Add(0xc5); o.AddRange(PeerCodec.U16((ushort)bytes.Length)); }
                o.AddRange(bytes);
                break;
            case string text:
                var utf8 = Encoding.UTF8.GetBytes(text);
                if (utf8.Length < 32) o.Add((byte)(0xa0 | utf8.Length));
                else { o.Add(0xd9); o.Add((byte)utf8.Length); }
                o.AddRange(utf8);
                break;
            case object?[] items:
                if (items.Length < 16) o.Add((byte)(0x90 | items.Length));
                else { o.Add(0xdc); o.AddRange(PeerCodec.U16((ushort)items.Length)); }
                foreach (var item in items) Write(o, item);
                break;
            default: Integer(o, Convert.ToInt64(value)); break;
        }
    }

    private static void Integer(List<byte> o, long v)
    {
        if (v is >= 0 and < 0x80) o.Add((byte)v);
        else if (v is < 0 and >= -32) o.Add((byte)(sbyte)v);
        else if (v is >= 0 and <= 0xff) { o.Add(0xcc); o.Add((byte)v); }
        else if (v is >= 0 and <= 0xffff) { o.Add(0xcd); o.AddRange(PeerCodec.U16((ushort)v)); }
        else if (v is >= 0 and <= uint.MaxValue) { o.Add(0xce); o.AddRange(PeerCodec.U32((uint)v)); }
        else { o.Add(0xd3); var b = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); o.AddRange(b); }
    }

    public static object? Read(ReadOnlySpan<byte> d, ref int p) => Read(d, ref p, 0);

    private const int MaxDepth = 32;

    private static object? Read(ReadOnlySpan<byte> d, ref int p, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("nested too deeply");
        var c = d[p++];
        switch (c)
        {
            case < 0x80: return (long)c;
            case >= 0xe0: return (long)(sbyte)c;
            case 0xc0: return null;
            case 0xc2: return false;
            case 0xc3: return true;
            case 0xc4: { int n = d[p++]; p += n; return d.Slice(p - n, n).ToArray(); }
            case 0xc5: { int n = BinaryPrimitives.ReadUInt16BigEndian(d[p..]); p += 2 + n; return d.Slice(p - n, n).ToArray(); }
            case 0xca: p += 4; return (double)BinaryPrimitives.ReadSingleBigEndian(d[(p - 4)..]);
            case 0xcb: p += 8; return BinaryPrimitives.ReadDoubleBigEndian(d[(p - 8)..]);
            case 0xcc: return (long)d[p++];
            case 0xcd: p += 2; return (long)BinaryPrimitives.ReadUInt16BigEndian(d[(p - 2)..]);
            case 0xce: p += 4; return (long)BinaryPrimitives.ReadUInt32BigEndian(d[(p - 4)..]);
            case 0xcf:
            {
                p += 8;
                var v = BinaryPrimitives.ReadUInt64BigEndian(d[(p - 8)..]);
                return v <= long.MaxValue ? (long)v : v;
            }
            case 0xd0: return (long)(sbyte)d[p++];
            case 0xd1: p += 2; return (long)BinaryPrimitives.ReadInt16BigEndian(d[(p - 2)..]);
            case 0xd2: p += 4; return (long)BinaryPrimitives.ReadInt32BigEndian(d[(p - 4)..]);
            case 0xd3: p += 8; return BinaryPrimitives.ReadInt64BigEndian(d[(p - 8)..]);
            case 0xd9: { int n = d[p++]; p += n; return Encoding.UTF8.GetString(d.Slice(p - n, n)); }
            case >= 0xa0 and < 0xc0: { int n = c & 31; p += n; return Encoding.UTF8.GetString(d.Slice(p - n, n)); }
            case >= 0x90 and < 0xa0: return Items(d, ref p, c & 15, depth);
            case 0xdc: p += 2; return Items(d, ref p, BinaryPrimitives.ReadUInt16BigEndian(d[(p - 2)..]), depth);
            case 0xdd: p += 4; return Items(d, ref p, checked((int)BinaryPrimitives.ReadUInt32BigEndian(d[(p - 4)..])), depth);
            case >= 0x80 and < 0x90: return Map(d, ref p, c & 15, depth);
            case 0xdf: p += 4; return Map(d, ref p, checked((int)BinaryPrimitives.ReadUInt32BigEndian(d[(p - 4)..])), depth);
            default: throw new FormatException($"MessagePack type {c:x2}");
        }
    }

    private static object?[] Items(ReadOnlySpan<byte> d, ref int p, int count, int depth)
    {
        if (count > d.Length - p) throw new FormatException("array length");
        var items = new object?[count];
        for (var i = 0; i < count; i++) items[i] = Read(d, ref p, depth + 1);
        return items;
    }

    private static Dictionary<object, object?> Map(ReadOnlySpan<byte> d, ref int p, int count, int depth)
    {
        var map = new Dictionary<object, object?>();
        for (var i = 0; i < count; i++) { var key = Read(d, ref p, depth + 1) ?? ""; map[key] = Read(d, ref p, depth + 1); }
        return map;
    }
}

internal readonly record struct Vec3(float X, float Y, float Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, float k) => new(a.X * k, a.Y * k, a.Z * k);
    public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);
    public float Flat => MathF.Sqrt(X * X + Z * Z);
    public float Heading => MathF.Atan2(X, Z);
    public static Vec3 Along(float heading) => new(MathF.Sin(heading), 0, MathF.Cos(heading));
    public override string ToString() => FormattableString.Invariant($"({X:0.00}, {Y:0.00}, {Z:0.00})");

    public static Vec3 FromSync(ulong v) => new(Axis(v >> 42), Axis(v >> 21), Axis(v));
    private static float Axis(ulong v) => ((int)(v & 0x1fffff) - 0x100000) / 256f;

    public static Vec3? FromDelta(object?[] d)
    {
        if (d.Length == 0 || d[0] is not long flags) return null;
        Span<float> axes = stackalloc float[3];
        var next = 1;
        for (var i = 0; i < 3; i++)
        {
            var sign = flags >> (i * 2) & 3;
            if (sign == 0) continue;
            if (next >= d.Length || d[next++] is not long amount) return null;
            axes[i] = (sign == 1 ? amount : -amount) / 256f;
        }
        return new(axes[2], axes[1], axes[0]);
    }
}
