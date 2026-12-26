namespace ReVerse.Bots;

internal sealed record Gun(string Name, int Type, int Index, int Magazine, bool Automatic, int Interval = 420, float Ideal = 9, float Far = 18);

internal enum SkillKind
{
    Melee,
    Charge,
    Armor,
    Heal,
    Mine,
    Trap,
    Decoy,
    Deploy,
    Sense,
    Dart,
    Dual,
}

internal sealed record SurvivorSkill(string Name, SkillKind Kind, int Cooldown, int Motion, int Damage = 0, float Keep = 0, int Lasts = 0);

internal sealed record Survivor(string Name, int Type, string[] Prefab, int Health, int Stamina, int Charge, Gun Sidearm, Gun Primary,
    int Reserve, SurvivorSkill First, SurvivorSkill Second, object?[]? Selection = null)
{
    public BotCharacter Public { get; } = new(Name.Replace(" ", "").ToLowerInvariant(), Name, Selection is not null);

    private static readonly Gun VP70 = new("VP70", 256, 2, 12, false, 320), QuickDraw = new("Quickdraw Army", 512, 3, 6, false, 600),
        MUP = new("MUP", 768, 4, 16, false), USW = new("USW", 1024, 5, 16, false), Broom = new("Broom Hc", 1280, 6, 9, false),
        SamuraiEdge = new("Samurai Edge", 1536, 7, 15, false), Glock = new("Glock 17", 2048, 9, 17, false),
        M45 = new("M45A1", 2304, 10, 7, false, 500), W870 = new("W870", 20480, 25, 4, false, 985, 5, 12), MQ11 = new("MQ11", 24576, 35, 50, true, Ideal: 7, Far: 15),
        M4 = new("M4", 24832, 36, 30, true), LE5 = new("LE5", 25088, 37, 32, true, Ideal: 7), AKM = new("AKM", 25344, 38, 30, true),
        Crossbow = new("Crossbow", 33024, 62, 1, false, 1000, 11, 22), M110 = new("M110", 33536, 64, 6, false, 600, 17, 32), PKM = new("PKM", 33792, 65, 100, true);

    public static readonly Survivor[] All =
    [
        new("Leon", 1, ["Leon"], 600, 3, 8000, VP70, W870, 8,
            new("Kick", SkillKind.Melee, 7, 1, 450), new("Dual Wield", SkillKind.Dual, 12, 0),
            [1, 0, 0, new object?[] { 0, 1, 0, 0, 3, 2 }, new object?[] { 2, 37 }, new object?[] { 256, 20480 }, 65534, 65534]),
        new("Claire", 2, ["Claire"], 600, 2, 7000, QuickDraw, MQ11, 60,
            new("ETrap", SkillKind.Trap, 12, 2), new("First Aid", SkillKind.Heal, 10, 2),
            [2, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 72, 3 }, new object?[] { 512, 24576 }, 256, 65534]),
        new("HUNK", 3, ["Hunk"], 550, 3, 5000, MUP, LE5, 40,
            new("Hidden Blade", SkillKind.Melee, 7, 1, 400), new("Stealth", SkillKind.Armor, 14, 0)),
        new("Jill", 4, ["Jill"], 500, 2, 5000, SamuraiEdge, M4, 38,
            new("Hot Dogger", SkillKind.Melee, 7, 1, 200), new("Landmine", SkillKind.Mine, 5, 1),
            [4, 3, 2, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 59, 70 }, new object?[] { 1536, 24832 }, 4611, 256]),
        new("Chris", 7, ["Chris"], 500, 3, 8000, USW, AKM, 38,
            new("Charge Fist", SkillKind.Melee, 7, 1, 400), new("Tough", SkillKind.Armor, 10, 1),
            [7, 0, 0, new object?[] { 1, 1, 0, 2, 4, 2 }, new object?[] { 0, 21 }, new object?[] { 1024, 25344 }, 65534, 65534]),
        new("Ada", 6, ["Ada"], 500, 3, 5000, Broom, Crossbow, 12,
            new("Backflip", SkillKind.Melee, 7, 1, 450), new("HookShot", SkillKind.Deploy, 12, 0),
            [6, 0, 0, new object?[] { 0, 0, 0, 0, 0, 1 }, new object?[] { 0, 3 }, new object?[] { 1280, 33024 }, 3, 65534]),
        new("Umber Eyes", 8, ["Umber"], 600, 3, 9000, M45, M110, 12,
            new("Flash Grenade", SkillKind.Trap, 7, 0), new("NVD", SkillKind.Sense, 5, 0)),
        new("Canine", 9, ["Canine"], 500, 1, 2000, Glock, AKM, 38,
            new("Turret", SkillKind.Deploy, 10, 1, Keep: 10, Lasts: 25), new("Smell Search", SkillKind.Sense, 12, 2)),
        new("Lobo", 10, ["Lobo"], 600, 2, 8000, Glock, PKM, 60,
            new("Attack Stance", SkillKind.Armor, 15, 0), new("Charge", SkillKind.Charge, 7, 1, 200)),
        new("Night Howl", 11, ["NightH", "Howl"], 550, 2, 7000, Glock, AKM, 38,
            new("Sonic Jam", SkillKind.Deploy, 10, 1, Keep: 5, Lasts: 15), new("Drone", SkillKind.Deploy, 12, 2)),
        new("Tundra", 12, ["Tundra"], 500, 3, 6000, Glock, AKM, 38,
            new("Killer Bee", SkillKind.Dart, 7, 2), new("Fake Virus", SkillKind.Decoy, 5, 2)),
    ];

    public bool Tested => Selection is not null;

    public static Survivor[] Default => [.. All.Where(s => s.Tested)];

    public static Survivor Jill => All.First(s => s.Name == "Jill");

    public static Survivor Of(string prefab) =>
        All.FirstOrDefault(s => s.Prefab.Any(p => prefab.Contains(p, StringComparison.OrdinalIgnoreCase))) ?? Jill;

    public static Survivor Pick(string? id) => id is null ? Default[Random.Shared.Next(Default.Length)] : ById(id);

    public static Survivor ById(string id) => All.FirstOrDefault(s => s.Public.Id == id)
        ?? throw new ArgumentException($"The bots know no character \"{id}\". See BotCatalog.Characters.");

    public static Survivor[] Parse(string? list) => list?.Trim().ToLowerInvariant() switch
    {
        null or "" or "tested" => Default,
        "all" => All,
        var names => names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(n => All.FirstOrDefault(s => s.Name.Replace(" ", "").Equals(n.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)))
            .OfType<Survivor>().Distinct().DefaultIfEmpty(Jill).ToArray()
    };

    public object?[] Choice => Selection ?? [Type, 0, 0, new object?[] { 0, 0, 0, 0, 0, 1 }, new object?[] { 0, 0 },
        new object?[] { Sidearm.Type, Primary.Type }, 65534, 65534];

    public static bool Usable(int slot, SurvivorSkill skill) => skill.Kind == SkillKind.Dual || Bit(slot, skill) != Trigger.None;

    public static Trigger Bit(int slot, SurvivorSkill skill) => (slot, skill.Motion) switch
    {
        (0, 1) => Trigger.Skill1, (1, 1) => Trigger.Skill2, (0, 2) => Trigger.Skill1Upper, (1, 2) => Trigger.Skill2Upper, _ => Trigger.None
    };
}
