namespace ReVerse.Bots;

internal static class HeavyCheck
{
    private const uint ItemTaken = 0xa2149808, Slot3 = 0x300;

    public static int Run(TextWriter output, string maps)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }

        var types = new List<int>();
        var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, _ => { });
        session.Armed += types.Add;
        session.Start(1000);
        var host = new GameChannel(data => session.Receive(data, 1000));
        foreach (var item in new[] { 0x53007201, 349, 0x53007000 })
        {
            host.Queue(0x31, GamePacking.Literal(Pack.Array([NetId.Object("RPC", "RemoteSlot_03"), ItemTaken, item, 1, 1, -1, false])));
            host.Flush(1100);
        }
        Expect(types.SequenceEqual([0x7201, 0x7000]), $"the host hands out two of them and a capsule ({string.Join(", ", types.Select(t => t.ToString("x4")))})");

        Hands hands = null!;
        List<(long At, uint Word, Trigger Key)> sent = [];
        var clock = 0L;
        void Fresh() { hands = new(Skill.Level(4), new Random(1)); hands.Reset(); sent.Clear(); clock = 10_000; }
        void Play(int time, Action<long>? act = null)
        {
            for (var end = clock + time; clock < end; clock += 16)
            {
                hands.Tick(clock);
                act?.Invoke(clock);
                sent.Add((clock, hands.WeaponSync, hands.Trigger));
            }
        }
        static bool Held(uint word) => (word & 0xf00) == Slot3;
        bool Clean() => sent.Zip(sent.Skip(1)).All(p => (p.First.Word & 0xfff) == (p.Second.Word & 0xfff) || p.Second.Key == Trigger.ChangeWeapon && p.First.Key != Trigger.ChangeWeapon
            || Held(p.First.Word) && !Held(p.Second.Word) && p.First.Key == Trigger.Attack);

        Fresh();
        var usual = hands.WeaponSync;
        hands.Arm(Heavy.OfType(0x7201)!);
        Play(200);
        Expect(sent.All(s => s.Word == usual) && hands.Heavy is not null, "picked up, it stays on the back");
        Play(2500, now => { if (!hands.HeavyOut && hands.Heavy is not null) hands.Swap(true, now); else if (hands.HeavyOut) hands.Shoot(now); });
        var drawn = sent.First(s => Held(s.Word));
        var fired = sent.First(s => s.Key == Trigger.Attack);
        Expect(drawn is { Word: 0x01000330, Key: Trigger.ChangeWeapon } && fired.At - drawn.At >= 1080, $"drawn with the key, fired {fired.At - drawn.At} ms later");
        Expect(sent.Count(s => s.Key == Trigger.Attack && Held(s.Word)) == 1 && sent.First(s => s.At > fired.At).Word == usual, "the word of the usual gun from the next command on");
        var back = sent.First(s => s.At > fired.At && s.Key == Trigger.ChangeWeapon).At - fired.At;
        Expect(back is > 660 and < 880 && hands.Heavy is null && Clean(), $"the key once more after {back} ms, and nothing is left of it");

        foreach (var (type, name) in new[] { (0x7000, "rocket launcher"), (0x7202, null) })
        {
            Fresh();
            hands.Arm(Heavy.OfType(0x7201)!);
            Play(1500, now => hands.Swap(true, now));
            hands.Arm(Heavy.OfType(type));
            Play(16);
            Expect(hands.HeavyOut && hands.Heavy!.Name == "acid launcher", $"{name ?? "one it cannot use"} picked up with another in the hand: that one stays there");
            Play(4500, now => { if (!hands.HeavyOut) hands.Swap(true, now); else hands.Shoot(now); });
            var words = sent.Where(s => Held(s.Word)).Select(s => s.Word & 0xff).Distinct().ToArray();
            Expect(Clean() && words.SequenceEqual(name is null ? [0x30u] : [0x30u, 0x2du]) && hands.Heavy is null && sent.Count(s => s.Key == Trigger.Attack && Held(s.Word)) == words.Length,
                name is null ? "and nothing to draw after its shot" : "and the new one is drawn and fired after its shot");
        }

        Fresh();
        hands.Arm(Heavy.OfType(0x7201)!);
        Play(2000, now => hands.Swap(true, now));
        Play(16, now => { hands.Shoot(now); hands.Arm(Heavy.OfType(0x7300)); });
        Play(500);
        Expect(Clean() && !hands.HeavyOut && hands.Heavy?.Name == "MGL", "picked up in the moment of the shot: the new one stays");

        var gait = new Gait();
        var rocket = Form.Of("Nemesis").Abilities.First(a => a.Blast > 0);
        var taps = new List<(int Down, int Up)>();
        for (int t = 0, down = -1; t < 8000; t += 8)
        {
            if (t is 0 or 4000) gait.Press(rocket.Bit, rocket.Second, rocket.Time, 10_000 + t); else gait.Walk(false, 10_000 + t, 800);
            var key = (gait.Word & rocket.Bit) != 0;
            if (key && down < 0) down = t;
            if (!key && down >= 0) { taps.Add((down, t)); down = -1; }
        }
        Expect(taps.Select(p => p.Down).SequenceEqual([0, 504, 4000, 4504]) && taps.All(p => p.Up - p.Down is > 60 and < 190), $"Nemesis taps to aim and to fire: {string.Join(", ", taps)}");

        foreach (var map in NavMap.LoadAll(maps))
        {
            var random = new Random(1);
            var (seen, open, corner, hidden, bad) = (0, 0, 0, 0, 0);
            for (var i = 0; i < 20000; i++)
            {
                var (from, place) = (map.Random(random), map.Random(random));
                if ((place - from).Flat is < 5 or > 16 || MathF.Abs(place.Y - from.Y) > 3) continue;
                var (eye, body) = (from + new Vec3(0, Perception.EyeHeight, 0), place + new Vec3(0, Perception.ChestHeight, 0));
                var visible = map.Clear(eye, body);
                if (!visible && !Enumerable.Range(0, 8).Any(k => map.Clear(eye, body + Vec3.Along(k * MathF.PI / 4) * 2) && map.Clear(body, body + Vec3.Along(k * MathF.PI / 4) * 2))) continue;
                if (visible) seen++; else hidden++;
                if (Splash.At(map, eye, place, 4) is not { } mark) continue;
                if (visible) open++; else corner++;
                var line = mark - eye;
                var end = map.Hit(eye, eye + line * (1 + 3 / line.Length)) ?? mark;
                if (visible && map.Hit(eye, mark) is null) end = mark;
                if ((end - body).Length > 2.5f || (end - eye).Flat < 3.5f) bad++;
            }
            Expect(seen > 200 && open == seen && bad * 50 < open + corner && corner > 0, $"{map.Name}: an explosion for {open} of {seen} in view and {corner} of {hidden} just out of view, {bad} at the wrong place");
        }

        output.WriteLine($"{(failures == 0 ? "PASS" : "FAIL")} super weapons");
        return failures == 0 ? 0 : 1;
    }
}
