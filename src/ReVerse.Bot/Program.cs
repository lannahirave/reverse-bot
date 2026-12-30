using System.Text.Json;

namespace ReVerse.Bots;

internal static class Program
{
    private sealed record Settings(string Server = "http://127.0.0.1:6080", int Bots = 1, int Skill = 1);

    private static string SettingsFile => Path.Combine(AppContext.BaseDirectory, "bot-settings.json");

    private static int Main(string[] args)
    {
        var noPause = args.Contains("--no-pause") || Console.IsInputRedirected || Console.IsOutputRedirected;
        var code = 1;
        try { code = Run(args).GetAwaiter().GetResult(); }
        catch (Exception error) { Console.Error.WriteLine("Unexpected error: " + error); }
        if (!noPause)
        {
            if (reading is { IsCompleted: false } open)
            {
                Console.WriteLine("Press Enter to close...");
                try { open.Wait(); } catch (AggregateException) { }
            }
            else
            {
                Console.WriteLine("Press any key to close...");
                Console.ReadKey(true);
            }
        }
        return code;
    }

    private static void Print(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}");

    private static async Task<int> Run(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        int Number(string name, int standard) => Value(name) is { } text ? int.Parse(text) : standard;
        if (args.Contains("--help") || args.Contains("-h")) { Help(); return 2; }
        if (args.Contains("--serve")) return await Serve.Run();

        var interactive = Value("--keyword") is null && !args.Contains("--public") && !Console.IsInputRedirected;
        var last = interactive ? Load() : new Settings();
        var settings = new Settings(Value("--server") ?? last.Server, Math.Clamp(Number("--bots", last.Bots), 1, BotCatalog.MaxBots), Number("--skill", last.Skill));
        var apiKey = Value("--api-key") ?? "";
        var characters = Survivor.Parse(Value("--characters"));
        var duration = Value("--duration") is { } seconds ? TimeSpan.FromSeconds(int.Parse(seconds)) : (TimeSpan?)null;

        if (!interactive && Value("--keyword") is null && !args.Contains("--public"))
        {
            Console.Error.WriteLine("--keyword or --public is required when input is redirected.");
            return 2;
        }
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        if (duration is { } limit) stop.CancelAfter(limit);
        Task<BotProblem> Stay(string? keyword) => InLobby(new BotLobbyOptions
        {
            Server = new Uri(settings.Server), ApiKey = apiKey, Passcode = keyword, Identity = Value("--identity"),
            Log = (bot, text) => Print($"[{bot}] {text}")
        }, settings, characters, stop.Token);

        if (!interactive) return await Stay(Value("--keyword")) is BotProblem.None or BotProblem.HostLeft ? 0 : 1;

        async Task<string> Ask(string question, string standard)
        {
            Console.Write($"{question} [{(standard.Length == 0 ? "none" : standard)}]: ");
            return await ReadLine(stop.Token) is { Length: > 0 } answer ? answer : standard;
        }
        async Task AskServer()
        {
            while (!stop.IsCancellationRequested)
            {
                var server = await Ask("Server address", settings.Server);
                if (Uri.TryCreate(server.Contains("://") ? server : server.Contains(':') ? $"http://{server}" : $"http://{server}:6080",
                        UriKind.Absolute, out var address)) { settings = settings with { Server = address.ToString().TrimEnd('/') }; break; }
                Console.WriteLine("That is not an address. Example: http://10.0.0.5:6080");
            }
            apiKey = await Ask("Server API key", apiKey);
            Save(settings);
        }
        await AskServer();
        settings = settings with
        {
            Bots = int.TryParse(await Ask($"How many bots (1-{BotCatalog.MaxBots})", settings.Bots.ToString()), out var bots) ? Math.Clamp(bots, 1, BotCatalog.MaxBots) : 1,
            Skill = int.TryParse(await Ask("Skill: " + string.Join(", ", BotCatalog.Skills.Select(s => $"{(int)s} {s.ToString().ToLowerInvariant()}")), settings.Skill.ToString()), out var skill) ? Math.Clamp(skill, 0, BotCatalog.Skills.Count - 1) : 1
        };
        Save(settings);
        while (true)
        {
            Console.Write("Lobby passcode, or \"public\" for public matches: ");
            var keyword = await ReadLine(stop.Token);
            if (keyword is null || stop.IsCancellationRequested) return 0;
            if (keyword.Length == 0) continue;
            var problem = await Stay(keyword.Equals("public", StringComparison.OrdinalIgnoreCase) ? null : keyword);
            if (stop.IsCancellationRequested) return 0;
            if (problem is BotProblem.ServerUnreachable or BotProblem.WrongApiKey) await AskServer();
            else Console.WriteLine("No bots left. For another lobby type its passcode (or \"public\"), or close this window.");
        }
    }

    private static async Task<BotProblem> InLobby(BotLobbyOptions options, Settings settings, Survivor[] characters, CancellationToken stop)
    {
        var lobby = new BotLobby(options);
        lobby.Changed += bot => Print($"[{bot.Number}] {Describe(bot.Status)}");
        void Add(int count)
        {
            for (var i = 0; i < count; i++)
                if (lobby.Add(1, characters[Random.Shared.Next(characters.Length)].Public.Id, (BotSkill)settings.Skill).Count == 0) { Console.WriteLine($"{BotCatalog.MaxBots} bots is the most."); break; }
        }
        Add(settings.Bots);
        var commands = !Console.IsInputRedirected;
        if (commands) Console.WriteLine($"Commands: \"2 Ada\" gives bot 2 another character, \"add 2\", \"remove 2\", \"list\", \"quit\" takes them all out.\nCharacters: {Names()}");
        while (true)
        {
            var all = Task.WhenAll(lobby.Bots.Select(b => b.Finished));
            var line = commands ? ReadLine(stop) : null;
            var canceled = Task.Delay(Timeout.Infinite, stop);
            await (line is null ? Task.WhenAny(all, canceled) : Task.WhenAny(all, canceled, line));
            if (all.IsCompleted || stop.IsCancellationRequested) break;
            var words = (await line!)?.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (words is null || words is ["quit", ..]) break;
            Bot? Which(string text) => int.TryParse(text, out var number) ? lobby.Bots.FirstOrDefault(b => b.Number == number) : null;
            switch (words)
            {
                case []: break;
                case ["list"]: foreach (var bot in lobby.Bots) Console.WriteLine($"{bot.Number,3}  {Describe(bot.Status)}"); break;
                case ["add"]: Add(1); break;
                case ["add", var text] when int.TryParse(text, out var count): Add(count); break;
                case ["remove", var text] when Which(text) is { } bot: await bot.LeaveAsync(); break;
                case [var text, var name] when Which(text) is { } bot:
                    if (BotCatalog.Characters.FirstOrDefault(c => c.Id == name.Replace(" ", "").ToLowerInvariant()) is not { } character) Console.WriteLine("Characters: " + Names());
                    else
                    {
                        bot.SetCharacter(character.Id);
                        if (bot.Status.InMatch) Console.WriteLine($"Bot {bot.Number} plays {character.Name} from the next match on.");
                    }
                    break;
                default: Console.WriteLine("Not understood. Examples: 2 Ada, add 2, remove 2, list, quit"); break;
            }
        }
        var problem = lobby.Bots.Select(b => b.Status).FirstOrDefault(s => s.State == BotState.Failed)?.Problem ?? BotProblem.None;
        await lobby.DisposeAsync();
        return problem;
    }

    private static string Names() => string.Join(", ", BotCatalog.Characters.Select(c => c.Tested ? c.Name : c.Name + " (untested)"));

    private static string Describe(BotStatus status) => $"{status.State switch
    {
        BotState.Queued => "waiting for its turn to join", BotState.Joining => "joining", BotState.Searching => "waiting in the queue for a public match", BotState.Lobby => "in the lobby", BotState.Loading => "loading the match",
        BotState.Match => "in the match", BotState.Left => status.Problem == BotProblem.HostLeft ? "left, the host is gone" : "left", _ => $"failed ({status.Problem})"
    }}, {status.Character.Name}{(status.NextCharacter != status.Character ? $", then {status.NextCharacter.Name}" : "")}";

    private static Task<string?>? reading;

    private static async Task<string?> ReadLine(CancellationToken stop)
    {
        var line = reading ??= Task.Run(Console.ReadLine);
        try { await line.WaitAsync(stop); }
        catch (OperationCanceledException) { return null; }
        if (reading == line) reading = null;
        return (await line)?.Trim();
    }

    private static Settings Load()
    {
        try
        {
            if (File.Exists(SettingsFile) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) is { } saved
                && Uri.TryCreate(saved.Server, UriKind.Absolute, out _))
                return saved with { Skill = Math.Clamp(saved.Skill, 0, BotCatalog.Skills.Count - 1) };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new Settings();
    }

    private static void Save(Settings settings)
    {
        try { File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.WriteLine("Could not remember the settings: " + error.Message); }
    }

    private static void Help() => Console.WriteLine($"""
        ReVerse.Bot - bots for RE:Verse lobbies and public matches

          --keyword CODE     passcode of the private lobby (asked for when omitted)
          --public           public matches instead of a passcode lobby: fill the places people leave free
          --server URL       address of the server (default http://127.0.0.1:6080; the questions suggest the last one used)
          --bots N           how many bots join, 1-{BotCatalog.MaxBots} (default 1). The game's lobby holds 6 players.
          --skill 0-4        easy, normal, hard, expert, nightmare (default 1)
          --characters LIST  survivors to pick from at random: names (Jill,Chris), "tested" (default: the ones the
                             bots are tested with) or "all"
          --api-key KEY      API key, when the server has one
          --identity TEXT    names the bots' accounts (default: made once for this Windows user)
          --duration S       leave after S seconds (default: until Ctrl+C)
          --no-pause         do not wait for a key before closing
          --serve            for another program: JSON commands on standard input, events on standard output (README.md)
        """);
}
