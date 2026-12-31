namespace ReVerse.Bots;

internal static class ScoreCheck
{
    private const string Match =
        "6 0 4 20 0 0 0 0, 4 0 6 20 20 0 -1 0, 0 0 9 -1 0 0 0 0, 2 0 8 20 0 0 0 0, 3 0 12 20 0 0 0 0, 5 0 11 20 0 0 0 0, 1 0 10 20 0 0 0 0, 13 0 2 20 0 0 7 0, "
        + "3 0 7 24 0 0 0 0, 8 1 13 10 0 0 5 0, 13 2 5 12 0 0 0 10, 4 1 6 12 0 0 0 0, 6 1 14 10 0 0 0 0, 3 0 1 28 0 0 0 0, 8, 7 1 3 10 20 4 9 0, "
        + "7 1 12 12 0 0 0 0, 7, 14, 11 1 2 10 0 0 0 0, 2 1 11 10 20 0 0 0, 11 1 13 10 0 0 0 0, 1 1 10 10 0 0 0 0, 10 1 9 10 0 0 0 0, "
        + "10 1 0 12 0 0 0 0, 5 1 4 10 0 2 7 0, 5, 0 1 3 -1 0 0 9 0, 3 1 1 10 0 0 0 0, 8 0 7 20 0 0 -1 0, 8 0 14 24 0 0 0 0, 7, "
        + "12 0 6 20 0 0 0 0, 11 0 12 24 0 0 0 0, 4 0 8 20 0 2 7 0, 1 0 11 20 0 2 0 0, 8, 9 0 0 20 0 0 0 0, 0 1 9 -1 20 0 0 0, 5 0 2 20 0 0 0 0, "
        + "2 0 5 20 20 0 0 0, 12 1 13 10 0 0 0 0, 6, 14, 9, 12, 8 0 11 20 0 0 0 0";

    public static int Run(TextWriter output)
    {
        var (bad, all) = (0, 0);
        void Is(string what, object got, object want)
        {
            all++;
            if (Equals(got, want)) return;
            bad++;
            output.WriteLine($"FAIL points: {what}: {got} instead of {want}");
        }

        int[][] rows = [[20, 24, 28, 32, 36, 40, 40], [10, 12, 14, 16, 18, 20, 20], [12, 14, 16, 19, 21, 24, 24], [13, 15, 18, 20, 23, 26, 26]];
        for (var rank = 0; rank < 4; rank++)
        {
            var board = new Scoreboard();
            for (var n = 0; n < 7; n++) Is($"kill {n + 1} in a row, rank {rank}", board.Killed(0, rank, 1 + n).Base, rows[rank][n]);
        }

        int[] ends = [0, 0, 2, 4, 6, 8, 9, 9];
        for (var streak = 0; streak < 8; streak++)
        {
            var board = new Scoreboard();
            for (var n = 0; n < streak; n++) board.Killed(1, 1, 10 + n);
            Is($"end of a streak of {streak}", board.Killed(0, 0, 1).Shutdown, ends[streak]);
            Is($"streak of {streak} after death", board.Streak(1), 0);
        }

        {
            var board = new Scoreboard();
            board.Killed(1, 0, 0);
            board.Killed(2, 0, 0);
            Is("revenge on an earlier one", board.Killed(0, 0, 1).Revenge, 0);
            Is("revenge", board.Killed(0, 0, 2).Revenge, 20);
            Is("revenge twice", board.Killed(0, 0, 2).Revenge, 0);
            board.Killed(3, 0, 0);
            board.Died(0);
            Is("revenge after an own explosion", board.Killed(0, 0, 3).Revenge, 0);
        }

        {
            var board = new Scoreboard();
            foreach (var (slot, kills) in new[] { (1, 4), (2, 3), (3, 3), (4, 2), (5, 1) }) for (var n = 0; n < kills; n++) board.Killed(slot, 1, 20 + slot * 10 + n);
            foreach (var (slot, place, points) in new[] { (1, 0, 9), (2, 1, 7), (3, 1, 7), (4, 3, 0), (5, 4, 0), (6, -1, 0) })
            {
                Is($"place of {slot}", board.Place(slot), place);
                Is($"points for place {place + 1}", board.Worth(0, 0, slot).Place, points);
            }
        }

        for (var rank = 0; rank < 4; rank++) Is($"grab, rank {rank}", new Scoreboard().Worth(0, rank, 1, true).Grab, new[] { 0, 0, 10, 20 }[rank]);
        {
            var board = new Scoreboard();
            board.Killed(0, 1, 1);
            Is("a victim without points", board.Score(1), 0);
            board.Killed(2, 1, 0);
            Is("a death", board.Score(0), 5);
            board.Died(0);
            board.Died(0);
            Is("two more", board.Score(0), 0);
        }
        {
            var board = new Scoreboard();
            var line = 0;
            foreach (var row in Match.Split(", "))
            {
                line++;
                var n = row.Split(' ').Select(int.Parse).ToArray();
                if (n.Length == 1) { board.Died(n[0]); continue; }
                var p = board.Killed(n[0], n[1], n[2], n[7] > 0);
                foreach (var (what, got, want) in new[] { ("kill", p.Base, n[3]), ("revenge", p.Revenge, n[4]), ("streak", p.Shutdown, n[5]), ("place", p.Place, n[6]), ("grab", p.Grab, n[7]) })
                    if (want >= 0) Is($"match, kill {line}, {what}", got, want);
            }
        }
        output.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} points: {all - bad} of {all}");
        return bad == 0 ? 0 : 1;
    }
}
