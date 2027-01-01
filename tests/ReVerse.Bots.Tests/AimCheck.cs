namespace ReVerse.Bots;

internal static class AimCheck
{
    public static int Run(TextWriter output, string maps)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }
        var map = NavMap.LoadAll(maps).First(m => m.Name == "rpd");

        (int Shots, float Seen, float Now) Play(int level, float speed, List<(long Held, float Off, float Feet, float Far)>? spits = null)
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
            void Spawn(int slot, Vec3 at) => Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1,
                spits is not null && slot == 3 ? "Character/BOW/HunterGamma/Prefab/PREF_BOW_HunterGamma.pfb" : "Character/Player/Chris/Prefab/PREF_Pl_Chris.pfb",
                new object?[] { new object?[] { at.X, at.Y, at.Z }, new object?[] { 0, 0, 0, 1 } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
            var places = new Random(1);
            bool Free(Vec3 from, Vec3 p) => map.Nearest(p, 0.4f) >= 0 && map.Clear(from + new Vec3(0, Perception.EyeHeight, 0), p + new Vec3(0, Perception.ChestHeight, 0));
            var (place, first, along) = Enumerable.Range(0, 20000).Select(_ => map.Random(places)).Where(p => spits is null || map.Spawns.Any(s => (s - p).Length < 1.9f)).SelectMany(s => Enumerable.Range(0, 16).Select(i => (s, s + Vec3.Along(i * MathF.PI / 8) * 7, Vec3.Along(i * MathF.PI / 8 + MathF.PI / 2))))
                .First(t => Enumerable.Range(-6, 13).All(k => Free(t.s, t.Item2 + t.Item3 * (k / 2f))));
            var began = now;
            Vec3 Way(long at)
            {
                var gone = Math.Max(0, at - began) / 1000f * speed % 12;
                return first + along * (gone < 3 ? gone : gone < 9 ? 6 - gone : gone - 12);
            }
            Spawn(3, place);
            Spawn(5, first);
            Send(0x31, GameSession.Events, 0x48c145a4u);
            var (id, seen, current) = ((byte)0, new List<float>(), new List<float>());
            var (from, spat) = (-1L, false);
            for (var next = now; now < began + 8000 ; now += 8)
            {
                if (now >= next)
                {
                    var p = Way(now);
                    ulong Axis(float v) => (ulong)((int)MathF.Round(v * 256) + 0x100000) & 0x1fffff;
                    if (speed > 0) Send(0x11, NetId.Object("RGO", "obj_RemoteSlot_0501_1"), 74, 1, 23, (long)(Axis(p.X) << 42 | Axis(p.Y) << 21 | Axis(p.Z)), 0x7fe45b01);
                    next += 100;
                }
                if (brain.Think(now) is not { } c) continue;
                from = !c.Hold ? -1 : from < 0 ? now : from;
                var spit = (c.CreatureActions & 0x10) != 0;
                if (spit && !spat && spits is not null)
                {
                    var (line, enemy) = (c.Aim - c.Position, Way(now));
                    spits.Add((from < 0 ? -1 : now - from, MathF.Abs(Angle.Wrap(line.Heading - c.Facing)), (c.Aim - enemy).Length, (enemy - c.Position).Flat));
                }
                spat = spit;
                if (c.Trigger == Trigger.Attack && c.TriggerId != id)
                {
                    float Beside(Vec3 body) { var ray = c.Aim - c.Eye; var line = body - c.Eye; return MathF.Abs(line.X * ray.Z - line.Z * ray.X) / ray.Flat; }
                    seen.Add(Beside(Way(now - Actor.Behind)));
                    current.Add(Beside(Way(now)));
                }
                id = c.TriggerId;
            }
            seen.Sort();
            current.Sort();
            return seen.Count == 0 ? (0, 9, 9) : (seen.Count, seen[seen.Count * 9 / 10], current[current.Count / 2]);
        }

        foreach (var level in new[] { 3, 4 })
            foreach (var speed in new[] { 0, 1.3f, 3.7f })
            {
                var (shots, seen, current) = Play(level, speed);
                Expect(shots > 15 && seen < 0.15f && (speed < 3 || current > 0.25f), $"{BotCatalog.Skills[level]}, an enemy at {speed} m/s: {shots} shots, nine in ten within {seen:0.00} m of where it is seen, half of them more than {current:0.00} m from where it is");
            }
        foreach (var level in new[] { 1, 2, 4 })
            foreach (var speed in new[] { 0, 1.3f })
            {
                var spits = new List<(long Held, float Off, float Feet, float Far)>();
                Play(level, speed, spits);
                Expect(spits.Count > 0 && spits.All(s => s.Held >= 500 && s.Off < 0.35f && s.Feet < 1.5f && s.Far is > 1.4f and < 8.1f),
                    $"{BotCatalog.Skills[level]}, acid at an enemy at {speed} m/s: {string.Join("; ", spits.Select(s => $"from {s.Far:0.0} m, aim on for {s.Held} ms, body {s.Off * 57.3f:0} degrees off, {s.Feet:0.0} m from the feet"))}");
            }
        long Threatened(int level, bool turned)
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
            void Spawn(int slot, Vec3 at, bool back) => Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1, "Character/Player/Chris/Prefab/PREF_Pl_Chris.pfb",
                new object?[] { new object?[] { at.X, at.Y, at.Z }, new object?[] { 0, back ? 1 : 0, 0, back ? 0 : 1 } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
            bool Free(Vec3 p) => map.Nearest(p, 0.4f) is >= 0 and var cell && map.Free(cell) > 3;
            var places = new Random(1);
            var place = Enumerable.Range(0, 100000).Select(_ => map.Random(places)).Select(p => new Vec3(MathF.Round(p.X), p.Y, MathF.Round(p.Z)))
                .First(p => map.Spawns.Any(s => (s - p).Length < 1.9f) && Enumerable.Range(0, 7).All(k => Free(p + new Vec3(0, 0, k))) && (Enumerable.Range(1, 4).All(k => Free(p + new Vec3(k, 0, 0))) || Enumerable.Range(1, 4).All(k => Free(p - new Vec3(k, 0, 0)))));
            Send(0x31, GameSession.Events, 0x48c145a4u);
            Spawn(3, place, false);
            Spawn(5, place + new Vec3(0, 0, 6), turned);
            var began = now;
            var other = place + new Vec3(0, 0, 6);
            for (; now < began + 2500; now += 8)
            {
                if (brain.Think(now) is not { } c) continue;
                if (c.Trigger == Trigger.Dodge) return now - began;
                if ((now - began) % 104 != 0) continue;
                ulong Axis(float v) => (ulong)((int)MathF.Round(v * 256) + 0x100000) & 0x1fffff;
                var heading = Angle.Wrap((c.Position - other).Heading + (turned ? 0 : 1));
                Send(0x11, NetId.Object("RGO", "obj_RemoteSlot_0501_1"), 74, 1, 23, (long)(Axis(other.X) << 42 | Axis(other.Y) << 21 | Axis(other.Z)), ((long)MathF.Round(heading / MathF.Tau * 1625) + 812) * 1625);
            }
            return -1;
        }
        var (nightmare, away, expert) = (Threatened(4, true), Threatened(4, false), Threatened(3, true));
        Expect(nightmare is >= 350 and < 2000, $"Nightmare, somebody aims from 6 m: dodges after {nightmare} ms");
        Expect(away < 0 && expert < 0, $"nobody dodges from somebody turned away ({away}), nor on expert before being hit ({expert})");
        var weaker = Play(2, 3.7f);
        Expect(weaker.Shots > 3 && weaker.Seen > 0.3f, $"Hard, an enemy at 3.7 m/s: {weaker.Shots} shots, as before not where it is seen ({weaker.Seen:0.00} m)");
        output.WriteLine(failures == 0 ? "AIM CHECK PASS" : $"AIM CHECK FAIL: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
