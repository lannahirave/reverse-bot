namespace ReVerse.Bots;

internal static class CreatureCheck
{
    private sealed record Key(long At, ushort Word, float Off, float Far);

    public static int Run(TextWriter output, string maps)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }
        var map = NavMap.LoadAll(maps).First(m => m.Name == "rpd");

        List<Key> Play(string form, float far, int level, int milliseconds, long lastMinuteBefore = -1)
        {
            var now = 1000L;
            var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, _ => { });
            var brain = new Brain(session, [map], level, 1, _ => { });
            session.Start(now);
            var host = new GameChannel(data => session.Receive(data, now));
            void Send(byte op, params object?[] values)
            {
                host.Queue(op, (op & 0x10) != 0 ? GamePacking.Literal(Pack.Array(values)) : Pack.Array(values));
                host.Flush(now);
            }
            void Spawn(int slot, string prefab, Vec3 at, float heading) => Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1, prefab,
                new object?[] { new object?[] { at.X, at.Y, at.Z }, new object?[] { 0, MathF.Sin(heading / 2), 0, MathF.Cos(heading / 2) } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
            var places = new Random(1);
            bool Free(Vec3 p) => map.Nearest(p, 0.4f) is >= 0 and var cell && map.Free(cell) > 6;
            Vec3 Round(Vec3 p) => new(MathF.Round(p.X), p.Y, MathF.Round(p.Z));
            var (place, enemy) = Enumerable.Range(0, 20000).Select(_ => Round(map.Random(places))).Where(p => map.Spawns.Any(s => (s - p).Length < 1.9f))
                .Select(p => (p, p + new Vec3(places.Next(2) * 2 - 1, 0, 0) * Math.Max(far, 1)))
                .First(t => Enumerable.Range(0, 13).All(k => Free(t.p + (t.Item2 - t.p) * (k / 12f))) && Perception.CanSee(map, t.p, t.Item2));
            Send(0x31, GameSession.Events, 0x48c145a4u);
            if (lastMinuteBefore >= 0)
            {
                Send(0x21, GameSession.Events, 0xf67ef985u, true);
                now += lastMinuteBefore;
            }
            if (far > 0) Spawn(5, "Character/Player/Chris/Prefab/PREF_Pl_Chris.pfb", enemy, 0);
            now += 3100;
            Spawn(3, $"Character/BOW/{form}/Prefab/PREF_BOW_{form}.pfb", place, 0);
            var (began, keys, last) = (now, new List<Key>(), (ushort)0);
            for (; now < began + milliseconds; now += 8)
            {
                if (brain.Think(now) is not { } c) continue;
                if (c.CreatureActions != last) keys.Add(new(now - began, last = c.CreatureActions, MathF.Abs(Angle.Wrap((enemy - c.Position).Heading - c.Facing)), (enemy - c.Position).Flat));
            }
            return keys;
        }

        foreach (var far in new[] { 4f, 6f })
        {
            var keys = Play("Lycan", far, 4, 6000).Where(k => (k.Word & 0x34) != 0).ToArray();
            Expect(keys.Length > 1 && (keys[0].Word & 0x20) != 0 && keys[0].Off < 0.25f && keys.All(k => (k.Word & 0x10) == 0),
                $"Lycan, somebody {far} m away: leaps at them, never dashes ({string.Join(", ", keys.Select(k => $"key {k.Word & 0x34:x} at {k.Far:0.0} m"))})");
        }
        foreach (var (far, bit, name) in new[] { (1f, 4, "the claws"), (4f, 0x10, "the dunk") })
        {
            var first = Play("SuperTyrant", far, 4, 4000).FirstOrDefault(k => (k.Word & 0x34) != 0);
            Expect(first is not null && (first.Word & bit) != 0, $"Super Tyrant, somebody {far} m away: {name} first ({(first is null ? "nothing" : $"key {first.Word & 0x34:x} at {first.Far:0.0} m")})");
        }
        bool Explodes(long lastMinuteBefore) => Play("FatMolded", 0, 4, 5000, lastMinuteBefore).Any(k => (k.Word & 0x20) != 0);
        Expect(Explodes(-1), "Fat Molded, nobody around, end of the match unknown: explodes");
        Expect(Explodes(20000), "Fat Molded, nobody around, 37 s left: explodes");
        Expect(!Explodes(48000), "Fat Molded, nobody around, 9 s left: goes on looking");
        output.WriteLine(failures == 0 ? "CREATURE CHECK PASS" : $"CREATURE CHECK FAIL: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
