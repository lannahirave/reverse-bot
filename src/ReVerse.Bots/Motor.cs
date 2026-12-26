namespace ReVerse.Bots;

internal sealed class Motor(Action<string> log)
{
    private readonly List<(Vec3 Place, float Radius, long Until)> penalties = [];
    private readonly List<(Vec3 Place, long Until)> given = [];
    private Pathfinder? finder;
    private int[] route = [];
    private float[] ahead = [];
    private int[] tightest = [];
    private int at = -1, aim, stage;
    private Vec3 destination;
    private float best, stalledWith;
    private long progressAt, nextLook, nextRoute, calledAt;
    private float floor;
    private bool falling;

    public NavMap? Map { get; private set; }
    public Vec3 Position { get; private set; }
    public float Speed { get; private set; }
    public int Cell => at;
    public int Stalls { get; private set; }
    public float RouteLeft => route.Length == 0 ? 0 : ahead[aim] + (Map!.Center(route[aim]) - Position).Flat;
    public bool Arrived { get; private set; }
    public Pathfinder? Finder => finder;

    public void Place(NavMap? map, Vec3 position)
    {
        if (map != Map) finder = map is null ? null : new Pathfinder(map);
        (Map, Position, Speed, falling) = (map, position, 0, true);
        at = map?.Nearest(position) ?? -1;
        floor = at >= 0 ? map!.Center(at).Y : position.Y;
        penalties.Clear();
        given.Clear();
        Stop();
    }

    public void Correct(Vec3 position)
    {
        if (Map is null || Map.Nearest(position, 0.6f, at) is not (var cell and >= 0)) return;
        (at, floor) = (cell, Map.Center(cell).Y);
        Position = Map.Over(cell, position) ? position : Map.Center(cell) with { Y = position.Y };
        Stop();
    }

    public void Stop()
    {
        (route, aim, stage, Arrived, nextRoute) = ([], 0, 0, false, 0);
    }

    public override string ToString() => $"cell {at}, step {aim}/{route.Length} to {destination}, speed {Speed:0.0}, arrived {Arrived}, stage {stage}";

    public void Halt() => Speed = 0;

    public bool GaveUp(Vec3 place, long now) => given.Any(g => g.Until > now && (g.Place - place).Flat < 1);
    public void GiveUp(Vec3 place, long until) => given.Add((place, until));

    public void Settle(float seconds)
    {
        var fastest = (falling ? 4 : Math.Max(4, Speed * 1.6f)) * seconds;
        var y = Math.Clamp(floor, Position.Y - fastest, Position.Y + fastest);
        falling &= y > floor;
        Position = Position with { Y = y };
    }

    public Vec3 Toward(Vec3 place, long now, Func<Vec3, float>? avoid = null)
    {
        if (Map is null) return place - Position;
        if (at < 0) return default;
        Arrived = false;
        if (!Map.Over(at, Position)) return Map.Center(at) - Position;
        if (now - calledAt > 200) (best, progressAt) = (float.MaxValue, now);
        calledAt = now;
        if (route.Length == 0 || (place - destination).Flat > 0.7f)
        {
            if (now < nextRoute && route.Length == 0) return default;
            if (now >= nextRoute && !Plan(place, now, avoid)) return default;
        }
        if (route.Length == 0) return default;

        var end = route.Length - 1;
        if (aim == end && (Map.Center(route[end]) - Position).Flat < 0.15f)
        {
            Arrived = true;
            progressAt = now;
            return default;
        }
        Watch(now);
        if (route.Length == 0) return default;
        if (now >= nextLook || (Map.Center(route[aim]) - Position).Flat < 0.12f)
        {
            nextLook = now + 100;
            if (!Look()) { nextRoute = 0; if (!Plan(destination, now, avoid)) return default; }
        }
        return Map.Center(route[aim]) - Position;
    }

    private bool Look()
    {
        var end = route.Length - 1;
        for (var i = Math.Min(end, aim + (stage == 0 ? 28 : 1)); i >= aim; i--)
        {
            var target = Map!.Center(route[i]);
            if (i < end && (target - Position).Flat < 0.12f) { aim = i + 1; return true; }
            var room = Math.Min(Map.Free(route[i]), 6);
            for (var k = aim; k < i; k++) room = Math.Min(room, Map.Free(route[k]));
            if (Map.Straight(at, Position, target, route[i], room)) { aim = i; return true; }
        }
        for (var i = Math.Min(end, aim + 3); i >= Math.Max(0, aim - 2); i--)
            if (Map!.Straight(at, Position, Map.Center(route[i]), route[i])) { aim = i; return true; }
        return false;
    }

    private bool Plan(Vec3 place, long now, Func<Vec3, float>? avoid)
    {
        nextRoute = now + 400;
        var drift = (place - destination).Flat;
        var same = route.Length > 0 && drift < 2.5f;
        var goal = Map!.Nearest(place, 2.5f, at);
        penalties.RemoveAll(p => p.Until < now);
        given.RemoveAll(g => g.Until < now);
        float Cost(Vec3 p)
        {
            var cost = avoid?.Invoke(p) ?? 0;
            foreach (var (bad, radius, _) in penalties) if ((bad - p).Flat < radius) cost += 8;
            return cost;
        }
        if (goal < 0 || finder!.Find(at, goal, penalties.Count > 0 || avoid is not null ? Cost : null) is not { } found)
        {
            Stop();
            nextRoute = now + 1000;
            GiveUp(place, now + 5000);
            return false;
        }
        (route, aim, destination) = (found, 0, place);
        ahead = new float[route.Length];
        for (var i = route.Length - 2; i >= 0; i--) ahead[i] = ahead[i + 1] + (Map.Center(route[i + 1]) - Map.Center(route[i])).Flat;
        nextLook = 0;
        if (same) (best, stalledWith) = (best + drift, stalledWith + drift);
        else (stage, progressAt, best) = (0, now, float.MaxValue);
        return true;
    }

    private void Watch(long now)
    {
        var left = RouteLeft;
        if (left < best - 0.2f)
        {
            (best, progressAt) = (left, now);
            if (stage == 1 && left < stalledWith - 1.5f) stage = 0;
            return;
        }
        if (now - progressAt < 1500) return;
        Stalls++;
        progressAt = now;
        var ahead2 = Map!.Center(route[Math.Min(aim, route.Length - 1)]);
        if (stage == 0)
        {
            log($"no progress at {Position}: planning again around {ahead2}");
            penalties.Add((ahead2, 0.6f, now + 5000));
            stage = 1;
            nextRoute = 0;
            if (!Plan(destination, now, null)) return;
            (stage, best) = (1, RouteLeft);
            stalledWith = best;
            return;
        }
        log($"no progress at {Position}: giving up {destination} for a while");
        GiveUp(destination, now + 8000);
        Stop();
    }

    public Vec3 Walk(Vec3 wish, float wanted, float gain, float seconds)
    {
        if (wish.Flat < 0.01f) wanted = 0;
        Speed += Math.Clamp(wanted - Speed, -Math.Max(15, gain) * seconds, gain * seconds);
        var distance = Speed * seconds;
        if (wish.Flat < 0.01f || distance <= 0 || Map is null || at < 0) return default;
        var before = Position;
        var after = Position;
        if (Map.Over(at, Position)) Map.Move(ref at, ref after, (wish with { Y = 0 }) * (Math.Min(distance, Math.Max(wish.Flat, 0.02f)) / wish.Flat));
        else
        {
            var back = (Map.Center(at) - Position) with { Y = 0 };
            after += back * Math.Min(1, distance / Math.Max(back.Flat, 0.001f));
        }
        floor = Map.Center(at).Y;
        Position = after;
        var moved = after - before;
        if (moved.Flat < distance * 0.25f) Speed = Math.Min(Speed, 0.5f);
        return moved.Flat > 0.0005f ? moved with { Y = 0 } : default;
    }

    public float Room(float heading, float reach)
    {
        if (Map is null || at < 0) return reach;
        for (var way = reach; way > 0.4f; way -= 0.4f) if (Map.Straight(at, Position, Position + Vec3.Along(heading) * way, -1, 4)) return way;
        return 0;
    }
}
