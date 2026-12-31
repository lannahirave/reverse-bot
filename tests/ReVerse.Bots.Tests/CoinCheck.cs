namespace ReVerse.Bots;

internal static class CoinCheck
{
    private static readonly Dictionary<string, (int From, int To)> Own = new()
    {
        ["Leon"] = (21, 29), ["Claire"] = (30, 37), ["HUNK"] = (38, 47), ["Jill"] = (48, 56), ["Chris"] = (57, 64), ["Ada"] = (65, 75),
        ["Umber Eyes"] = (76, 84), ["Tundra"] = (85, 95), ["Night Howl"] = (96, 105), ["Canine"] = (106, 115), ["Lobo"] = (116, 126),
        ["Quickdraw Army"] = (140, 145), ["M4"] = (170, 175), ["AKM"] = (182, 187), ["Glock 17"] = (188, 193), ["PKM"] = (194, 199),
        ["M110"] = (206, 211), ["Crossbow"] = (218, 222)
    };

    public static int Run(TextWriter output)
    {
        var bad = 0;
        foreach (var who in Survivor.All)
        {
            var human = who.Coins.Take(4).Select(c => (int)c.Kind).ToArray();
            var creature = who.Coins.Skip(4).Select(c => (int)c.Kind).ToArray();
            bool Fits(int coin) => coin is > 0 and <= 20 || new[] { who.Name, who.Sidearm.Name, who.Primary.Name }.Any(n => Own.TryGetValue(n, out var r) && coin >= r.From && coin <= r.To);
            var fine = human.Length == 4 && creature.Length == 3 && human.All(Fits) && creature.All(c => c is >= 223 and <= 234)
                && who.Coins.Select(c => c.Kind).Distinct().Count() == 7 && who.Coins.All(c => c.Level is >= 1 and <= 3);
            if (fine) continue;
            bad++;
            output.WriteLine($"FAIL coins of {who.Name}: {string.Join(", ", who.Coins)}");
        }
        output.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} coins: {Survivor.All.Length - bad} of {Survivor.All.Length} characters");
        foreach (var member in new byte[] { 1, 2, 5, 6, 14 })
        {
            var sent = Sent(member);
            var coins = sent is { Length: 4 } && sent[3] is object?[] list ? list.OfType<object?[]>().ToArray() : [];
            var right = sent is { Length: 4 } && sent[2] is long to && to == member && coins.Length == 7
                && coins.Select((c, i) => c.Length == 5 && c[3] is long whose && whose == member && c[4] is long place && place == i).All(ok => ok);
            output.WriteLine($"{(right ? "PASS" : "FAIL")} member {member} sends its coins for member {string.Join(", ", coins.Select(c => c[3]).Distinct())}");
            if (!right) bad++;
        }
        return bad == 0 ? 0 : 1;
    }

    private static object?[]? Sent(byte member)
    {
        const uint ReadyProgress = 0xdf018130, Abilities = 0x897b0af8;
        object?[]? found = null;
        var now = 1000L;
        var fromBot = new GameChannel(_ => { });
        fromBot.Message += (op, body) =>
        {
            var p = 0;
            if ((op & 0x40) != 0 || Pack.Read(body, ref p) is not object?[] v) return;
            if (v.Length > 0 && v[0] is object?[]) v = v[1..];
            if (v.Length > 1 && v[1] is long message && message == Abilities) found = v;
        };
        var session = new GameSession(1, 2, member, "bot", "account", fromBot.Receive, _ => { });
        session.Start(now);
        var host = new GameChannel(data => session.Receive(data, now));
        host.Queue(0x31, GamePacking.Literal(Pack.Array([GameSession.Session, ReadyProgress, 3, 0])));
        for (var end = now + 2000; now < end && found is null; now += 16) { host.Flush(now); session.Tick(now); }
        return found;
    }
}
