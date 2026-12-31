namespace ReVerse.Bots;

internal readonly record struct Points(int Base, int Revenge, int Shutdown, int Place, int Grab)
{
    public int Total => Base + Revenge + Shutdown + Place + Grab;
}

internal sealed class Scoreboard
{
    public const int Death = 5;
    private const int Kill = 10, RevengePoints = 20;
    private static readonly float[] Streaks = [1, 1, 1.2f, 1.4f, 1.6f, 1.8f, 2];
    private static readonly int[] Shutdowns = [0, 0, 2, 4, 6, 8, 9], Places = [9, 7, 5], Grabs = [0, 0, 10, 20];
    private static readonly float[] Ranks = [2, 1, 1.2f, 1.3f];

    private sealed class Line { public int Score, Streak, Killer = -1; }
    private readonly Dictionary<int, Line> lines = [];
    private Line Of(int slot) => lines.TryGetValue(slot, out var line) ? line : lines[slot] = new();

    public int Score(int slot) => Of(slot).Score;
    public int Streak(int slot) => Of(slot).Streak;
    public int Killer(int slot) => Of(slot).Killer;
    public int Place(int slot) => Of(slot) is { Score: > 0 } line ? lines.Values.Count(l => l.Score > line.Score) : -1;

    public Points Worth(int killer, int rank, int victim, bool held = false) => new(
        (int)(Kill * Streaks[Math.Min(Of(killer).Streak + 1, 6)] * Ranks[rank]),
        Of(killer).Killer == victim ? RevengePoints : 0,
        Shutdowns[Math.Min(Of(victim).Streak, 6)],
        Place(victim) is >= 0 and < 3 and var place ? Places[place] : 0,
        held ? Grabs[rank] : 0);

    public Points Killed(int killer, int rank, int victim, bool held = false)
    {
        var points = Worth(killer, rank, victim, held);
        var (by, of) = (Of(killer), Of(victim));
        by.Streak++;
        by.Score += points.Total;
        if (by.Killer == victim) by.Killer = -1;
        of.Killer = killer;
        Lost(of);
        return points;
    }

    public void Died(int slot)
    {
        Of(slot).Killer = -1;
        Lost(Of(slot));
    }

    private static void Lost(Line line) => (line.Score, line.Streak) = (Math.Max(0, line.Score - Death), 0);

    public void Clear() => lines.Clear();
}
