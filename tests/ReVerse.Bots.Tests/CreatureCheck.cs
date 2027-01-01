namespace ReVerse.Bots;

internal static class CreatureCheck
{
    private sealed record Key(long At, ushort Word, float Off, float Far);
    private sealed record Body(long At, ushort Word, Vec3 Place, float Facing);

    public static int Run(TextWriter output, string maps)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }
        var map = NavMap.LoadAll(maps).First(m => m.Name == "rpd");

        List<Key> Play(string form, float far, int level, int milliseconds, long lastMinuteBefore = -1, List<Body>? bodies = null, long executes = -1, long thrown = -1)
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
                if (now - began is var t && t <= executes && t + 8 > executes) Send(0x31, NetId.Object("RPC", "obj_RemoteSlot_0301_1"), 0x104755f0u, "obj_RemoteSlot_0501_1", 2010, 0, false);
                if (t <= thrown && t + 8 > thrown && bodies is { Count: > 0 })
                    Send(0x31, NetId.Object("RPC", "obj_RemoteSlot_0301_1"), 0xe86c23b5u, new[] { bodies[^1].Place.X, bodies[^1].Place.Y, bodies[^1].Place.Z, 0 }.SelectMany(BitConverter.GetBytes).ToArray(), new byte[16], 0, 3001, 0);
                if (brain.Think(now) is not { } c) continue;
                bodies?.Add(new(t, c.CreatureActions, c.Position, c.Facing));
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
        foreach (var (form, far, lasts) in new[] { ("HunterGamma", 4f, 3510), ("JackBaker", 6f, 5230), ("Lycan", 4f, 6490), ("Nemesis", 6f, 5450), ("SuperTyrant", 6f, 5450) })
        {
            var (still, goesOn, freed) = (true, true, true);
            foreach (var at in new[] { 1700, 2000, 2500, 3200, 4100 })
            {
                var bodies = new List<Body>();
                Play(form, far, 4, at + lasts + 3000, bodies: bodies, executes: at);
                var during = bodies.Where(b => b.At >= at + 10 && b.At < at + lasts).ToArray();
                still &= during.Length > 100 && during.All(b => b.Word == 0 && (b.Place - during[0].Place).Length < 0.02f && MathF.Abs(Angle.Wrap(b.Facing - during[0].Facing)) < 0.01f);
                goesOn &= bodies.First(b => b.At >= at + 10 && b.Word != 0).At <= at + lasts + 1000;
                bodies.Clear();
                Play(form, far, 4, at + lasts, bodies: bodies, executes: at, thrown: at + 1000);
                freed &= bodies.Any(b => b.At > at + 1000 && b.At < at + 3400 && b.Word != 0);
            }
            Expect(still, $"{form}, execution: neither walks, turns nor presses anything for {lasts} ms");
            Expect(goesOn, $"{form}, execution over: goes on within a second");
            Expect(freed, $"{form}, thrown out of an execution: does not wait for its end");
        }
        foreach (var (form, weapon, victim, lasts) in new[] { ("HunterGamma", 0x18307, "Player/Chris/Prefab/PREF_Pl_Chris", 4500), ("JackBaker", 0x1830d, "Player/Jill/Prefab/PREF_Pl_Jill", 5230),
            ("Lycan", 0x18310, "Player/Lobo/Prefab/PREF_Pl_Lobo", 6490), ("SuperTyrant", 0x18304, "Player/Ada/Prefab/PREF_Pl_Ada", 5450), ("Lycan", 0x1830e, "Player/Chris/Prefab/PREF_Pl_Chris", 0),
            ("Lycan", 0x18310, "BOW/HunterGamma/Prefab/PREF_BOW_HunterGamma", 0) })
        {
            var now = 1000L;
            var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, _ => { });
            session.Start(now);
            var host = new GameChannel(data => session.Receive(data, now));
            void Send(byte op, params object?[] values) { host.Queue(op, GamePacking.Literal(Pack.Array(values))); host.Flush(now); }
            foreach (var (slot, prefab) in new[] { (3, $"Character/BOW/{form}/Prefab/PREF_BOW_{form}.pfb"), (5, $"Character/{victim}.pfb") })
                Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1, prefab, new object?[] { new object?[] { slot, 0, 0 }, new object?[] { 0, 0, 0, 1 } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
            now += 10000;
            Send(0x31, GameSession.Events, 0x0e39446du, 3, 5, false, true, weapon);
            var beast = session.Actors.First(a => a.Slot == 3);
            Expect(beast.Protected(now + lasts - 1) == lasts > 0 && !beast.Protected(now + lasts + 200), $"{form} kills {victim.Split('/')[1]} with 0x{weapon:x}: {(lasts > 0 ? $"untouchable for {lasts} ms" : "not protected")}");
        }
        {
            var now = 1000L;
            var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, _ => { });
            session.Start(now);
            var host = new GameChannel(data => session.Receive(data, now));
            void Send(byte op, params object?[] values) { host.Queue(op, GamePacking.Literal(Pack.Array(values))); host.Flush(now); }
            void Spawn(int slot, string prefab) => Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1, prefab, new object?[] { new object?[] { slot, 0, 0 }, new object?[] { 0, 0, 0, 1 } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
            foreach (var (slot, form) in new[] { (2, "FatMolded"), (3, "JackBaker"), (4, "Nemesis") }) Spawn(slot, $"Character/BOW/{form}/Prefab/PREF_BOW_{form}.pfb");
            Spawn(5, "Character/Player/Chris/Prefab/PREF_Pl_Chris.pfb");
            int Left(int slot) { var a = session.Actors.First(a => a.Slot == slot); a.Fade(now); return a.MaxHealth - a.Taken; }
            void Wait(int until) => now = 1000 + until;
            Wait(1500);
            Expect(Left(2) == 1400 && Left(3) == 2400 && Left(4) == 2800, "creatures, 1.5 s old: nothing lost");
            Wait(5000);
            Send(0x31, NetId.Object("RPC", "obj_RemoteSlot_0301_1"), 0xb9ad9f50u, 900, new byte[16], new byte[16], new byte[16], 5, 3);
            Expect(Left(3) is var hurt && Math.Abs(hurt - 1290) < 3, $"Jack at 5 s with 210 gone and a hit of 900: 1290 left ({hurt})");
            Wait(15000);
            Expect(Left(3) == hurt, "Jack at 15 s: the wound is more than time has taken, so nothing more is gone");
            Wait(21500);
            Expect(Math.Abs(Left(3) - 1200) < 3 && Math.Abs(Left(4) - 1400) < 3, $"at 21.5 s half is the most: Jack {Left(3)}, Nemesis {Left(4)}");
            Wait(60000);
            Expect(Math.Abs(Left(2) - 252) < 2 && Math.Abs(Left(3) - 264) < 2 && Math.Abs(Left(4) - 280) < 2 && Left(5) > 0 && session.Actors.First(a => a.Slot == 5).Taken == 0, $"after a minute: 18, 11 and 10 % are left, a survivor loses nothing ({Left(2)}, {Left(3)}, {Left(4)})");
            Expect(new Actor { Slot = 9, Generation = 1, Prefab = "/BOW/JackBaker", Lasting = 3, Keeping = 3 } is var long_ && Math.Abs(long_.Limit(25000) - 0.5f) < 0.001f && Math.Abs(long_.Limit(99000) - 0.22f) < 0.001f, "with both add-ons: 47 s, and 22 % stay");
        }
        {
            var keys = Play("FatMolded", 1, 0, 40000).Where(k => (k.Word & 0x20) != 0).ToArray();
            Expect(keys.Length > 0 && keys[0].At < 34200, $"Fat Molded, untouched: explodes when a fifth is left, at the latest 33.5 s ({(keys.Length == 0 ? "never" : $"{keys[0].At / 1000f:0.0} s")})");
        }
        output.WriteLine(failures == 0 ? "CREATURE CHECK PASS" : $"CREATURE CHECK FAIL: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
