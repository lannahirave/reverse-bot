namespace ReVerse.Bots;

internal static class StunCheck
{
    private const uint OwnDamage = 0x5ce3f41b;

    public static int Run(TextWriter output, string maps)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }

        var map = NavMap.LoadAll(maps).First(m => m.Name == "rpd");
        var now = 1000L;
        (Brain Brain, Action<long, double, int> Hurt, GameSession Session) Enter(bool foe, string who = "Chris")
        {
            now = 1000;
            var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, _ => { });
            var brain = new Brain(session, [map], 4, 1, _ => { });
            session.Start(now);
            var host = new GameChannel(data => session.Receive(data, now));
            void Send(byte op, params object?[] values)
            {
                host.Queue(op, (op & 0x10) != 0 ? GamePacking.Literal(Pack.Array(values)) : Pack.Array(values));
                host.Flush(now);
            }
            void Spawn(int slot, Vec3 at) => Send(0x11, NetId.Object("RPF", $"RemoteSlot_{slot:00}"), 11, 1, 1, $"Character/Player/{who}/Prefab/PREF_Pl_{who}.pfb",
                new object?[] { new object?[] { at.X, at.Y, at.Z }, new object?[] { 0, 0, 0, 1 } }, $"obj_RemoteSlot_{slot:00}01_1", "", 0x04d11a42, 1);
            var place = map.Spawns[0];
            Spawn(3, place);
            if (foe) Spawn(5, Enumerable.Range(0, 8).Select(i => place + Vec3.Along(i * MathF.PI / 4) * 6).First(p => map.Nearest(p, 0.5f) >= 0
                && map.Clear(place + new Vec3(0, Perception.EyeHeight, 0), p + new Vec3(0, Perception.ChestHeight, 0))));
            Send(0x31, GameSession.Events, 0x48c145a4u);
            return (brain, (word, seconds, health) =>
            {
                List<byte> message = [0x98];
                foreach (var value in new object[] { NetId.Object("RPC", "obj_RemoteSlot_0301_1"), OwnDamage, word, new byte[16] }) Pack.Write(message, value);
                message.Add(0xca);
                message.AddRange(PeerCodec.U32(BitConverter.SingleToUInt32Bits((float)seconds)));
                foreach (var value in new object[] { health, false, false }) Pack.Write(message, value);
                host.Queue(0x31, GamePacking.Literal([.. message]));
                host.Flush(now);
            }, session);
        }

        (int Still, float Way, List<(int At, Trigger Key)> Keys) Play(long word, double seconds, int health, bool foe)
        {
            var (brain, hurt, _) = Enter(foe);
            Vec3 last = default;
            for (var end = now + 6000; now < end; now += 8) if (brain.Think(now) is { } c) last = c.Position;
            var (hit, still, way, held, id) = (now, -1, 0f, last, (byte)0);
            var keys = new List<(int, Trigger)>();
            hurt(word, seconds, health);
            for (; now < hit + 6000; now += 8)
            {
                if (brain.Think(now) is not { } c) continue;
                if (still < 0 && (c.Position - held).Flat > 0.02f) still = (int)(now - hit);
                if (now < hit + 1000) way += (c.Position - last).Flat;
                last = c.Position;
                if (c.TriggerId != id && c.Trigger != Trigger.None && now > hit) keys.Add(((int)(now - hit), c.Trigger));
                id = c.TriggerId;
            }
            return (still < 0 ? 6000 : still, way, keys);
        }

        foreach (var (word, seconds, name, least, most) in new[]
        {
            (0x4010100L, 0.0, "a light blow", 990, 1100), (0x4020100, 0, "a stronger one", 2190, 2300), (0x4010300, 0, "the arrow", 2490, 2600), (0x4020300, 0, "a knock-down", 3970, 4080),
            (0x4030300, 0, "an explosion", 3970, 4080), (0x4010400, 0, "a shell", 1190, 1300), (0x4000500, 0, "the flash", 1810, 1920), (0x4000700, 2.4, "the electro gun", 2390, 2500),
            (0x4000700, 2, "the trap", 1990, 2100), (0x4000e02, 0, "being held", 3990, 4100)
        })
        {
            var alone = Play(word, seconds, 300, false);
            Expect(alone.Still >= least && alone.Still <= most, $"{name}: stands for {alone.Still} ms");
            var fight = Play(word, seconds, 300, true);
            var stun = Stun.Of(word, seconds)!.Value;
            var first = fight.Keys.FirstOrDefault(k => k.Key != Trigger.ChangeWeapon);
            Expect(fight.Still >= stun.Roll - 16 && first.At >= stun.Roll - 16 && (first.Key == Trigger.Dodge || first.At >= stun.Time - 16), $"{name}, with an enemy in front: {first.Key} after {first.At} ms, moves after {fight.Still} ms");
        }
        var shot = Play(0, 0, 300, false);
        Expect(shot.Still < 100, $"a plain shot: goes on after {shot.Still} ms");
        var gas = Play(0x2000c00, 0, 300, true);
        Expect(gas.Still < 300 && gas.Way < 3.1f || gas.Keys.Any(k => k.Key == Trigger.Dodge), $"gas: walks on after {gas.Still} ms, {gas.Way:0.0} m in the first second");
        Expect(!gas.Keys.Any(k => k.At < 1480 && k.Key is not (Trigger.Dodge or Trigger.ChangeWeapon)), $"gas: {string.Join(", ", gas.Keys.Take(2).Select(k => $"{k.Key} after {k.At} ms"))}");

        (int From, int Until, int Working) Armor(long word)
        {
            var (brain, hurt, _) = Enter(true);
            var (from, until, working, thrown) = (-1L, -1L, -1L, false);
            for (var end = now + 40000; now < end && until < 0; now += 8)
            {
                if (from >= 0 && word != 0 && !thrown && now >= from + 400) { hurt(word, 2, 300); thrown = true; }
                if (brain.Think(now) is not { } c) continue;
                if ((c.Skills & 0x10) != 0) { if (from < 0) from = now; if (working < 0 && (c.Skills & 0x20) != 0) working = now; }
                else if (from >= 0) until = now;
            }
            return ((int)from, (int)(until - from), (int)(working - from));
        }
        foreach (var (word, name) in new[] { (0L, "undisturbed"), (0x4000500L, "through a flash"), (0x4000700, "through a current") })
        {
            var armor = Armor(word);
            Expect(armor.From >= 0 && armor.Until is >= 6490 and <= 6540 && armor.Working is > 0 and < 700, $"Tough, {name}: on for {armor.Until} ms, \"working\" after {armor.Working} ms");
        }
        {
            var (brain, hurt, session) = Enter(false, "Claire");
            var (key, safe, open) = (-1L, -1L, -1L);
            for (var end = now + 5000; now < end; now += 8) brain.Think(now);
            hurt(0, 0, 200);
            for (var end = now + 40000; now < end && open < 0; now += 8)
            {
                if (brain.Think(now) is { } c && key < 0 && (c.Skills & 0x10) != 0) key = now;
                if (key >= 0 && safe < 0 && session.Own!.Protected(now)) safe = now;
                if (safe >= 0 && !session.Own!.Protected(now)) open = now;
            }
            Expect(key >= 0 && safe - key is >= 0 and <= 40 && open - key is >= 2440 and <= 2540, $"first aid: protected {safe - key} ms after the key, until {open - key} ms");
        }
        foreach (var hits in new[] { true, false })
        {
            var (moments, shots, bad) = (0, 0, new List<string>());
            for (var after = 0; after <= 3200; after += 8)
            {
                var hands = new Hands(Skill.Level(4), new Random(1));
                hands.Reset("Tundra", 0);
                var from = 20000L;
                hands.Tick(from);
                if (!hands.UseSkill(0, from)) break;
                var time = from;
                while (time < from + after)
                {
                    hands.Tick(time += 8);
                    if (hands.DartReady) hands.Shoot(time);
                    if (hands.Trigger == Trigger.Attack) hands.DartHits = hits;
                }
                moments++;
                if (hands.Dart && hands.Trigger == Trigger.Attack) shots++;
                var up = time + Stun.Of(0x4020300, 0)!.Value.Time;
                hands.Drop(time);
                hands.Hold(up);
                for (var id = hands.TriggerId; time < up - 8; id = hands.TriggerId)
                {
                    hands.Tick(time += 8);
                    if (hands.TriggerId == id || hands.Trigger is Trigger.None or Trigger.ChangeWeapon) continue;
                    bad.Add($"{after} ms: {hands.Trigger}, {up - time} ms left");
                    break;
                }
            }
            Expect(moments == 401 && shots == (hits ? 4 : 2) && bad.Count == 0,
                $"Killer Bee, first dart {(hits ? "hits" : "misses")}, knocked down at {moments} moments, {shots} during a shot: {(bad.Count == 0 ? "no key" : $"{bad.Count} with a key, {bad[0]}")}");
        }
        output.WriteLine(failures == 0 ? "STUN CHECK PASS" : $"STUN CHECK FAIL: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
