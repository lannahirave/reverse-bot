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
        return bad == 0 ? 0 : 1;
    }
}
