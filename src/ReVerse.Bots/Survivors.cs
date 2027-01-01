namespace ReVerse.Bots;

internal sealed record Gun(string Name, int Type, int Index, int Magazine, bool Automatic, int Interval = 420, float Ideal = 9, float Far = 18, int Load = 2600, int Rapid = 0, bool Flies = false,
    int Most = 120, int Box = 40, long Ammunition = 0x1000002);

internal sealed record Heavy(string Name, int Type, int Item, int Index, float Speed, Gun Gun, int Shell = 0, float Drop = 0, float Blast = 0)
{
    private static Gun One(string name, int type, int index, float ideal, float far) => new(name, type, index, 1, false, 5000, ideal, far);
    private static Heavy Launcher(string name, int type, int item, int index, float speed) => new(name, type, item, index, speed, One(name, type, index, 9, 13), Drop: 1.75f, Blast: 3);
    private static readonly Heavy[] All =
    [
        new("rocket launcher", 0x7000, 22, 45, 20, One("rocket launcher", 0x7000, 45, 10, 18), Blast: 4),
        Launcher("grenade launcher", 0x7200, 23, 47, 20), Launcher("acid launcher", 0x7201, 24, 48, 20),
        Launcher("MGL", 0x7300, 26, 50, 25), Launcher("MGL with acid", 0x7301, 27, 51, 25),
        new("SparkShot", 0x7400, 30, 54, 0, One("SparkShot", 0x7400, 54, 7, 14), 10)
    ];
    public static Heavy? OfType(int type) => All.FirstOrDefault(h => h.Type == type);
    public static Heavy? OfItem(int item) => All.FirstOrDefault(h => h.Item == item);
    public float Flight(float distance) => Speed == 0 ? 0 : distance / Speed;
}

internal enum Coin
{
    Health = 1, Stamina = 2,
    DualWieldRecharge = 24, AutoHeal = 29, FirstAidShield = 32,
    HiddenBladeRecharge = 38, HiddenBladeDamage = 39, StealthRecharge = 43,
    ToughRecharge = 60, ToughTime = 61, FlashRecharge = 79, SonicChaos = 104, SmellRecharge = 106, SmellSpeed = 108, BloodLust = 125,
    QuickdrawDamage = 140, QuickdrawRate = 141, QuickdrawMagazine = 142,
    RifleDamage = 170, RifleRate = 171, RifleCritical = 175,
    AkmDamage = 182, AkmRate = 183,
    GlockDamage = 188, GlockRate = 189, GlockCritical = 193,
    PkmDamage = 194, PkmRate = 195,
    M110Damage = 206, M110Rate = 207, M110Critical = 211,
    CrossbowDamage = 218, CrossbowReload = 219, CrossbowCritical = 221,
    CreatureHealth = 223, CreatureDamage = 224, CreatureArmor = 225, CreatureTime = 226, CreatureShield = 229, CreatureEnergy = 230, CreatureMinimum = 234
}

internal enum SkillKind
{
    Melee,
    Charge,
    Armor,
    Heal,
    Mine,
    Trap,
    Flash,
    Decoy,
    Deploy,
    Drone,
    Sense,
    Dart,
    Dual,
    Cloak,
    Stance,
    Hook,
}

internal sealed record SurvivorSkill(string Name, SkillKind Kind, int Cooldown, int Motion, int Busy, (int Ms, int Bits)[] Word,
    int Damage = 0, float Keep = 0, int Lasts = 0, int Shell = 0, float Pace = 99, Coin Faster = 0)
{
    public const int Standing = 4, Jogging = 5;
    public int Version(bool jogging) => Motion != 1 ? 0 : Kind switch
    {
        SkillKind.Hook => Standing,
        SkillKind.Melee => Name == "Backflip" ? 0 : Standing,
        SkillKind.Mine or SkillKind.Deploy => jogging ? Jogging : Standing,
        _ => 0
    };
    public bool Aimed => Kind is SkillKind.Decoy or SkillKind.Hook or SkillKind.Trap or SkillKind.Flash or SkillKind.Mine;
}

internal sealed record Survivor(string Name, int Type, string[] Prefab, int Health, int Stamina, int Charge, Gun Sidearm, Gun Primary,
    int Reserve, SurvivorSkill First, SurvivorSkill Second, object?[] Selection,
    (Coin Kind, int Level)[] Coins)
{
    public int FullHealth => Health * (100 + Percent(Coin.Health)) / 100;

    public bool DodgeLoads => Name == "Claire";

    public long HealGuard => Coins.FirstOrDefault(c => c.Kind == Coin.FirstAidShield).Level is > 0 and var level ? 1500 + 500 * level : 0;

    public long ToughTime => 4500 + (Coins.FirstOrDefault(c => c.Kind == Coin.ToughTime).Level is > 0 and var level ? 500 + 500 * level : 0);

    public long Recharge(int slot) => slot == 0 ? Recharge(First) : Recharge(Second);
    private long Recharge(SurvivorSkill skill) => skill.Cooldown * 10L * (100 - Percent(skill.Faster));

    public static int HealthBonus(bool creature, int level) => (creature, level) switch { (_, <= 0) => 0, (true, 1) => 15, (true, 2) => 23, (true, _) => 30, (false, 1) => 10, (false, 2) => 15, _ => 20 };

    private int Percent(Coin kind) => Coins.FirstOrDefault(c => c.Kind == kind).Level switch { 1 => 10, 2 => 15, 3 => 20, _ => 0 };

    public BotCharacter Public { get; } = new(Name.Replace(" ", "").ToLowerInvariant(), Name, true);

    private static readonly Gun VP70 = new("VP70", 256, 2, 12, false, 320), QuickDraw = new("Quickdraw Army", 512, 3, 9, false, 600, Rapid: 150),
        MUP = new("MUP", 768, 4, 16, false), USW = new("USW", 1024, 5, 16, false), Broom = new("Broom Hc", 1280, 6, 9, false),
        SamuraiEdge = new("Samurai Edge", 1536, 7, 15, false), Glock = new("Glock 17", 2048, 9, 17, false, 267, 8, Load: 950),
        M45 = new("M45A1", 2304, 10, 7, false, 500), W870 = new("W870", 20480, 25, 4, false, 985, 5, 12, Most: 16, Box: 6, Ammunition: 0x1000001), MQ11 = new("MQ11", 24576, 35, 50, true, Ideal: 7, Far: 15, Most: 150),
        M4 = new("M4", 24832, 36, 30, true), LE5 = new("LE5", 25088, 37, 32, true, Ideal: 7, Load: 2020, Most: 128), AKM = new("AKM", 25344, 38, 30, true, Load: 2020),
        Crossbow = new("Crossbow", 33024, 62, 1, false, 1000, 11, 22, 500, Flies: true, Most: 24, Box: 6, Ammunition: 0x100000a), M110 = new("M110", 33536, 64, 6, false, 384, 14, 32, 1300, Most: 24, Box: 10),
        PKM = new("PKM", 33792, 65, 100, true, Ideal: 7, Far: 22, Load: 3250, Most: 200, Box: 120);

    private static SurvivorSkill Blow(string name, int damage, int busy = 1300, Coin faster = 0) => new(name, SkillKind.Melee, 7, 1, busy, [(busy, 1)], damage, Faster: faster);

    public static readonly Survivor[] All =
    [
        new("Leon", 1, ["Leon"], 600, 3, 8000, VP70, W870, 4,
            Blow("Kick", 450, 850), new("Dual Wield", SkillKind.Dual, 12, 0, 0, [], Faster: Coin.DualWieldRecharge),
            [1, 0, 0, new object?[] { 0, 1, 0, 0, 3, 2 }, new object?[] { 2, 37 }, new object?[] { 256, 20480 }, 65534, 65534],
            [(Coin.DualWieldRecharge, 2), (Coin.Health, 3), (Coin.AutoHeal, 2), (Coin.Stamina, 3), (Coin.CreatureHealth, 3), (Coin.CreatureDamage, 3), (Coin.CreatureMinimum, 3)]),
        new("Claire", 2, ["Claire"], 600, 2, 7000, QuickDraw, MQ11, 60,
            new("ETrap", SkillKind.Trap, 12, 2, 1120, [(1120, 1)], Shell: 5, Pace: 0.2f), new("First Aid", SkillKind.Heal, 10, 2, 1000, [(600, 1), (400, 3)]),
            [2, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 72, 3 }, new object?[] { 512, 24576 }, 256, 65534],
            [(Coin.QuickdrawRate, 1), (Coin.QuickdrawDamage, 3), (Coin.FirstAidShield, 2), (Coin.QuickdrawMagazine, 3), (Coin.CreatureHealth, 3), (Coin.CreatureShield, 3), (Coin.CreatureEnergy, 3)]),
        new("HUNK", 3, ["Hunk"], 550, 3, 5000, MUP, LE5, 40,
            Blow("Hidden Blade", 400, 1350, Coin.HiddenBladeRecharge), new("Stealth", SkillKind.Cloak, 14, 0, 0, [(10000, 1)], Lasts: 10, Faster: Coin.StealthRecharge),
            [3, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 0, 0 }, new object?[] { 768, 25088 }, 65534, 65534],
            [(Coin.Health, 3), (Coin.HiddenBladeDamage, 2), (Coin.HiddenBladeRecharge, 2), (Coin.StealthRecharge, 2), (Coin.CreatureHealth, 3), (Coin.CreatureDamage, 3), (Coin.CreatureMinimum, 3)]),
        new("Jill", 4, ["Jill"], 500, 2, 5000, SamuraiEdge, M4, 38,
            Blow("Hot Dogger", 200), new("Landmine", SkillKind.Mine, 5, 1, 700, [(700, 1)], Shell: 3),
            [4, 3, 2, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 59, 70 }, new object?[] { 1536, 24832 }, 4611, 256],
            [(Coin.RifleRate, 1), (Coin.RifleDamage, 3), (Coin.Health, 3), (Coin.RifleCritical, 3), (Coin.CreatureHealth, 3), (Coin.CreatureEnergy, 3), (Coin.CreatureTime, 3)]),
        new("Chris", 7, ["Chris"], 500, 3, 8000, USW, AKM, 38,
            Blow("Charge Fist", 400), new("Tough", SkillKind.Armor, 10, 1, 1200, [], Faster: Coin.ToughRecharge),
            [7, 0, 0, new object?[] { 1, 1, 0, 2, 4, 2 }, new object?[] { 0, 21 }, new object?[] { 1024, 25344 }, 65534, 65534],
            [(Coin.ToughTime, 3), (Coin.ToughRecharge, 3), (Coin.AkmDamage, 3), (Coin.Health, 3), (Coin.CreatureHealth, 3), (Coin.CreatureArmor, 3), (Coin.CreatureEnergy, 3)]),
        new("Ada", 6, ["Ada"], 500, 3, 5000, Broom, Crossbow, 12,
            Blow("Backflip", 450, 670), new("Pipe Bomb Arrow", SkillKind.Hook, 12, 1, 1633, [(1633, 1)], Pace: 0.4f),
            [6, 0, 0, new object?[] { 0, 0, 0, 0, 0, 1 }, new object?[] { 0, 3 }, new object?[] { 1280, 33024 }, 3, 65534],
            [(Coin.CrossbowReload, 3), (Coin.CrossbowDamage, 3), (Coin.CrossbowCritical, 3), (Coin.Health, 3), (Coin.CreatureHealth, 3), (Coin.CreatureShield, 3), (Coin.CreatureDamage, 3)]),
        new("Umber Eyes", 8, ["Umber"], 600, 3, 9000, M45, M110, 12,
            new("Flash Grenade", SkillKind.Flash, 7, 2, 1100, [(440, 1), (660, 3)], Pace: 1, Faster: Coin.FlashRecharge),
            new("Night Vision", SkillKind.Sense, 5, 2, 700, [(700, 1), (10000, 3)], Lasts: 10),
            [8, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 5, 3 }, new object?[] { 2304, 33536 }, 65534, 65534],
            [(Coin.M110Damage, 3), (Coin.M110Critical, 3), (Coin.FlashRecharge, 3), (Coin.M110Rate, 1), (Coin.CreatureHealth, 3), (Coin.CreatureArmor, 3), (Coin.CreatureShield, 3)]),
        new("Canine", 9, ["Canine"], 500, 1, 2000, Glock, AKM, 38,
            new("Turret", SkillKind.Deploy, 10, 1, 700, [(700, 1)], Keep: 10, Lasts: 25, Shell: 4),
            new("Smell Search", SkillKind.Sense, 12, 2, 940, [(940, 1), (12000, 3)], Lasts: 12, Faster: Coin.SmellRecharge),
            [9, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 3, 5 }, new object?[] { 2048, 25344 }, 65534, 65534],
            [(Coin.SmellRecharge, 3), (Coin.SmellSpeed, 3), (Coin.AkmDamage, 3), (Coin.AkmRate, 1), (Coin.CreatureHealth, 3), (Coin.CreatureShield, 3), (Coin.CreatureDamage, 3)]),
        new("Lobo", 10, ["Lobo"], 600, 2, 8000, Glock, PKM, 60,
            new("Attack Stance", SkillKind.Stance, 15, 0, 0, [(15000, 1)], Lasts: 15), new("Charge", SkillKind.Charge, 7, 1, 2600, [(2600, 1)], 200),
            [10, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 5, 72 }, new object?[] { 2048, 33792 }, 65534, 65534],
            [(Coin.Health, 3), (Coin.PkmDamage, 3), (Coin.PkmRate, 1), (Coin.BloodLust, 3), (Coin.CreatureHealth, 3), (Coin.CreatureDamage, 3), (Coin.CreatureShield, 3)]),
        new("Night Howl", 11, ["NightH", "Howl"], 550, 2, 7000, Glock, AKM, 38,
            new("Sonic Jam", SkillKind.Deploy, 10, 1, 700, [(700, 1)], Keep: 5, Lasts: 15, Shell: 6),
            new("Drone", SkillKind.Drone, 12, 2, 1320, [(820, 1), (500, 3), (int.MaxValue, 2)], Shell: 7),
            [11, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 3, 1 }, new object?[] { 2048, 25344 }, 65534, 65534],
            [(Coin.Health, 3), (Coin.SonicChaos, 1), (Coin.GlockDamage, 3), (Coin.GlockRate, 1), (Coin.CreatureHealth, 3), (Coin.CreatureDamage, 3), (Coin.CreatureShield, 3)]),
        new("Tundra", 12, ["Tundra"], 500, 3, 6000, Glock, AKM, 38,
            new("Killer Bee", SkillKind.Dart, 7, 2, 0, []), new("Fake Virus", SkillKind.Decoy, 5, 2, 1000, [(890, 1), (110, 5), (200, 4)]),
            [12, 0, 0, new object?[] { 1, 1, 1, 1, 4, 1 }, new object?[] { 2, 4 }, new object?[] { 2048, 25344 }, 65534, 65534],
            [(Coin.GlockCritical, 3), (Coin.GlockRate, 1), (Coin.GlockDamage, 3), (Coin.Health, 3), (Coin.CreatureHealth, 3), (Coin.CreatureEnergy, 3), (Coin.CreatureShield, 3)]),
    ];

    public static Survivor Jill => All.First(s => s.Name == "Jill");

    public static Survivor Of(string prefab) =>
        All.FirstOrDefault(s => s.Prefab.Any(p => prefab.Contains(p, StringComparison.OrdinalIgnoreCase))) ?? Jill;

    public static Survivor Pick(string? id) => id is null ? All[Random.Shared.Next(All.Length)] : ById(id);

    public static Survivor ById(string id) => All.FirstOrDefault(s => s.Public.Id == id)
        ?? throw new ArgumentException($"The bots know no character \"{id}\". See BotCatalog.Characters.");

    public static Survivor[] Parse(string? list) => list?.Trim().ToLowerInvariant() switch
    {
        null or "" or "recorded" or "all" => All,
        var names => names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(n => All.FirstOrDefault(s => s.Name.Replace(" ", "").Equals(n.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)))
            .OfType<Survivor>().Distinct().DefaultIfEmpty(Jill).ToArray()
    };

    public static Trigger Bit(int slot, SurvivorSkill skill) => (slot, skill.Motion) switch
    {
        (0, 1) => Trigger.Skill1, (1, 1) => Trigger.Skill2, (0, 2) => Trigger.Skill1Upper, (1, 2) => Trigger.Skill2Upper, _ => Trigger.None
    };
}
