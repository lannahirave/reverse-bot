namespace ReVerse.Bots;

internal sealed partial class Arena
{
    private sealed record Line(string Side, int Match, int Score, Points Won, int Lost, int Kills, int Deaths, Shape[] Shapes, int Best, int Choices, int Valued, Dictionary<string, Shape> Plays);

    private static Skill Changed(Skill skill, string settings)
    {
        var changed = skill with { };
        foreach (var part in settings.Split(',').Select(s => s.Split('=')))
        {
            var property = typeof(Skill).GetProperty(part[0]) ?? throw new ArgumentException("no such setting: " + part[0]);
            property.SetValue(changed, Convert.ChangeType(part[1], property.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
        }
        return changed;
    }

    public static int Bench(NavMap[] maps, int[] skills, int bots, int seeds, int seconds, Survivor[]? characters, int versus, string? tried, int firstSeed, TextWriter output)
    {
        var bad = 0;
        foreach (var skill in skills)
        {
            var twice = versus >= 0 || tried is not null ? 2 : 1;
            var matches = maps.Length * seeds * twice;
            var lines = new List<Line>();
            var faults = new List<string>();
            Parallel.ForEach(Enumerable.Range(0, matches), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, match =>
            {
                var map = maps[match / twice % maps.Length];
                var arena = new Arena(map, skill, bots, firstSeed + match / twice / maps.Length, false, characters, TextWriter.Null, versus, tried, 1 - match % twice);
                arena.Play(seconds);
                lock (lines)
                {
                    foreach (var m in arena.members.Where(m => m.Measured))
                        lines.Add(new(m.Tried ? tried! : versus >= 0 ? BotCatalog.Skills[m.Level].ToString() : "", match / twice, arena.board.Score(m.OwnSlot), m.Won, m.Lost, m.Kills, m.Deaths,
                            m.Shapes, m.BestStreak, m.Choices, m.Valued, m.Plays));
                    faults.AddRange(arena.faults.Select(f => $"{map.Name}: {f.Key}: {f.Value.Count} times, first: {f.Value.Example}"));
                }
            });
            output.WriteLine($"{BotCatalog.Skills[skill]}: {matches} matches, {bots} bots, {seconds} s; per bot and match");
            output.WriteLine($"  {"",-16}{"points",8}{"kills",7}{"deaths",7}{"a kill",7} | {"base",6}{"revenge",8}{"streaks",8}{"leaders",8}{"grabs",6}{"deaths",7} | {"streak",6}{"best target",12}");
            var sides = lines.GroupBy(l => l.Side).OrderBy(g => g.Key == tried ? 0 : 1).ThenBy(g => g.Key).ToArray();
            foreach (var side in sides)
            {
                double Each(Func<Line, double> of) => side.Average(of);
                output.WriteLine($"  {side.Key,-16}{Each(l => l.Score),8:0.0}{Each(l => l.Kills),7:0.0}{Each(l => l.Deaths),7:0.0}{side.Sum(l => l.Won.Total) / (double)Math.Max(1, side.Sum(l => l.Kills)),7:0.0} | " +
                    $"{Each(l => l.Won.Base),6:0.0}{Each(l => l.Won.Revenge),8:0.0}{Each(l => l.Won.Shutdown),8:0.0}{Each(l => l.Won.Place),8:0.0}{Each(l => l.Won.Grab),6:0.0}{-Each(l => l.Lost),7:0.0} | " +
                    $"{Each(l => l.Best),6:0.0}{side.Sum(l => l.Valued) * 100 / Math.Max(1, side.Sum(l => l.Choices)),11}%");
            }
            string[] names = ["survivor", "Fat Molded", "other creature"];
            foreach (var side in sides)
                for (var k = 0; k < 3; k++)
                {
                    int lives = side.Sum(l => l.Shapes[k].Lives), kills = side.Sum(l => l.Shapes[k].Kills), points = side.Sum(l => l.Shapes[k].Points);
                    var time = side.Sum(l => l.Shapes[k].Time) / 1000.0;
                    if (lives > 0) output.WriteLine($"    {(sides.Length == 2 ? side.Key + ": " : "")}a life as {names[k],-14} {lives / (double)side.Count(),4:0.0} a match, {time / lives,3:0} s, {kills / (double)lives:0.0} kills, {points / (double)lives:0} points, {points * 60 / time:0} a minute");
                }
            if (sides.Length == 1)
                foreach (var who in lines.SelectMany(l => l.Plays).GroupBy(p => p.Key).OrderByDescending(g => g.Sum(p => p.Value.Points) / (double)g.Sum(p => p.Value.Time)))
                {
                    int lives = who.Sum(p => p.Value.Lives), kills = who.Sum(p => p.Value.Kills), points = who.Sum(p => p.Value.Points);
                    var time = who.Sum(p => p.Value.Time) / 1000.0;
                    output.WriteLine($"    {who.Key,-12} {time / lives,3:0} s a life, {kills / (double)lives:0.00} kills, {points / (double)lives,3:0} points, {points * 60 / time,3:0} a minute; {who.Sum(p => p.Value.Damage) * 60 / time,5:0} damage a minute; enemy in view {Part(s => s.Open, s => s.Time)}, of that shooting {Part(s => s.Fired, s => s.Open)}, reloading {Part(s => s.Loading, s => s.Open)}, skills {Part(s => s.Skill, s => s.Open)}");
                    string Part(Func<Shape, long> of, Func<Shape, long> all) => $"{who.Sum(p => of(p.Value)) * 100 / Math.Max(1, who.Sum(p => all(p.Value)))}%";
                }
            if (sides.Length == 2)
            {
                var gaps = lines.GroupBy(l => l.Match).Select(g => g.Where(l => l.Side == sides[0].Key).Average(l => l.Score) - g.Where(l => l.Side == sides[1].Key).Average(l => l.Score)).ToArray();
                var mean = gaps.Average();
                var error = Math.Sqrt(gaps.Sum(g => (g - mean) * (g - mean)) / Math.Max(1, gaps.Length - 1) / gaps.Length);
                output.WriteLine($"  {sides[0].Key.PadLeft(1)} ahead by {mean:0.0} +- {error:0.0} points a match ({mean * 100 / Math.Max(1, sides[1].Average(l => l.Score)):0.0} %)");
            }
            foreach (var fault in faults.Take(5)) output.WriteLine("  FAULT " + fault);
            bad += faults.Count;
        }
        return bad == 0 ? 0 : 1;
    }
}
