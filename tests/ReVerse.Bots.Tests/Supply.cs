using System.Globalization;

namespace ReVerse.Bots;

internal sealed class Supply
{
    private sealed record Group(Item Kind, long Start, long Wait, int What, int[] Spots) { public required long[] Due { get; init; } }

    private readonly List<Group> groups = [];
    private readonly List<(long From, long To, int Most)> limits = [];
    private readonly Dictionary<int, (Group Group, int Place)> lies = [];

    public Supply(string map)
    {
        using var file = typeof(Supply).Assembly.GetManifestResourceStream("supply/" + map) ?? throw new FileNotFoundException("no supply for " + map);
        using var reader = new StreamReader(file);
        static long Ms(string seconds) => seconds == "-" ? long.MaxValue / 4 : (long)(double.Parse(seconds, CultureInfo.InvariantCulture) * 1000);
        while (reader.ReadLine() is { } line)
        {
            var part = line.Split('\t');
            if (part[0] == "limit") { limits.Add((Ms(part[1]), Ms(part[2]), int.Parse(part[3]))); continue; }
            var kind = part[0] switch { "virus" => Item.Virus, "herb" => Item.Herb, "ammo" => Item.Ammo, _ => Item.SuperWeapon };
            var what = kind switch { Item.Virus => 1, Item.Herb => 3, Item.Ammo => 21, _ => Heavy.OfType(Convert.ToInt32(part[4], 16))!.Item };
            groups.Add(new(kind, Ms(part[1]), Ms(part[3]), what, [.. part[5].Split(' ').Select(int.Parse)]) { Due = Enumerable.Repeat(Ms(part[1]), int.Parse(part[2])).ToArray() });
        }
    }

    public void Update(long now, int held, Dictionary<int, int> items, Random random)
    {
        foreach (var group in groups)
            for (var place = 0; place < group.Due.Length; place++)
            {
                if (now < group.Due[place]) continue;
                if (group.Kind == Item.Virus && held + lies.Values.Count(l => l.Group.Kind == Item.Virus) >= limits.First(l => now < l.To || l == limits[^1]).Most) continue;
                var free = group.Spots.Where(s => items.GetValueOrDefault(s) == 0).ToArray();
                if (free.Length == 0) continue;
                var spot = free[random.Next(free.Length)];
                (items[spot], lies[spot], group.Due[place]) = (group.What, (group, place), long.MaxValue);
            }
    }

    public void Taken(int spot, long now)
    {
        if (lies.Remove(spot, out var was)) was.Group.Due[was.Place] = now + was.Group.Wait;
    }
}
