namespace ReVerse.Bots;

internal sealed class Actor
{
    public required int Slot { get; init; }
    public required long Generation { get; init; }
    public required string Prefab { get; init; }
    public uint ObjectId { get; init; }
    public float Heading { get; set; }
    public uint Shell { get; set; }
    public bool Creature => Prefab.Contains("/BOW/");
    public Vec3 Position { get; set; }
    public Vec3 Velocity { get; set; }
    public Vec3 Base { get; set; }
    public long MovedAt { get; set; }
    public long SpawnedAt { get; init; }
    public long ProtectedUntil { get; set; }
    public bool Protected(long now) => now < ProtectedUntil;
    public static int SpawnProtection(bool creature, int level) => creature && level > 0 ? 4000 + Math.Min(level, 3) * 1000 : 3000;
    public bool Alive { get; set; } = true;
    public int Taken { get; set; }
    public int Tougher { get; init; }
    public int MaxHealth => Usual * (100 + Tougher) / 100;
    private int Usual => Creature ? Form.Of(Prefab).Health
        : new[] { "Leon", "Claire", "Umber", "Lobo" }.Any(n => Prefab.Contains(n, StringComparison.OrdinalIgnoreCase)) ? 600
        : new[] { "Hunk", "Howl" }.Any(n => Prefab.Contains(n, StringComparison.OrdinalIgnoreCase)) ? 550 : 500;
}

internal sealed class Mine(int slot, Vec3 place)
{
    public const float Blast = 4;
    public const int Most = 2;
    public int Slot { get; } = slot;
    public Vec3 Place { get; } = place;

    public static Vec3 Laid(Vec3 position, Vec3 velocity, float heading) =>
        position + velocity * 0.2f + Vec3.Along(heading - MathF.PI / 2) * 0.44f + new Vec3(0, 0.06f, 0);
}

internal interface IWorld
{
    IEnumerable<Actor> Actors { get; }
    Actor? Own { get; }
    int OwnSlot { get; }
    bool Fighting { get; }
    bool Ended { get; }

    IReadOnlyDictionary<int, int> Items { get; }
    const int FakeVirus = 6;

    IReadOnlyList<Mine> Mines { get; }

    event Action<Actor>? Spawned;
    event Action<int, int, int>? Hit;
    event Action<Item>? Received;
    event Action<int>? Armed;
    event Action<Item>? Refused;
    event Action<int>? Health;
    event Action<bool, bool, int>? Magazine;
    event Action<int>? Reserve;
    event Action<Vec3, bool>? Staggered;
    event Action? MatchOver;
}

internal enum Item { None, Virus, Herb, Ammo, SuperWeapon }
