namespace ReVerse.Bots;

internal sealed class Actor
{
    public required int Slot { get; init; }
    public required long Generation { get; init; }
    public required string Prefab { get; init; }
    public uint ObjectId { get; init; }
    public float Heading { get; set; }
    public uint Shell { get; set; }
    public bool Creature => creature ??= Prefab.Contains("/BOW/");
    private bool? creature;
    private int usual;
    public Vec3 Position { get; set; }
    public Vec3 Velocity { get; set; }

    public const int Behind = 130;
    private readonly (long At, Vec3 Place)[] track = new (long, Vec3)[8];
    private int tracked;

    public void Moved(Vec3 place, long now)
    {
        if (tracked == 0 || now - MovedAt > 150) track[tracked++ % track.Length] = (Math.Max(MovedAt, now - 100), Position);
        track[tracked++ % track.Length] = (now, place);
        (Position, MovedAt) = (place, now);
    }

    public Vec3 Seen(long now)
    {
        var at = now - Behind;
        for (var i = tracked - 1; i >= Math.Max(0, tracked - track.Length); i--)
        {
            var (since, place) = track[i % track.Length];
            if (since > at) continue;
            if (i == tracked - 1) return place;
            var (until, next) = track[(i + 1) % track.Length];
            return until <= since ? next : place + (next - place) * ((at - since) / (float)(until - since));
        }
        return tracked == 0 ? Position : track[Math.Max(0, tracked - track.Length) % track.Length].Place;
    }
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
    public int Lasting { get; init; }
    public int Keeping { get; init; }
    public float Limit(long now) => !Creature ? 1 : Math.Clamp(1 - (now - SpawnedAt - Prepare) / (Lasting switch { <= 0 => 40000f, 1 => 43000f, 2 => 45000f, _ => 47000f }),
        Form.Of(Prefab).Floor * (Keeping switch { <= 0 => 1, 1 => 1.5f, 2 => 1.75f, _ => 2 }), 1);
    private const int Prepare = 1500;
    public void Fade(long now) { if (Creature) Taken = Math.Max(Taken, MaxHealth - (int)MathF.Ceiling(MaxHealth * Limit(now))); }
    private int Usual => usual != 0 ? usual : usual = Creature ? Form.Of(Prefab).Health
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
    long EndsAt { get; }

    IReadOnlyDictionary<int, int> Items { get; }
    const int FakeVirus = 6;

    Scoreboard Board { get; }

    IReadOnlyList<Mine> Mines { get; }

    event Action<Actor>? Spawned;
    event Action<int, int, int>? Hit;
    event Action<Item>? Received;
    event Action<int>? Armed;
    event Action<Item>? Refused;
    event Action<int>? Health;
    event Action<bool, bool, int>? Magazine;
    event Action<int>? Reserve;
    event Action<Vec3, int>? Staggered;
    event Action<Stun>? Struck;
    event Action? Executing;
    event Action? MatchOver;
}

internal enum Item { None, Virus, Herb, Ammo, SuperWeapon }
