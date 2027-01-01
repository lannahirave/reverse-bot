namespace ReVerse.Bots;

internal static class AmmoCheck
{
    public static int Run(TextWriter output, string maps)
    {
        var failures = 0;
        void Expect(bool ok, string what) { output.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }
        var map = NavMap.LoadAll(maps).First(m => m.Name == "rpd");
        const long rifle = 0x1000002, shells = 0x1000001, bolts = 0x100000a;
        foreach (var (who, item, other, box, most) in new[] { ("Jill", rifle, bolts, 78, 120), ("Ada", bolts, rifle, 18, 24), ("Leon", shells, rifle, 10, 16), ("Umber Eyes", rifle, shells, 22, 24) })
        {
            var now = 1000L;
            var session = new GameSession(1, 2, 3, "bot", "account", _ => { }, _ => { }, Survivor.All.Single(s => s.Name == who));
            var brain = new Brain(session, [map], 2, 1, _ => { });
            session.Start(now);
            var host = new GameChannel(data => session.Receive(data, now));
            void Send(byte op, params object?[] values)
            {
                host.Queue(op, (op & 0x10) != 0 ? GamePacking.Literal(Pack.Array(values)) : Pack.Array(values));
                host.Flush(now);
                for (var end = now + 80; now < end; now += 8) brain.Think(now);
            }
            var at = map.Spawns[0];
            var body = Survivor.All.Single(s => s.Name == who).Prefab[0];
            Send(0x11, NetId.Object("RPF", "RemoteSlot_03"), 11, 1, 1, $"Character/Player/{body}/Prefab/PREF_Pl_{body}.pfb",
                new object?[] { new object?[] { at.X, at.Y, at.Z }, new object?[] { 0, 0, 0, 1 } }, "obj_RemoteSlot_0301_1", "", 0x04d11a42, 1);
            Send(0x31, GameSession.Events, 0x48c145a4u);
            void Box() => Send(0x21, NetId.Object("RPC", "RemoteSlot_03"), 0xa2149808u, 0x1000032L, 40, 2, -1, false);
            void Count(long what, int rounds) => Send(0x21, NetId.Object("RPC", "obj_RemoteSlot_0301_1"), 0xf98c2599u, what, rounds);
            Box();
            var one = brain.Hands.Reserve;
            Count(other, 99);
            var same = brain.Hands.Reserve;
            Box(); Box(); Box();
            var full = brain.Hands.Reserve;
            Count(item, 5);
            var told = brain.Hands.Reserve;
            Expect((one, same, full, told) == (box, box, most, 5), $"{who}: {one} spare rounds after a box, {same} after a count of other ammunition, {full} after three more boxes, {told} when the host counts 5");
        }
        output.WriteLine(failures == 0 ? "AMMO CHECK PASS" : $"AMMO CHECK FAIL: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
