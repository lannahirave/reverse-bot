namespace ReVerse.Bots;

internal sealed class Actor
{
    public required int Slot { get; init; }
    public required long Generation { get; init; }
    public required string Prefab { get; init; }
    public uint ObjectId { get; init; }
    public float Heading { get; init; }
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
    public int MaxHealth => Creature ? Form.Of(Prefab).Health
        : new[] { "Leon", "Claire", "Umber", "Lobo" }.Any(n => Prefab.Contains(n, StringComparison.OrdinalIgnoreCase)) ? 600
        : new[] { "Hunk", "Howl" }.Any(n => Prefab.Contains(n, StringComparison.OrdinalIgnoreCase)) ? 550 : 500;
}

internal interface IWorld
{
    IEnumerable<Actor> Actors { get; }
    Actor? Own { get; }
    int OwnSlot { get; }
    bool Fighting { get; }
    bool Ended { get; }

    IReadOnlyDictionary<int, int> Items { get; }

    event Action<Actor>? Spawned;
    event Action<int, int, int>? Hit;
    event Action<Item>? Received;
    event Action<Item>? Refused;
    event Action<int>? Health;
    event Action<bool, bool, int>? Magazine;
    event Action<int>? Reserve;
    event Action<Vec3, bool>? Staggered;
    event Action? MatchOver;
}

internal enum Item { None, Virus, Herb, Ammo, SuperWeapon }
