namespace ReVerse.Bots;

internal sealed record Skill(int Reaction, float AimError, float TurnSpeed, float Burst, float View, float Hearing, float Guess,
    float Dodge, float Items, bool Spray, int Scent,
    int Scan = 100, float Snap = 14, float Swing = 70, bool Sharp = false, int Step = 16, int Quiet = 8000, bool Ruthless = false, float Points = 0, int Early = 0)
{
    private static readonly Skill[] All =
    [
        new(1200, 0.16f, 3.0f, 0.4f, 1.0f, 6, 12, 0, 8, false, 12000, Quiet: 12000), new(420, 0.050f, 4.5f, 0.7f, 1.1f, 12, 9, 0.3f, 22, false, 5000),
        new(280, 0.028f, 6.5f, 0.85f, 1.2f, 15, 7, 0.55f, 35, false, 4000), 
        new(10, 0.005f, 120f, 1f, MathF.PI * 0.75f, 28, 4, 0.9f, 60, true, 2000, Scan: 1, Snap: 100, Swing: 20000, Sharp: true, Step: 8, Points: 100),
        new(1, 0, 120f, 1f, MathF.PI, 45, 1.5f, 1f, 120, true, 500, Scan: 1, Snap: 100, Swing: 20000, Sharp: true, Step: 8, Quiet: 1500, Ruthless: true, Points: 100, Early: 2)
    ];
    public static Skill Level(int level) => All[Math.Clamp(level, 0, All.Length - 1)];
}

internal sealed class Contact(Actor actor)
{
    public Actor Actor { get; } = actor;
    public Vec3 Place { get; set; }
    public Vec3 Shown { get; set; }
    public Vec3 Velocity { get; set; }
    public bool Visible { get; set; }
    public bool Head { get; set; }
    public long SeenAt { get; set; } = -1;
    public long SightedAt { get; set; } = -100000;
    public long Since { get; set; } = -1;
    public long HurtAt { get; set; } = -100000;
    public long FightsAt { get; set; } = -100000;
    public float Blur { get; set; }
    public bool Creature => Actor.Creature;
    public int Healed { get; set; }
    public int Left => Math.Clamp(Actor.MaxHealth - Actor.Taken + Healed, 0, Actor.MaxHealth);
    public int Rest => Left > 0 ? Left : Actor.MaxHealth / 3;

    public float Sure(long now) => Visible ? 1 : Math.Clamp(1 - (now - SeenAt) / 8000f, 0, 1) * (Blur > 0 ? 0.7f : 0.9f);
}

internal sealed class Perception(IWorld world, Skill skill, Random random)
{
    public const float EyeHeight = 1.5f, ChestHeight = 1.15f, HeadHeight = 1.42f;
    private readonly Dictionary<int, Contact> contacts = [];
    private readonly Dictionary<int, long> heard = [];
    private long nextScan, lastContact, nextHunch;
    private int[] walls = [];

    public IEnumerable<Contact> Contacts => contacts.Values;
    private const int ShelfMemory = 60000;
    private const float ShelfReach = 25, ShelfView = 1;
    private readonly Dictionary<int, (int What, long At)> shelves = [];
    private long nextShelf;

    public int? Shelf(int spot, long now) => shelves.TryGetValue(spot, out var s) && now - s.At < ShelfMemory ? s.What : null;

    public void Forget() { shelves.Clear(); beganAt = -1; }

    private void Shelves(long now, Vec3 position, float look, NavMap map)
    {
        nextShelf = now + 200;
        foreach (var i in map.Shelves)
        {
            var place = map.Items[i].Position;
            var line = place - position;
            if (line.Flat > ShelfReach) continue;
            if (line.Flat > 2 && (MathF.Abs(Angle.Wrap(line.Heading - look)) > ShelfView
                || !map.Clear(position + new Vec3(0, EyeHeight, 0), place + new Vec3(0, 0.3f, 0)))) continue;
            shelves[i] = (world.Items.GetValueOrDefault(i), now);
        }
    }

    public float Left(long now) => world.EndsAt < 0 ? float.PositiveInfinity : Math.Max(0, (world.EndsAt - now) / 1000f);

    public Contact? Get(int slot) => contacts.GetValueOrDefault(slot);

    private long beganAt = -1;
    public float Pace(long now) => (world.Board.Score(world.OwnSlot) + 25) / (60 + (beganAt < 0 ? 0 : now - beganAt) / 1000f);
    public int Worth(Contact c, int rank) => world.Board.Worth(world.OwnSlot, rank, c.Actor.Slot).Total;

    public void Reset(long now)
    {
        contacts.Clear();
        heard.Clear();
        (nextScan, lastContact, nextHunch) = (0, now, 0);
    }

    public bool Update(long now, float seconds, Vec3 position, float look, NavMap? map)
    {
        if (beganAt < 0) beganAt = now;
        foreach (var (slot, c) in contacts.ToArray())
        {
            c.Actor.Fade(now);
            if (!c.Actor.Alive || !world.Actors.Contains(c.Actor)) { contacts.Remove(slot); nextScan = now; continue; }
            if (c.Visible)
            {
                if (Sees(map, position, look, c, c.Actor, out var head)) c.Head = head;
                else (c.Visible, c.Head, c.Since) = (false, false, -1);
            }
            var speed = now - c.Actor.MovedAt > 250 ? default : c.Actor.Velocity;
            if (c.Visible) (c.Place, c.Shown, c.SeenAt, c.SightedAt) = (c.Actor.Position, c.Actor.Seen(now), now, now);
            c.Velocity += (c.Visible ? speed - c.Velocity : c.Velocity * -1) * Math.Clamp(seconds * 1000 / (40 + skill.Reaction * 0.4f), 0, 1);
        }
        if (now < nextScan) return false;
        nextScan = now + skill.Scan;
        if (skill.Ruthless && map is not null && now >= nextShelf) Shelves(now, position, look, map);

        foreach (var (slot, c) in contacts.ToArray())
            if (now - c.SeenAt > 8000) contacts.Remove(slot);

        foreach (var enemy in world.Actors)
        {
            if (enemy.Slot == world.OwnSlot || !enemy.Alive) continue;
            var line = enemy.Position - position;
            var known = contacts.GetValueOrDefault(enemy.Slot);
            if (known is not null && known.Actor != enemy) { contacts.Remove(enemy.Slot); known = null; }
            var speed = now - enemy.MovedAt > 250 ? 0 : enemy.Velocity.Flat;
            if (Sees(map, position, look, known, enemy, out var head))
            {
                if (known is null) contacts[enemy.Slot] = known = new Contact(enemy) { Velocity = default };
                if (!known.Visible || known.Since < 0) known.Since = now - (now - known.SightedAt < 1200 ? skill.Reaction / 2 : 0);
                (known.Visible, known.Head, known.SeenAt, known.SightedAt, known.Place, known.Shown, known.Blur) = (true, head, now, now, enemy.Position, enemy.Seen(now), 0);
                lastContact = now;
                continue;
            }
            if (speed > 2 && line.Flat < skill.Hearing * (MathF.Abs(line.Y) > 2 ? 0.5f : 1) && now - heard.GetValueOrDefault(enemy.Slot, -10000) > 900)
            {
                heard[enemy.Slot] = now;
                Noise(now, enemy, line.Flat * 0.15f);
            }
        }
        return true;
    }

    private bool Sees(NavMap? map, Vec3 position, float look, Contact? known, Actor enemy, out bool head)
    {
        head = false;
        if (enemy.Slot * 2 + 1 >= walls.Length) Array.Resize(ref walls, enemy.Slot * 2 + 2);
        var line = enemy.Position - position;
        var wide = line.Flat < 2.5f ? MathF.PI : known is { Visible: true } ? skill.View + 0.5f : skill.View;
        return line.Flat < 45 && MathF.Abs(Angle.Wrap(line.Heading - look)) < wide
            && ((head = CanSee(map, position, enemy.Position, HeadHeight, ref walls[enemy.Slot * 2])) && skill.Ruthless && !enemy.Creature
                || CanSee(map, position, enemy.Position, ChestHeight, ref walls[enemy.Slot * 2 + 1]));
    }

    public void Herb(Vec3 spot, int health)
    {
        var taker = world.Actors.Where(a => a.Alive && !a.Creature && a.Slot != world.OwnSlot && (a.Position - spot).Flat < 2.5f)
            .MinBy(a => (a.Position - spot).Flat);
        if (taker is not null && contacts.TryGetValue(taker.Slot, out var c) && c.Actor == taker) c.Healed += health;
    }

    public void Hit(long now, int attacker, int victim, Vec3 position)
    {
        foreach (var slot in new[] { attacker, victim })
        {
            if (slot == world.OwnSlot || attacker == victim || world.Actors.FirstOrDefault(a => a.Slot == slot && a.Alive) is not { } enemy) continue;
            var distance = (enemy.Position - position).Flat;
            if (victim != world.OwnSlot && attacker != world.OwnSlot && distance > 45) continue;
            Noise(now, enemy, victim == world.OwnSlot ? distance * 0.05f : distance * 0.12f);
            if (!contacts.TryGetValue(slot, out var c)) continue;
            if (victim == world.OwnSlot) c.HurtAt = now; else if (attacker != world.OwnSlot) c.FightsAt = now;
        }
    }

    private void Noise(long now, Actor enemy, float blur)
    {
        if (contacts.TryGetValue(enemy.Slot, out var c) && c.Actor == enemy && (c.Visible || now - c.SeenAt < 400)) return;
        if (c is null || c.Actor != enemy) contacts[enemy.Slot] = c = new Contact(enemy);
        (c.SeenAt, c.Place, c.Blur, c.Since) = (now, enemy.Position + Off(blur), Math.Max(blur, 0.1f), -1);
        lastContact = now;
    }

    public Mine? Mine(NavMap? map, Vec3 position, float look, ICollection<Mine> skip)
    {
        var (best, least) = ((Mine?)null, Math.Min(skill.Items, 16));
        foreach (var mine in world.Mines)
        {
            var line = mine.Place - position;
            if (mine.Slot != world.OwnSlot && line.Flat < least && MathF.Abs(Angle.Wrap(line.Heading - look)) < skill.View && !skip.Contains(mine)
                && Lies(map, position, mine)) (best, least) = (mine, line.Flat);
        }
        return best;
    }

    public bool Lies(NavMap? map, Vec3 position, Mine mine) => world.Mines.Contains(mine)
        && (map is null || map.Clear(position + new Vec3(0, EyeHeight, 0), mine.Place + new Vec3(0, 0.3f, 0)));

    public int FreeSpot(NavMap map, Vec3 position, float reach, Func<int, bool> skip)
    {
        var (best, least) = (-1, reach);
        for (var i = 0; i < map.Items.Length; i++)
        {
            var line = map.Items[i].Position - position;
            if (line.Flat < least && MathF.Abs(line.Y) < 1.7f && !Fake(i) && !skip(i)) (best, least) = (i, line.Flat);
        }
        return best;
    }

    public bool Fake(int spot) => world.Items.GetValueOrDefault(spot) == IWorld.FakeVirus;

    private Vec3 Off(float by) => new Vec3(random.NextSingle() * 2 - 1, 0, random.NextSingle() * 2 - 1) * by;

    public Vec3? Hunch(long now, Vec3 position, int quiet = 8000)
    {
        if (now - lastContact < quiet || now < nextHunch) return null;
        var enemy = world.Actors.Where(a => a.Slot != world.OwnSlot && a.Alive)
            .MinBy(e => (e.Position - position).Length * (0.7f + random.NextSingle() * 0.6f));
        if (enemy is null) return null;
        nextHunch = now + 5000;
        return enemy.Position + Off(skill.Guess);
    }

    public bool Strikes(NavMap? map, Vec3 eye, Vec3 aim, long now)
    {
        var ray = (aim - eye) * (1 / Math.Max(0.01f, (aim - eye).Length));
        foreach (var other in world.Actors)
        {
            if (other.Slot == world.OwnSlot || !other.Alive || other.Protected(now)) continue;
            var line = other.Position + new Vec3(0, 0.95f, 0) - eye;
            var along = line.X * ray.X + line.Y * ray.Y + line.Z * ray.Z;
            var miss = line - ray * along;
            if (along > 0 && miss.Flat < (other.Creature ? 0.5f : 0.3f) && MathF.Abs(miss.Y) < 0.9f
                && (map is null || map.Clear(eye, other.Position + new Vec3(0, ChestHeight, 0)))) return true;
        }
        return false;
    }

    public static bool CanSee(NavMap? map, Vec3 from, Vec3 to, float height = ChestHeight) { var last = -1; return CanSee(map, from, to, height, ref last); }

    public static bool CanSee(NavMap? map, Vec3 from, Vec3 to, float height, ref int last) =>
        map is null || map.Clear(from + new Vec3(0, EyeHeight, 0), to + new Vec3(0, height, 0), ref last);
}

internal static class Angle
{
    public static float Wrap(float angle) => MathF.IEEERemainder(angle, MathF.Tau);
    public static float Turn(float from, float to, float limit) => Wrap(from + Math.Clamp(Wrap(to - from), -limit, limit));
}
