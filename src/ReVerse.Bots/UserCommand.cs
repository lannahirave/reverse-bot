using System.Buffers.Binary;

namespace ReVerse.Bots;

[Flags]
internal enum Intent : ushort
{
    None = 0, Idle = 1, LightWheel = 2, Move = 4, Jog = 8, Hold = 0x10, HoldWheel = 0x20, HoldWalk = 0x40, Focus = 0x100,
    Stance = 0x800
}

[Flags]
internal enum Trigger : ushort
{
    None = 0, Attack = 4, Reload = 8, ChangeWeapon = 0x10, Dodge = 0x800,
    LoadDart = 0x80,
    Skill1 = 0x1000, Skill2 = 0x2000, Skill1Upper = 0x4000, Skill2Upper = 0x8000
}

internal sealed record UserCommand
{
    public long Time { get; init; }
    public Vec3 Position { get; init; }
    public float Facing { get; init; }
    public float MovePower { get; init; }
    public float MoveHeading { get; init; }
    public float Look { get; init; }
    public bool Creature { get; init; }

    public bool Hold { get; init; }
    public Vec3 Aim { get; init; }
    public Vec3 Eye { get; init; }
    public Intent Intent { get; init; } = Intent.Idle;
    public Trigger Trigger { get; init; }
    public byte TriggerId { get; init; }
    public ushort Skills { get; init; }
    public uint WeaponSync { get; init; }
    public uint Shell { get; init; }
    public uint Spread { get; init; }
    public int SkillVersion { get; init; }
    public ushort CreatureActions { get; init; }
    public float SpeedRate { get; init; } = 1;

    public static uint FireBits(byte recordId) => 1u << 8 | (uint)(recordId & 15) << 12;

    public (byte[] Bits, byte[] Bytes) Encode()
    {
        var w = new Writer();
        w.Delta(Time, 8);
        w.Vector(Position);
        w.Angle(Facing);
        w.Angle(MovePower);
        w.Angle(0);
        if (Creature)
        {
            w.Degrees(MoveHeading);
            w.Degrees(Look);
            w.Bit(false); w.Bit(Hold); w.Bit(false);
            w.Delta(CreatureActions, 2);
            if (Hold) { w.Vector(Aim); w.Vector(Eye); }
            w.Delta(0, 4); w.Delta(Spread, 4); w.Delta(0, 4);
            w.Angle(SpeedRate);
            return w.Finish();
        }
        w.Angle(MoveHeading);
        w.Angle(Facing);
        w.Angle(Look);
        w.Bit(false); w.Bit(Hold); w.Bit(false);
        w.Delta((ushort)Intent, 2);
        w.Delta((ushort)Trigger, 2);
        w.Raw(TriggerId);
        w.Delta(Skills, 2);
        if (Hold) { w.Vector(Aim); w.Vector(Eye); }
        w.Delta(WeaponSync, 4); w.Delta(Shell, 4); w.Delta(Spread, 4);
        return w.Finish();
    }

    private sealed class Writer
    {
        private readonly List<byte> bytes = [1];
        private readonly List<bool> bits = [];
        public void Bit(bool value) => bits.Add(value);
        public void Raw(byte value) => bytes.Add(value);

        public void Delta(long value, int size)
        {
            for (var shift = (size - 1) * 8; shift >= 0; shift -= 8)
            {
                var b = (byte)(value >> shift);
                bits.Add(b == 0);
                if (b != 0) bytes.Add(b);
            }
        }

        public void Vector(Vec3 v) { Single(v.X); Single(v.Y); Single(v.Z); }
        public void Angle(float v) => Short((short)Math.Clamp((int)(v * 2048.0), short.MinValue, short.MaxValue));
        public void Degrees(float radians) =>
            Short((short)(ushort)(((radians * 180.0 / Math.PI + 180.0) % 360.0 + 360.0) % 360.0 * 100.0));

        private void Single(float v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, v); bytes.AddRange(b); }
        private void Short(short v) { bytes.Add((byte)(v >> 8)); bytes.Add((byte)v); }

        public (byte[], byte[]) Finish()
        {
            var packed = new byte[(bits.Count + 7) / 8];
            for (var i = 0; i < bits.Count; i++) if (bits[i]) packed[i >> 3] |= (byte)(1 << (i & 7));
            return (packed, [.. bytes]);
        }
    }
}
