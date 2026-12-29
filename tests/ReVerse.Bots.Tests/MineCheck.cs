namespace ReVerse.Bots;

internal static class MineCheck
{
    private const uint Damage = 0xb9ad9f50;

    public static int Run(TextWriter output)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }

        var now = 1000L;
        var log = new List<string>();
        var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, log.Add);
        session.Start(now);
        var host = new GameChannel(data => session.Receive(data, now));
        void Send(byte op, params object?[] values)
        {
            host.Queue(op, (op & 0x10) != 0 ? GamePacking.Literal(Pack.Array(values)) : Pack.Array(values));
            host.Flush(now += 100);
        }
        void Spawn(int slot, string name) => Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1, $"Character/Player/{name}/Prefab/PREF_Pl_{name}.pfb",
            new object?[] { new object?[] { 10, 1, 5 }, new object?[] { 0, 0, 0, 1 } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
        static long Place(Vec3 p) => (long)(Axis(p.X) << 42 | Axis(p.Y) << 21 | Axis(p.Z));
        static ulong Axis(float v) => (ulong)((int)MathF.Round(v * 256) + 0x100000) & 0x1fffff;
        static long Turn(float heading) => (812L * 1625 + 812 + (long)MathF.Round(heading * 1625 / MathF.Tau)) * 1625 + 812;
        void State(int slot, Vec3 at, float heading, long shell) =>
            Send(0x11, NetId.Object("RGO", $"obj_RemoteSlot_{slot:00}01_1"), 74, 1, 23, Place(at), Turn(heading), 24, Place(at), Turn(heading), 46, 54, 1.25, 45, 56, shell);
        void Hit(int attacker, int victim, Vec3 at, long weapon) => Send(0x31, 5, Damage, 300,
            (byte[])[.. BitConverter.GetBytes(at.X), .. BitConverter.GetBytes(at.Y), .. BitConverter.GetBytes(at.Z), 0, 0, 0, 0], new byte[16], new byte[16],
            attacker, victim, false, false, false, false, weapon, 0, new byte[16]);
        bool Near(Vec3 a, Vec3 b) => (a - b).Length < 0.03f;

        Spawn(0, "Jill");
        Spawn(3, "Jill");
        State(0, new(4, 1, 7), 0, 0);
        Expect(session.Actors.Count() == 2 && session.Mines.Count == 0, "two characters and no mine");
        now += 1000;
        State(0, new(4, 1, 7), 2.876f, 0x30001);
        var actor = session.Actors.First(a => a.Slot == 0);
        Expect(MathF.Abs(actor.Heading - 2.876f) < 0.005f, $"the body faces {actor.Heading:0.000}");
        var left = new Vec3(-MathF.Cos(2.876f), 0, MathF.Sin(2.876f)) * 0.44f;
        Expect(session.Mines is [{ Slot: 0 } first] && Near(first.Place, new Vec3(4, 1.06f, 7) + left), "a mine to the left of its owner");
        State(0, new(4, 1, 7), 0, 0x30001);
        Expect(session.Mines.Count == 1, "the same number again is the same mine");
        now += 1000;
        State(0, new(9, 1, 7), 0, 0x40002);
        Expect(session.Mines.Count == 1, "a turret is no mine");
        now += 1000;
        State(0, new(9, 1, 7), 0, 0x30003);
        now += 1000;
        State(0, new(14, 1, 7), 0, 0x30004);
        Expect(session.Mines.Count == 2 && Near(session.Mines[0].Place, new(8.56f, 1.06f, 7)), "the third one replaces the first");
        State(3, new(9, 1, 7), 0, 0x30001);
        Expect(session.Mines.All(m => m.Slot == 0), "the own ones are left out");
        Hit(1, -1, new(8.5f, 1, 9), 0x8300);
        Hit(1, 2, new(8.5f, 1, 7), 0x8300);
        Expect(session.Mines.Count == 2, "a shot at something else changes nothing");
        Hit(1, -1, new(8.4f, 1.1f, 7.1f), 0x8300);
        Expect(session.Mines is [{ } rest] && Near(rest.Place, new(13.56f, 1.06f, 7)), "a shot at a mine takes it away");
        now += 1000;
        State(0, new(16, 1, 7), 0, 0x30005);
        Hit(0, 1, new(16, 1.5f, 8), 0x9200);
        now -= 99;
        Hit(0, 2, new(15, 1.5f, 8), 0x9200);
        Expect(session.Mines.Count == 1, "an explosion with two victims takes one mine away");
        var sent = new List<object?[]>();
        session.Queued += (op, body) => { var p = 0; if (op == 0x31 && Pack.Read(body, ref p) is object?[] v) sent.Add(v[1..]); };
        session.Tick(now += 16, new UserCommand { Trigger = Trigger.Skill2, TriggerId = 1, SkillVersion = 4 });
        session.Tick(now += 16, new UserCommand { Trigger = Trigger.Skill2, TriggerId = 1 });
        var own = (long)NetId.Object("RPC", "obj_RemoteSlot_0301_1");
        Expect(sent.Count(v => v is [long to, 0xf3665dceL, 4L] && to == own) == 1, "the arrow is announced once");
        output.WriteLine(failures == 0 ? "MINES PASS" : $"MINES FAIL ({failures})");
        return failures == 0 ? 0 : 1;
    }
}
