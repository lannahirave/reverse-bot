using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ReVerse.Bots;

internal sealed class NavMap
{
    private const float Step = 0.42f;
    private static readonly (int X, int Z)[] Ways = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    private readonly record struct Cell(int X, int Z, float Y, byte Free);

    private readonly float cell, originX, originZ;
    private readonly Cell[] cells;
    private readonly int width, depth;
    private readonly int[] first;
    private readonly int[] links;
    private readonly int[] area;
    private readonly float voxel;
    private readonly Vec3 voxelOrigin;
    private readonly int sizeX, sizeY, sizeZ;
    private readonly int solid;
    private readonly byte[] data;
    private const int Block = 4;
    private readonly byte[] air;
    private readonly int blocksX, blocksY, blocksZ;
    private readonly float[] marks, starts;

    public string Name { get; }
    public Vec3[] Spawns { get; }
    public (Item Kind, Vec3 Position)[] Items { get; } = [];
    public int[] Shelves { get; } = [];
    public int CellCount => cells.Length;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, NavMap[]> Loaded = [];

    public static NavMap[] LoadAll(string folder)
    {
        lock (Gate)
        {
            if (Loaded.TryGetValue(folder, out var known)) return known;
            const string suffix = ".nav.gz";
            var assembly = typeof(NavMap).Assembly;
            var files = assembly.GetManifestResourceNames().ToDictionary(n => n, n => (Func<Stream>)(() => assembly.GetManifestResourceStream(n)!));
            if (Directory.Exists(folder))
                foreach (var file in Directory.GetFiles(folder)) files[Path.GetFileName(file)] = () => File.OpenRead(file);
            return Loaded[folder] = [.. files.Where(f => f.Key.EndsWith(suffix)).OrderBy(f => f.Key).Select(f =>
            {
                var name = f.Key[..^suffix.Length];
                using var file = f.Value();
                using var items = files.TryGetValue(name + ".items.tsv", out var open) ? open() : null;
                return new NavMap(name, file, items);
            })];
        }
    }

    private NavMap(string name, Stream file, Stream? items)
    {
        Name = name;
        using var memory = new MemoryStream();
        using (var gzip = new GZipStream(file, CompressionMode.Decompress)) gzip.CopyTo(memory);
        var d = data = memory.ToArray();
        var p = 0;
        float F() { p += 4; return BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(p - 4)); }
        int U16() { p += 2; return BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p - 2)); }
        if (Encoding.ASCII.GetString(d, 0, 4) != "NAV1") throw new FormatException("not a navigation file: " + name);
        p = 4;
        (cell, originX, originZ) = (F(), F(), F());
        Spawns = new Vec3[U16()];
        for (var i = 0; i < Spawns.Length; i++) Spawns[i] = new(F(), F(), F());
        cells = new Cell[BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p))];
        p += 4;
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] = new(U16(), U16(), (short)U16() / 100f, d[p]);
            p += 2;
        }
        voxel = F();
        voxelOrigin = new(F(), F(), F());
        (sizeX, sizeY, sizeZ) = (U16(), U16(), U16());
        solid = p;
        (blocksX, blocksY, blocksZ) = ((sizeX + Block - 1) / Block, (sizeY + Block - 1) / Block, (sizeZ + Block - 1) / Block);
        air = Air();
        (marks, starts) = (Marks(0.3f), Marks(0));

        (width, depth) = (cells.Max(c => c.X) + 1, cells.Max(c => c.Z) + 1);
        Array.Sort(cells, (a, b) => a.X != b.X ? a.X - b.X : a.Z != b.Z ? a.Z - b.Z : a.Y.CompareTo(b.Y));
        first = new int[width * depth + 1];
        foreach (var c in cells) first[c.X * depth + c.Z + 1]++;
        for (var i = 0; i < first.Length - 1; i++) first[i + 1] += first[i];

        links = new int[cells.Length * 8];
        for (var i = 0; i < cells.Length; i++)
            for (var w = 0; w < 8; w += 2) links[i * 8 + w] = Closest(i, Ways[w].X, Ways[w].Z);
        for (var i = 0; i < cells.Length; i++)
            for (var w = 0; w < 8; w += 2)
                if (links[i * 8 + w] is var j and >= 0 && links[j * 8 + (w + 4) % 8] != i) links[i * 8 + w] = -1;
        for (var i = 0; i < cells.Length; i++)
            for (var w = 1; w < 8; w += 2)
            {
                int a = links[i * 8 + w - 1], b = links[i * 8 + (w + 1) % 8];
                var over = a < 0 ? -1 : links[a * 8 + (w + 1) % 8];
                links[i * 8 + w] = over >= 0 && b >= 0 && links[b * 8 + w - 1] == over ? over : -1;
            }

        area = new int[cells.Length];
        Array.Fill(area, -1);
        var queue = new Queue<int>();
        for (int i = 0, n = 0; i < cells.Length; i++)
        {
            if (area[i] >= 0) continue;
            area[i] = n++;
            queue.Enqueue(i);
            while (queue.TryDequeue(out var at))
                for (var w = 0; w < 8; w++)
                    if (links[at * 8 + w] is var j and >= 0 && area[j] < 0) { area[j] = area[i]; queue.Enqueue(j); }
        }

        if (items is null) return;
        using var reader = new StreamReader(items);
        var list = new List<(Item, Vec3)>();
        while (reader.ReadLine() is { } line)
        {
            var f = line.Split('\t');
            float Number(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
            list.Add((f[0] switch { "virus" => Item.Virus, "herb" => Item.Herb, "ammo" => Item.Ammo, "superweapon" => Item.SuperWeapon, _ => Item.None },
                new(Number(1), Number(2), Number(3))));
        }
        Items = [.. list];
        Shelves = [.. Enumerable.Range(0, Items.Length).Where(i => Items[i].Kind == Item.SuperWeapon)];
    }

    private int Closest(int from, int dx, int dz)
    {
        var c = cells[from];
        int x = c.X + dx, z = c.Z + dz, best = -1;
        if (x < 0 || z < 0 || x >= width || z >= depth) return -1;
        var least = Step;
        for (var i = first[x * depth + z]; i < first[x * depth + z + 1]; i++)
            if (MathF.Abs(cells[i].Y - c.Y) is var d && d <= least) (least, best) = (d, i);
        return best;
    }

    public Vec3 Center(int i) => new(originX + (cells[i].X + 0.5f) * cell, cells[i].Y, originZ + (cells[i].Z + 0.5f) * cell);
    public int Free(int i) => cells[i].Free;
    public int Link(int i, int way) => links[i * 8 + way];
    public float LinkLength(int way) => (way & 1) == 0 ? cell : cell * 1.4142f;
    public bool Connected(int a, int b) => a >= 0 && b >= 0 && area[a] == area[b];

    public int Nearest(Vec3 p, float reach = 2, int like = -1)
    {
        int cx = (int)MathF.Floor((p.X - originX) / cell), cz = (int)MathF.Floor((p.Z - originZ) / cell), best = -1;
        var least = float.MaxValue;
        for (var ring = 0; ring <= (int)(reach / cell); ring++)
        {
            for (var dx = -ring; dx <= ring; dx++)
                for (var dz = -ring; dz <= ring; dz++)
                {
                    int x = cx + dx, z = cz + dz;
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != ring || x < 0 || z < 0 || x >= width || z >= depth) continue;
                    for (var i = first[x * depth + z]; i < first[x * depth + z + 1]; i++)
                    {
                        if (like >= 0 && area[i] != area[like]) continue;
                        var d = Center(i) - p;
                        var score = d.Flat + MathF.Abs(d.Y > 0 ? d.Y * 2 : d.Y * 0.4f);
                        if (score < least) (least, best) = (score, i);
                    }
                }
            if (best >= 0 && ring * cell > least) break;
        }
        return best;
    }

    public float? Floor(Vec3 p, float reach = 0.5f) => Nearest(p, reach) is var i and >= 0 ? cells[i].Y : null;

    public Vec3 Random(Random random) => Center(random.Next(cells.Length));

    private int Enter(int at, float x, float z)
    {
        int dx = (int)MathF.Floor((x - originX) / cell) - cells[at].X, dz = (int)MathF.Floor((z - originZ) / cell) - cells[at].Z;
        if ((dx | dz) == 0) return at;
        if (Math.Abs(dx) > 1 || Math.Abs(dz) > 1) return -1;
        for (var w = 0; w < 8; w++) if (Ways[w] == (dx, dz)) return links[at * 8 + w];
        return -1;
    }

    public bool Over(int at, Vec3 p) => Enter(at, p.X, p.Z) == at;

    public float Move(ref int at, ref Vec3 position, Vec3 by)
    {
        var start = position;
        var steps = Math.Max(1, (int)MathF.Ceiling(by.Flat / 0.05f));
        float dx = by.X / steps, dz = by.Z / steps;
        for (var s = 0; s < steps; s++)
        {
            float x = position.X + dx, z = position.Z + dz;
            var next = Enter(at, x, z);
            if (next < 0 && Enter(at, x, position.Z) is var alongX and >= 0 && dx != 0) (next, z) = (alongX, position.Z);
            else if (next < 0 && Enter(at, position.X, z) is var alongZ and >= 0 && dz != 0) (next, x) = (alongZ, position.X);
            if (next < 0) break;
            (at, position) = (next, position with { X = x, Z = z });
        }
        return (position - start).Flat;
    }

    public bool Straight(int at, Vec3 a, Vec3 b, int to = -1, int free = 0)
    {
        var line = b - a;
        var steps = (int)MathF.Ceiling(line.Flat / 0.1f);
        var left = false;
        for (var s = 1; s <= steps; s++)
        {
            var next = Enter(at, a.X + line.X * s / steps, a.Z + line.Z * s / steps);
            if (next < 0) return false;
            if (next != at) left = true;
            at = next;
            if (left && cells[at].Free < free) return false;
        }
        return to < 0 || at == to;
    }

    public bool Clear(Vec3 a, Vec3 b) { var last = -1; return Clear(a, b, ref last); }

    public bool Clear(Vec3 a, Vec3 b, ref int last)
    {
        var line = b - a;
        var length = line.Length;
        if (last >= 0)
            for (var i = Math.Max(0, last - 1); i <= last + 2 && i < marks.Length && marks[i] < length - 0.4f; i++)
                if (Next(a + line * (marks[i] / length)) == 0) { last = i; return false; }
        last = -1;
        for (var i = 0; i < marks.Length && marks[i] < length - 0.4f;)
        {
            var next = Next(a + line * (marks[i] / length));
            if (next == 0) { last = i; return false; }
            i += next;
        }
        return true;
    }

    public Vec3? Hit(Vec3 a, Vec3 b)
    {
        var line = b - a;
        var length = line.Length;
        for (var i = 0; i < starts.Length && starts[i] < length;)
        {
            var next = Next(a + line * (starts[i] / length));
            if (next == 0) return a + line * (Math.Max(0, starts[i] - voxel) / length);
            i += next;
        }
        return null;
    }

    private float[] Marks(float from)
    {
        var list = new List<float>();
        for (var s = from; s < 400; s += voxel * 0.5f) list.Add(s);
        return [.. list];
    }

    private int Next(Vec3 at)
    {
        var p = at - voxelOrigin;
        if (p.X < 0 || p.Y < 0 || p.Z < 0) return 1;
        int x = (int)(p.X / voxel), y = (int)(p.Y / voxel), z = (int)(p.Z / voxel);
        if (x >= sizeX || y >= sizeY || z >= sizeZ) return 1;
        var free = air[(y / Block * blocksZ + z / Block) * blocksX + x / Block];
        if (free > 1) return (free - 1) * Block * 2;
        if (free == 1) return 1;
        var bit = ((long)y * sizeZ + z) * sizeX + x;
        return (data[solid + (bit >> 3)] >> (int)(bit & 7) & 1) ^ 1;
    }

    private byte[] Air()
    {
        var far = new byte[blocksX * blocksY * blocksZ];
        Array.Fill(far, (byte)255);
        for (var i = 0L; i < (long)sizeX * sizeY * sizeZ; i++)
        {
            var bits = data[solid + (i >> 3)];
            if (bits == 0) { i |= 7; continue; }
            if ((bits >> (int)(i & 7) & 1) == 0) continue;
            var (x, z, y) = ((int)(i % sizeX), (int)(i / sizeX % sizeZ), (int)(i / sizeX / sizeZ));
            far[(y / Block * blocksZ + z / Block) * blocksX + x / Block] = 0;
        }
        foreach (var way in new[] { 1, -1 })
            for (var n = 0; n < far.Length; n++)
            {
                var i = way > 0 ? n : far.Length - 1 - n;
                if (far[i] == 0) continue;
                int x = i % blocksX, z = i / blocksX % blocksZ, y = i / blocksX / blocksZ;
                int least = far[i];
                for (var dy = -1; dy <= 1; dy++)
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (((dy * 3 + dz) * 3 + dx) * way >= 0) continue;
                            int u = x + dx, v = y + dy, w = z + dz;
                            if (u >= 0 && v >= 0 && w >= 0 && u < blocksX && v < blocksY && w < blocksZ) least = Math.Min(least, far[(v * blocksZ + w) * blocksX + u] + 1);
                        }
                far[i] = (byte)Math.Min(least, 255);
            }
        return far;
    }
}

internal sealed class Pathfinder(NavMap map)
{
    private readonly float[] cost = new float[map.CellCount];
    private readonly int[] back = new int[map.CellCount], stamp = new int[map.CellCount];
    private readonly PriorityQueue<int, float> open = new();
    private int round;

    private static float Tightness(int free) => free switch { <= 3 => 5, 4 => 2.5f, 5 => 1.2f, 6 => 0.6f, 7 => 0.3f, _ => 0 };

    public int[]? Find(int start, int goal, Func<Vec3, float>? avoid = null)
    {
        if (!map.Connected(start, goal)) return null;
        Begin(start);
        var target = map.Center(goal);
        while (open.TryDequeue(out var i, out var estimate))
        {
            if (i == goal) break;
            var here = map.Center(i);
            if (estimate > cost[i] + (target - here).Flat + 0.01f) continue;
            for (var w = 0; w < 8; w++)
            {
                if (map.Link(i, w) is not (var j and >= 0)) continue;
                var there = map.Center(j);
                var next = cost[i] + map.LinkLength(w) * (1 + Tightness(map.Free(j)) + (avoid?.Invoke(there) ?? 0));
                if (stamp[j] == round && cost[j] <= next) continue;
                (cost[j], back[j], stamp[j]) = (next, i, round);
                open.Enqueue(j, next + (target - there).Flat);
            }
        }
        if (stamp[goal] != round) return null;
        var path = new List<int> { goal };
        while (path[^1] != start) path.Add(back[path[^1]]);
        path.Reverse();
        return [.. path];
    }

    public void Around(int start, float reach, List<(int Cell, float Way)> found)
    {
        found.Clear();
        Begin(start);
        while (open.TryDequeue(out var i, out var way))
        {
            if (way > cost[i]) continue;
            found.Add((i, way));
            for (var w = 0; w < 8; w++)
            {
                if (map.Link(i, w) is not (var j and >= 0)) continue;
                var next = way + map.LinkLength(w);
                if (next > reach || stamp[j] == round && cost[j] <= next) continue;
                (cost[j], back[j], stamp[j]) = (next, i, round);
                open.Enqueue(j, next);
            }
        }
    }

    private void Begin(int start)
    {
        open.Clear();
        round++;
        (cost[start], back[start], stamp[start]) = (0, start, round);
        open.Enqueue(start, 0);
    }
}
