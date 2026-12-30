namespace ReVerse.Bots;

public static class BotCatalog
{
    public const int MaxBots = 20;

    public static IReadOnlyList<BotCharacter> Characters { get; } = [.. Survivor.All.Select(s => s.Public)];

    public static IReadOnlyList<BotSkill> Skills { get; } = Enum.GetValues<BotSkill>();
}

public sealed record BotCharacter(string Id, string Name, bool Tested);

public enum BotSkill { Easy, Normal, Hard, Expert, Nightmare }

public enum BotState
{
    Queued,
    Joining,
    Searching,
    Lobby,
    Loading,
    Match,
    Left,
    Failed
}

public enum BotProblem
{
    None,
    HostLeft,
    WrongPasscode,
    LobbyFull,
    NoPublicBots,
    Refused,
    ServerUnreachable,
    WrongApiKey,
    HostNotReady,
    NotAccepted,
    ConnectionLost,
    Unexpected
}

public sealed record BotStatus(BotState State, BotCharacter Character, BotCharacter NextCharacter, BotProblem Problem = BotProblem.None, string? Detail = null)
{
    public bool Active => State is not (BotState.Left or BotState.Failed);
    public bool InMatch => State is BotState.Loading or BotState.Match;
}
