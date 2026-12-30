namespace ReVerse.Bots;

internal static class Splash
{
    private const float Near = 2;
    private const float Feet = 0.15f, AtTheFeet = 1;

    public static Vec3 Ahead(NavMap? map, Contact c, float lead)
    {
        var by = c.Velocity * lead;
        if (map is null || by.Flat < 0.1f || map.Nearest(c.Place) is not (>= 0 and var at)) return c.Place + by;
        var place = c.Place;
        map.Move(ref at, ref place, by);
        return place;
    }

    public static Vec3? At(NavMap? map, Vec3 eye, Vec3 place, float safe)
    {
        var (feet, body) = (place + new Vec3(0, Feet, 0), place + new Vec3(0, Perception.ChestHeight, 0));
        if ((place - eye).Flat < safe) return null;
        if (map is null) return feet;
        var ground = map.Hit(eye, feet + (feet - eye) * (0.5f / (feet - eye).Length)) ?? feet;
        if ((ground - feet).Length < AtTheFeet) return feet;
        if (map.Clear(eye, body)) return body;
        var side = Vec3.Along((place - eye).Heading + MathF.PI / 2);
        var (best, least) = ((Vec3?)null, Near);
        for (var aside = -2.5f; aside <= 2.5f; aside += 0.5f)
            for (var up = Feet; up < 2.5f; up += 0.75f)
            {
                var line = place + side * aside + new Vec3(0, up, 0) - eye;
                if (map.Hit(eye, eye + line * (1 + 2.5f / line.Length)) is not { } wall) continue;
                var gap = (wall - body).Length;
                if (gap < least && (wall - eye).Flat >= safe && map.Clear(body, wall)) (best, least) = (wall, gap);
            }
        return best;
    }
}
