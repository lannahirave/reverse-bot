namespace ReVerse.Bots;

internal static class Program
{
    private static int Main(string[] args)
    {
        var noPause = args.Contains("--no-pause") || Console.IsInputRedirected || Console.IsOutputRedirected;
        var code = 1;
        try { code = Run(args); }
        catch (Exception error) { Console.Error.WriteLine("Unexpected error: " + error); }
        if (!noPause)
        {
            Console.WriteLine("Press any key to close...");
            Console.ReadKey(true);
        }
        return code;
    }

    private static int Run(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        int Number(string name, int standard) => Value(name) is { } text ? int.Parse(text) : standard;
        if (args.Contains("--help") || args.Contains("-h")) { Help(); return 2; }

        var maps = NavMap.LoadAll(Path.Combine(AppContext.BaseDirectory, "maps"));
        Arena.Humans = args.Contains("--humans");
        if (Value("--focus") is { } focus) Arena.Focus = Survivor.Parse(focus)[0];
        if (args.Contains("--score"))
            return Arena.Bench(Value("--map") is { } one ? [maps.Single(m => m.Name == one)] : maps, Value("--skill") is null ? [.. Enumerable.Range(0, BotCatalog.Skills.Count)] : [Number("--skill", 1)],
                Number("--bots", 10), Number("--seeds", 4), Number("--seconds", 300), Survivor.Parse(Value("--characters")) ?? Survivor.All, Number("--versus", -1), Value("--try"), Number("--seed", 1), Console.Out);
        if (Value("--map") is { } name)
        {
            var arena = new Arena(maps.Single(m => m.Name == name), Number("--skill", 1), Number("--bots", 4), Number("--seed", 1),
                args.Contains("--verbose"), Survivor.Parse(Value("--characters")), Console.Out);
            return arena.Run(Number("--seconds", 300));
        }

        var seconds = Number("--seconds", 300);
        var jobs = new List<Func<TextWriter, int>>();
        foreach (var map in maps)
        {
            jobs.Add(output => Arena.CheckNavigation([map], output));
            foreach (var skill in Enumerable.Range(0, BotCatalog.Skills.Count))
                jobs.Add(output => new Arena(map, skill, 4, skill + 1, false, Survivor.All, output).Run(seconds));
        }
        foreach (var survivor in Survivor.All)
            jobs.Add(output => { output.WriteLine(survivor.Name); return new Arena(maps.First(m => m.Name == "rpd"), 3, 4, 1, false, [survivor], output).Run(seconds); });

        var failed = (ConnectionCheck.Run() == 0 ? 0 : 1) + MineCheck.Run(Console.Out) + CoinCheck.Run(Console.Out) + ScoreCheck.Run(Console.Out) + HeavyCheck.Run(Console.Out, Path.Combine(AppContext.BaseDirectory, "maps")) + StunCheck.Run(Console.Out, Path.Combine(AppContext.BaseDirectory, "maps")) + AimCheck.Run(Console.Out, Path.Combine(AppContext.BaseDirectory, "maps")) + CreatureCheck.Run(Console.Out, Path.Combine(AppContext.BaseDirectory, "maps")) + AmmoCheck.Run(Console.Out, Path.Combine(AppContext.BaseDirectory, "maps"));
        Parallel.ForEach(jobs, job =>
        {
            var output = new StringWriter();
            int result;
            try { result = job(output); }
            catch (Exception error) { output.WriteLine("FAIL " + error); result = 1; }
            lock (jobs)
            {
                Console.Write(output);
                if (result != 0) failed++;
            }
        });
        Console.WriteLine(failed == 0 ? $"ALL PASS ({jobs.Count + 8} checks)" : $"{failed} OF {jobs.Count + 8} CHECKS FAILED");
        return failed == 0 ? 0 : 1;
    }

    private static void Help() => Console.WriteLine("""
        ReVerse.Bots.Tests - checks without a server and without the game

          (no arguments)     the connection, landmines, coins, points, super weapons, stuns, aim, routes on every map, and simulated matches with every skill and character
          --seconds S        length of a simulated match (default 300)
          --map NAME         one simulated match alone, with --skill 0-4, --bots N, --seed N, --characters LIST, --verbose
          --score            the points a bot makes in a match, on every level or with --skill 0-4; --map NAME, --bots N, --seeds N (matches per map),
                             --versus L (every other bot on level L), --try "Setting=value,..." (every other bot plays with these settings)
          --humans           nobody becomes a creature
          --focus NAME       every other pair plays this character and only they are counted, the others are random
          --no-pause         do not wait for a key before closing
        """);
}
