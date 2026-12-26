using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace ReVerse.Bots;

internal sealed class Serve
{
    private const int Protocol = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly object BotsChanged = new();
    private readonly Channel<object> events = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly SemaphoreSlim membership = new(1);
    private BotLobby? lobby;
    private string? passcode;

    private sealed record Command(int Id, [property: System.Text.Json.Serialization.JsonPropertyName("command")] string? Name, string? Server, string? ApiKey, string? Passcode,
        int Count, string? Skill, string[]? Characters, int Number, string? Character, bool Public);

    public static async Task<int> Run()
    {
        var utf8 = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        Console.SetOut(Console.Error);
        return await new Serve().Run(input, output);
    }

    private async Task<int> Run(TextReader input, TextWriter output)
    {
        Send(new
        {
            type = "hello", protocol = Protocol, publicMatches = true, maxBots = BotCatalog.MaxBots,
            characters = BotCatalog.Characters, skills = BotCatalog.Skills.Select(s => s.ToString())
        });
        var writing = Write(output);
        while (await ReadLine(input) is { } line)
        {
            Command? command;
            try { command = JsonSerializer.Deserialize<Command>(line, Json); }
            catch (JsonException error) { Send(new { type = "done", id = 0, error = "Not understood: " + error.Message }); continue; }
            if (command is not null) _ = Execute(command);
        }
        await RemoveAll();
        events.Writer.TryComplete();
        await writing;
        return 0;
    }

    private static async Task<string?> ReadLine(TextReader input)
    {
        try { return await input.ReadLineAsync(); }
        catch (IOException) { return null; }
    }

    private async Task Execute(Command command)
    {
        string? problem = null;
        try
        {
            switch (command.Name)
            {
                case "add": await Add(command); break;
                case "setCharacter": Find(command.Number)?.SetCharacter(command.Character); break;
                case "remove": if (Find(command.Number) is { } bot) await bot.LeaveAsync(); break;
                case "removeAll": await RemoveAll(); break;
                default: problem = $"Unknown command \"{command.Name}\"."; break;
            }
        }
        catch (Exception error) { problem = error.Message; }
        Send(BotsChanged);
        Send(new { type = "done", id = command.Id, error = problem });
    }

    private async Task Add(Command command)
    {
        await membership.WaitAsync();
        try
        {
            var wanted = command.Public ? null : command.Passcode ?? "";
            if (lobby is null || lobby.Bots.All(b => !b.Status.Active))
            {
                if (lobby is { } old) await old.DisposeAsync();
                passcode = wanted;
                lobby = new BotLobby(new() { Server = new Uri(command.Server ?? ""), ApiKey = command.ApiKey ?? "", Passcode = wanted });
                lobby.Changed += _ => Send(BotsChanged);
            }
            else if (!string.Equals(passcode, wanted, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(passcode is null ? "The bots are in public matches." : "The bots are in another lobby.");
            var skill = Enum.TryParse<BotSkill>(command.Skill, ignoreCase: true, out var known) ? known : BotSkill.Normal;
            for (var i = 0; i < Math.Min(command.Count, BotCatalog.MaxBots); i++)
                lobby.Add(1, command.Characters is { Length: > 0 } from ? from[Random.Shared.Next(from.Length)] : null, skill);
        }
        finally { membership.Release(); }
    }

    private async Task RemoveAll()
    {
        await membership.WaitAsync();
        try { if (lobby is { } old) await old.DisposeAsync(); }
        finally { membership.Release(); }
    }

    private Bot? Find(int number) => lobby?.Bots.FirstOrDefault(b => b.Number == number);

    private void Send(object message) => events.Writer.TryWrite(message);

    private async Task Write(TextWriter output)
    {
        try
        {
            await foreach (var message in events.Reader.ReadAllAsync())
                await output.WriteLineAsync(JsonSerializer.Serialize(ReferenceEquals(message, BotsChanged) ? Snapshot() : message, Json));
        }
        catch (IOException) { }
    }

    private object Snapshot() => new
    {
        type = "bots",
        bots = (lobby?.Bots ?? []).Select(b =>
        {
            var status = b.Status;
            return new
            {
                number = b.Number, skill = b.Skill.ToString(), character = status.Character.Id, nextCharacter = status.NextCharacter.Id,
                state = status.State.ToString(), problem = status.Problem.ToString(), detail = status.Detail
            };
        })
    };
}
