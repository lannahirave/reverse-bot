namespace ReVerse.Bots;

internal sealed class GameSession : IWorld
{
    public const uint Session = 0xf7a30be3, Events = 0x6e518f98;
    private const uint Hello = 0x8e4edd27, SharedSpawner = 0xd78eee76;
    private const uint UserCmd = 0x254230c3, PlayerJoin = 0xe3bac056, ReadyProgress = 0xdf018130,
        Abilities = 0x897b0af8, AllAbilities = 0x7aba442e, Ability = 0x1ca3d497, ModeSync = 0xe0c614c0, CountDown = 0xe61fc851,
        CountDownEnd = 0x48c145a4, Dead = 0x91db2cbb, Kill = 0x0e39446d, HostLeft = 0x2ea2d06e, HostLeftReply = 0x4969a8b7,
        PrivateReady = 0xc3b96aff, SelectSurvivor = 0x561e7170, AskStage = 0xa70f4ee6, Stage = 0x3ca5c326, StartGame = 0x2f33dcc5,
        DataCheck = 0x391c5c75, Damage = 0xb9ad9f50, FinalState = 0xf67ef985, ResultState = 0x56ca99c3;
    private const uint ItemManager = 0x87f9b06b, ItemChanged = 0x0757b96e, ItemTaken = 0xa2149808, ItemFull = 0x186e10ad,
        SkillStart = 0xf3665dce, OwnDamage = 0x5ce3f41b, AdjustAmmo = 0xee4b8724, ItemCount = 0xf98c2599, Reaction = 0xe86c23b5, Grapple = 0x104755f0;
    private readonly HashSet<long> countedItems = [];
    private const long CreatureGuard = (long)Coin.CreatureShield, HealGuard = (long)Coin.FirstAidShield, HealState = 0x292242cf;
    private readonly Dictionary<(long Slot, long Tag), int> addOns = [];
    private readonly Dictionary<uint, long> healedAt = [];
    private const long VirusCapsule = 349, GreenHerb = 2, RifleAmmo = 0x1000002, AmmoBox = 0x1000032;
    private const int SlotCount = 32, DeathReaction = 5000;
    private static readonly HashSet<long> DeathStates = [
        0x2531aaeb, 0x42c5e022, 0x0d6814b6, 0xa4dbc2fe, 0x850a2cdd, 0x8fd66ee4, 0xa38de80a, 0xa5049cb2, 0x325d667c, 0x536e071b, 0x9fcd3ad5
    ];

    private static readonly byte[] ToHost = [1];

    private static byte[] To(int member)
    {
        var mask = new byte[member / 8 + 1];
        mask[^1] = (byte)(1 << member % 8);
        return mask;
    }

    private static readonly HashSet<uint> Mask125 = [0x0f19bd02, 0x3b82fe7f, 0x6074bdcd, 0xdb435830, 0x91faff9a, 0x56103aa8,
        0x8e14c880, 0x6412898f, 0x5e273703, 0xa0d5a357];
    private static readonly HashSet<uint> Mask253 = [0x198a4b2c, 0xdba07b37];

    private readonly uint selfNonce, remoteNonce;
    private readonly byte index;
    private readonly string name, accountId;
    private readonly bool openMatch;
    private readonly Action<string> log;
    private readonly GameChannel channel;
    private readonly List<(long Due, Action Run)> timers = [];
    private readonly HashSet<uint> announced = [], confirmed = [], opened = [], ownObjects = [], finished = [];
    private readonly Dictionary<uint, uint> types = [];
    private readonly Dictionary<uint, int> spawners = [];
    private readonly List<uint> heldSpawners = [], heldConfirmations = [];
    private readonly Dictionary<int, uint> introduced = [];
    private readonly Dictionary<uint, Actor> actors = [];
    private uint sequence;
    private long now, lastObject, phaseThreeAt = -1;
    private long startedAt = -1, readyAt, dataAt;
    private bool joined, spawnersOpen, readySent, loadedSent, inLobby, dataSent, hostLoaded, dataSeen;
    private long resultsAt = -1, lobbyAt = -1, readyAskedAt;
    private bool readyHeard;
    private uint commandTarget;
    private readonly uint itemTarget;
    private readonly Dictionary<int, int> items = [];
    private const uint LandmineShell = 3, LandmineWeapon = 0x9200;
    private readonly HashSet<int> played = [], killed = [];
    private readonly List<Mine> mines = [];
    private (long Slot, long At) blast = (-1, 0);

    public GameSession(uint selfNonce, uint remoteNonce, byte index, string name, string accountId,
        Action<byte[]> send, Action<string> log, Survivor? who = null, bool openMatch = false)
    {
        this.openMatch = openMatch;
        Who = Next = who ?? Survivor.Jill;
        (this.selfNonce, this.remoteNonce, this.index, this.name, this.accountId, this.log) =
            (selfNonce, remoteNonce, index, name, accountId, log);
        channel = new GameChannel(send) { KeepAlive = true };
        channel.Message += Handle;
        itemTarget = NetId.Object("RPC", $"RemoteSlot_{index:00}");
        for (var slot = 0; slot < SlotCount; slot++) spawners[NetId.Object("RPF", $"RemoteSlot_{slot:00}")] = slot;
        for (var life = 1; life < 10; life++)
            for (var n = 0; n < 2000; n++) ownObjects.Add(NetId.Object("RGO", $"obj_RemoteSlot_{index:00}{life:00}_{n}"));
    }

    public GameChannel Channel => channel;
    public IEnumerable<Actor> Actors => actors.Values;
    public Actor? Own { get; private set; }
    public bool Registered { get; private set; }
    public bool Started => startedAt >= 0;
    public bool Fighting { get; private set; }
    public bool Ended { get; private set; }
    public long EndsAt { get; private set; } = -1;
    private const int LastMinute = 60000;
    public int OwnSlot => index;
    public bool InLobby => inLobby && startedAt < 0 && resultsAt < 0;
    public bool Results => resultsAt >= 0;
    public int Commands { get; private set; }
    public Survivor Who { get; private set; }
    public Survivor Next { get; set; }
    public IReadOnlyDictionary<int, int> Items => items;
    public IReadOnlyList<Mine> Mines => mines;

    public event Action<Actor>? Spawned;

    public event Action<int, int, int>? Hit;
    public event Action<Item>? Received, Refused;
    public event Action<int>? Armed;
    public event Action<int>? Health, Reserve;
    public event Action<bool, bool, int>? Magazine;
    public event Action<Vec3, int>? Staggered;
    public event Action<Stun>? Struck;
    public event Action? Executing;
    public Scoreboard Board { get; } = new();
    public event Action? MatchOver;

    public event Action<byte, byte[]>? Queued;

    public void Start(long time)
    {
        now = time;
        List<byte> body = [0xdd, 0, 0, 0, 6, 0x96, 0, 0xc4, 1, ToHost[0], 0xcd, 2, 4, (byte)++sequence, 0, 0xdf, 0, 0, 0, 1, 0, 0xce];
        body.AddRange(PeerCodec.U32(remoteNonce));
        body.Add(0xce);
        body.AddRange(PeerCodec.U32(Hello));
        body.AddRange([0, 1]);
        Pack.Write(body, Convert.FromHexString("414C4C0000000000000000000000000000000000010000000100000000")[..28]);
        body.Add(0);
        Send(0x11, [.. body]);
        After(250, Join);
        After(1300, Join);
    }

    public const int Rating = 2000;

    private void Join()
    {
        joined = true;
        byte[] unique = [0x0e, 0x25, 0, 0, .. PeerCodec.U32(NetId.Message(accountId)),
            .. System.Text.Encoding.ASCII.GetBytes(accountId.PadRight(32)[..32]), 0, 0, 0, 0, 0];
        Rpc(Session, PlayerJoin, [1, 2, name, name, unique, .. Character, Rating, 0, 0, index]);
        foreach (var id in heldConfirmations) Confirm(id);
        heldConfirmations.Clear();
    }

    private object?[] Character => Who.Selection;

    private void WaitInLobby()
    {
        if (startedAt >= 0 || inLobby || openMatch) return;
        inLobby = true;
        log("in the lobby: reporting ready and waiting for the host to start");
        Rpc(Events, AskStage);
        ReportReady();
    }

    private void ReportReady()
    {
        (readyHeard, readyAskedAt) = (false, now);
        Rpc(Session, PrivateReady, true, index);
    }

    private void NextMatch()
    {
        (resultsAt, lobbyAt, startedAt, phaseThreeAt) = (-1, -1, -1, -1);
        (readySent, loadedSent, dataSent, hostLoaded, dataSeen, Fighting) = (false, false, false, false, false, false);
        finished.Clear();
        EndsAt = -1;
        actors.Clear();
        addOns.Clear();
        healedAt.Clear();
        items.Clear();
        mines.Clear();
        Board.Clear();
        played.Clear();
        killed.Clear();
        Own = null;
        inLobby = true;
        MatchOver?.Invoke();
    }

    private void ReturnToLobby()
    {
        NextMatch();
        log("back in the lobby: reporting ready and waiting for the next match");
        Synchronize();
        Rpc(Events, AskStage);
        ReportReady();
    }

    private void StartMatch(long stage)
    {
        if (resultsAt >= 0) NextMatch();
        if (startedAt >= 0) return;
        startedAt = now;
        log($"the host starts the match on stage {stage}");
        if (!inLobby) return;
        if (Who != Next) log($"playing {Next.Name} from now on");
        Who = Next;
        Rpc(Session, PrivateReady, false, index);
        Rpc(Session, SelectSurvivor, [.. Character, index]);
    }

    private void OpenSpawners()
    {
        spawnersOpen = true;
        Announce(SharedSpawner);
        Announce(NetId.Object("RPF", $"RemoteSlot_{index:00}"));
        foreach (var id in heldSpawners) Announce(id);
        heldSpawners.Clear();
    }

    public void Receive(byte[] data, long time)
    {
        now = time;
        channel.Receive(data);
    }

    public void Tick(long time, UserCommand? command = null)
    {
        now = time;
        while (true)
        {
            var due = timers.FindIndex(t => t.Due <= now);
            if (due < 0) break;
            var run = timers[due].Run;
            timers.RemoveAt(due);
            run();
        }
        if (openMatch) Ended |= resultsAt >= 0 && now - resultsAt > 30000;
        else if (resultsAt >= 0 && (lobbyAt >= 0 && now - lobbyAt > 2500 || now - resultsAt > 25000)) ReturnToLobby();
        if (inLobby && startedAt < 0 && !readyHeard && now - readyAskedAt > 3000) ReportReady();
        if (startedAt >= 0 && now - startedAt > 3000 && !readySent && opened.Count > 0 && lastObject + 2000 < now)
        {
            readySent = true;
            readyAt = now;
            log($"{opened.Count} world objects acknowledged; reporting ready");
            Progress(1);
        }
        if (readySent && hostLoaded && dataSeen && !dataSent && now - Math.Max(readyAt, dataAt) > 280)
        {
            dataSent = true;
            Progress(2);
        }
        if (phaseThreeAt >= 0 && !loadedSent && now - phaseThreeAt > 2500 && now - lastObject > 1500)
        {
            loadedSent = true;
            Progress(3);
        }
        (byte, byte[])? extra = null;
        if (command is not null && Own is not null && !Ended)
        {
            if (command.SkillVersion != 0) Rpc(commandTarget, SkillStart, command.SkillVersion);
            var (bits, bytes) = command.Encode();
            extra = (0x30, GamePacking.Literal(Compose(0, commandTarget, UserCmd, 0, bits, bytes)));
            Commands++;
        }
        channel.Flush(now, extra);
    }

    private void After(long delay, Action run) => timers.Add((now + delay, run));
    private void Progress(int phase) => Rpc(Session, ReadyProgress, phase, index);
    private void Rpc(uint target, uint message, params object?[] args) => Reliable(0x31, 4, [target, message, .. args]);
    private void Object(params object?[] args) => Reliable(0x11, 516, args);

    private void Reliable(byte op, int kind, object?[] args)
    {
        var body = Compose(kind, args);
        Queued?.Invoke(op, body);
        channel.Queue(op, GamePacking.Literal(body));
    }

    private void Send(byte op, byte[] body)
    {
        Queued?.Invoke(op, body);
        channel.Queue(op, (op & 0x10) != 0 ? GamePacking.Literal(body) : body);
    }

    private byte[] Compose(int kind, params object?[] args) => ComposeFor(ToHost, null, kind, args);

    private byte[] ComposeFor(byte[] recipients, Dictionary<int, uint>? known, int kind, object?[] args)
    {
        var body = new List<byte> { 0xdd };
        body.AddRange(PeerCodec.U32((uint)args.Length + 1));
        object?[] header = [0, recipients, kind, ++sequence, 0];
        Pack.Write(body, known is null ? header : [.. header, known]);
        foreach (var arg in args) Pack.Write(body, arg);
        return [.. body];
    }

    private void Announce(uint id)
    {
        if (!announced.Add(id)) return;
        Send(0x43, [2, .. PeerCodec.U32(selfNonce), .. PeerCodec.U32(remoteNonce)]);
        Reliable(0x51, 804, [id, 0, 10, 255, -1, 0]);
    }

    private void Relayed(object?[] from, object?[] v)
    {
        if (from is not [1L, long member, long nonce] || member is < 1 or > 63 || member == index) return;
        if (v is not [long id, 0L, ..]) return;
        Dictionary<int, uint>? introduction = null;
        if (!introduced.TryGetValue((int)member, out var known) || known != (uint)nonce)
        {
            introduced[(int)member] = (uint)nonce;
            introduction = new() { [(int)member] = (uint)nonce };
            log($"member {member} is another player: answering its questions about the world objects");
        }
        Send(0x03, [2, .. PeerCodec.U32(selfNonce), .. PeerCodec.U32(remoteNonce)]);
        var body = ComposeFor(To((int)member), introduction, 772, [(uint)id, 1, 10, 255, confirmed.Contains((uint)id) ? 0 : -1, 0]);
        Queued?.Invoke(0x11, body);
        channel.Queue(0x11, GamePacking.Literal(body));
    }

    private void Confirm(uint id)
    {
        if (!joined) { if (!heldConfirmations.Contains(id)) heldConfirmations.Add(id); return; }
        if (confirmed.Add(id)) Object(id, 3, 10, 255, 0, types.GetValueOrDefault(id));
    }

    private void Handle(byte op, byte[] body)
    {
        if ((op & 3) == 3 && body is [2, ..]) return;
        object?[] v;
        try
        {
            var p = 0;
            if (Pack.Read(body, ref p) is not object?[] items) return;
            v = items;
        }
        catch (Exception error) when (error is FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            log($"unreadable message op {op:x2}: {error.Message}");
            return;
        }
        if (v is [object?[] from, ..]) { Relayed(from, v[1..]); return; }
        if ((op & 0x40) != 0) return;
        if (v.Length < 2 || v[0] is not long idValue || v[1] is not long code) return;
        var id = (uint)idValue;
        if (id == Hello) return;
        if ((op & 0x20) != 0) Event(id, (uint)code, v);
        else if (spawners.TryGetValue(id, out var slot) && code is 11 or 12 && v.Length > 2) Spawner(slot, v);
        else if (code is 74) Move(id, v);
        else ObjectState(id, code, v);
    }

    private void ObjectState(uint id, long code, object?[] v)
    {
        switch (code)
        {
            case 2 when v.Length >= 6:
                lastObject = now;
                types[id] = (uint)(v[5] as long? ?? 0);
                if (ownObjects.Contains(id)) { if (announced.Add(id)) Object(id, 5, 0); }
                else if (announced.Contains(id)) Confirm(id);
                else if ((spawners.ContainsKey(id) || id == SharedSpawner) && !spawnersOpen) heldSpawners.Add(id);
                else Announce(id);
                break;
            case 1 when v.Length >= 6:
                lastObject = now;
                types[id] = (uint)(v[5] as long? ?? 0);
                if (!ownObjects.Contains(id)) Confirm(id);
                break;
            case 10:
                lastObject = now;
                if (opened.Add(id) && v.Length > 2 && v[2] is not object?[])
                    Object(id, 17, Mask125.Contains(id) || ownObjects.Contains(id) ? 127 & ~(1 << index) : Mask253.Contains(id) ? 255 & ~(1 << index) : 127);
                break;
            case 5 when v.Length > 2 && v[2] is long state && state is 0 or 3 or 4:
                Object(id, 5, state);
                foreach (var set in new[] { announced, confirmed, opened }) set.Remove(id);
                if (state == 0) break;
                if (state == 4 && resultsAt >= 0 && lobbyAt < 0 && now - resultsAt > 5000) lobbyAt = now;
                actors.Remove(id);
                if (Own?.ObjectId == id) Lost();
                break;
        }
    }

    private void Lost()
    {
        Own = null;
        log("our character left the world; waiting for the respawn");
    }

    private void Spawner(int slot, object?[] v)
    {
        while (v.Length > 2 && v[1] is 12L)
        {
            var removed = v[2] as long? ?? 0;
            foreach (var gone in actors.Values.Where(a => a.Slot == slot && a.Generation <= removed).ToArray())
            {
                actors.Remove(gone.ObjectId);
                if (Own == gone) Lost();
            }
            v = v.Length > 4 ? [v[0], .. v[4..]] : [];
        }
        if (v.Length < 8 || v[1] is not 11L || v[4] is not string prefab || v[6] is not string objectName || !objectName.StartsWith("obj_")
            || v[5] is not object?[] { Length: > 0 } place || place[0] is not object?[] { Length: 3 } xyz) return;
        var generation = v[2] as long? ?? 0;
        var actor = new Actor
        {
            Slot = slot, Generation = generation, Prefab = prefab, ObjectId = NetId.Object("RGO", objectName),
            Position = new((float)Number(xyz[0]), (float)Number(xyz[1]), (float)Number(xyz[2])), MovedAt = now, SpawnedAt = now,
            ProtectedUntil = now + Actor.SpawnProtection(prefab.Contains("/BOW/"), addOns.GetValueOrDefault((slot, CreatureGuard))),
            Tougher = Survivor.HealthBonus(prefab.Contains("/BOW/"), addOns.GetValueOrDefault((slot, (int)(prefab.Contains("/BOW/") ? Coin.CreatureHealth : Coin.Health)))),
            Lasting = addOns.GetValueOrDefault((slot, (int)Coin.CreatureTime)), Keeping = addOns.GetValueOrDefault((slot, (int)Coin.CreatureMinimum)),
            Heading = place is [_, object?[] { Length: 4 } q] ? 2 * MathF.Atan2((float)Number(q[1]), (float)Number(q[3])) : 0
        };
        actor.Base = actor.Position;
        foreach (var old in actors.Values.Where(a => a.Slot == slot).ToArray()) actors.Remove(old.ObjectId);
        actors[actor.ObjectId] = actor;
        if (!played.Add(slot) && !killed.Remove(slot)) Board.Died(slot);
        log($"slot {slot} spawned as {Path.GetFileNameWithoutExtension(prefab)} at {actor.Position}, protected for {(actor.ProtectedUntil - now) / 1000} s");
        if (slot != index) return;
        Own = actor;
        commandTarget = NetId.Object("RPC", objectName);
        Spawned?.Invoke(actor);
    }

    private static double Number(object? v) => v switch { double d => d, long l => l, _ => 0 };

    private void Move(uint id, object?[] v)
    {
        if (!actors.TryGetValue(id, out var actor) || actor.Slot == index) return;
        if (actor.Alive && Died(actor, v))
        {
            actor.Alive = false;
            log($"slot {actor.Slot} is down");
        }
        if (!actor.Creature && addOns.TryGetValue((actor.Slot, HealGuard), out var level) && now - healedAt.GetValueOrDefault(id, -100000) > 5000
            && States(v).Contains(HealState))
        {
            healedAt[id] = now;
            actor.ProtectedUntil = Math.Max(actor.ProtectedUntil, now + 1500 + Math.Min(level, 3) * 500);
            log($"slot {actor.Slot} has healed itself, protected for {(actor.ProtectedUntil - now) / 1000f:0.0} s");
        }
        for (var i = 3; i + 2 < v.Length; i++)
        {
            Vec3? position = null;
            object? turn = null;
            if (v[i] is 23L && v[i + 1] is long or ulong)
            {
                var packed = v[i + 1] is long l ? (ulong)l : (ulong)v[i + 1]!;
                if (packed < 1UL << 40) continue;
                (position, turn) = (actor.Base = Vec3.FromSync(packed), v[i + 2]);
            }
            else if (v[i] is 36L or 37L && v[i + 1] is 10L && v[i + 2] is object?[] delta && Vec3.FromDelta(delta) is { } offset)
                (position, turn) = (actor.Base + offset, v.ElementAtOrDefault(v[i] is 37L ? i + 3 : i + 4));
            if (position is not { } p) continue;
            if (turn is long packedTurn) actor.Heading = Turned(packedTurn);
            var elapsed = now - actor.MovedAt;
            if (elapsed is > 0 and < 1000) actor.Velocity = (p - actor.Position) * (1000f / elapsed) * 0.5f + actor.Velocity * 0.5f;
            else if (elapsed >= 1000) actor.Velocity = default;
            if (actor.Velocity.Length > 12) actor.Velocity = default;
            actor.Moved(p, now);
            break;
        }
        Laid(actor, v);
    }

    private static float Turned(long packed) => Angle.Wrap((packed / 1625 % 1625 - 812) * MathF.Tau / 1625);

    private void Laid(Actor actor, object?[] v)
    {
        for (var i = 3; i + 2 < v.Length; i++)
        {
            if (v[i] is not 45L || v[i + 1] is not 56L || v[i + 2] is not long word || word is < 0 or > uint.MaxValue || actor.Shell == word) continue;
            actor.Shell = (uint)word;
            if (word >> 16 != LandmineShell) return;
            if (mines.Where(m => m.Slot == actor.Slot).ToArray() is { Length: >= Mine.Most } old) mines.Remove(old[0]);
            mines.Add(new(actor.Slot, Mine.Laid(actor.Position, now - actor.MovedAt > 250 ? default : actor.Velocity, actor.Heading)));
            log($"slot {actor.Slot} has put a landmine at {mines[^1].Place}");
            return;
        }
    }

    private void Gone(long attacker, long victim, long weapon, Vec3 place)
    {
        var own = (weapon & 0xffff) == LandmineWeapon;
        if (own && blast.Slot == attacker && now - blast.At < 100) return;
        if (own) blast = (attacker, now);
        else if (victim != -1) return;
        if (mines.Where(m => !own || m.Slot == attacker).MinBy(m => (m.Place - place).Length) is not { } mine || (mine.Place - place).Length > (own ? Mine.Blast + 1 : 1)) return;
        mines.Remove(mine);
        log($"the landmine of slot {mine.Slot} is gone");
    }

    private bool Died(Actor actor, object?[] v)
    {
        if (actor.Creature && now - actor.SpawnedAt > 1000 && v is [_, _, _, 19L, false, true, ..]) return true;
        return States(v).Any(DeathStates.Contains);
    }

    private static IEnumerable<long> States(object?[] v)
    {
        for (var i = 3; i + 1 < v.Length; i++)
            if (v[i] is 38L && v[i + 1] is object?[] states)
                foreach (var state in states) if (state is long s) yield return s;
    }

    private void AddOns(long member, object?[] list)
    {
        foreach (var old in addOns.Keys.Where(k => k.Slot == member).ToArray()) addOns.Remove(old);
        foreach (var entry in list)
            if (entry is object?[] { Length: > 2 } a && a[1] is long tag and > 0 && a[2] is long level and > 0) addOns[(member, tag)] = (int)level;
    }

    private void Event(uint target, uint message, object?[] v)
    {
        long Arg(int i) => v.Length > i + 2 && v[i + 2] is long n ? n : -1;
        if (target == Session && message == PlayerJoin)
        {
            log($"player in the match: {(v.Length > 4 ? v[4] : "?")}");
            if (v[^1] is long member && member == index) Registered = true;
            if (!spawnersOpen && !timers.Any(t => t.Run == OpenSpawners)) { After(470, OpenSpawners); After(600, WaitInLobby); }
        }
        else if (target == Session && message == ReadyProgress && Arg(1) == 0) Phase(Arg(0));
        else if (target == Session && message == AllAbilities && v.Length > 3 && v[3] is object?[] list) AddOns(Arg(0), list);
        else if (target == Events && message == StartGame) StartMatch(Arg(0));
        else if (target == Events && message == Stage) Lobby(Arg(0), Arg(1));
        else if (target == Session && message == PrivateReady && Arg(1) == index) readyHeard = v[2] is true;
        else if (target == Events && message == CountDown) log("countdown started");
        else if (target == Session && message == DataCheck) { dataSeen = true; dataAt = now; }
        else if (target == Events && message == CountDownEnd && !Fighting)
        {
            Fighting = true;
            log("fight!");
            After(200, Synchronize);
            After(450, Synchronize);
        }
        else if (target == Events && message is FinalState or ResultState && finished.Add(message))
        {
            if (message == ResultState) (Fighting, resultsAt) = (false, now);
            EndsAt = message == FinalState ? now + LastMinute : -1;
            log(message == FinalState ? "the last minute starts" : $"the host shows the results; by our count {Board.Score(index)} points, place {Board.Place(index) + 1}");
            After(200, Synchronize);
            After(450, Synchronize);
            if (message == ResultState) After(1900, Synchronize);
        }
        else if (target == Events && message == Dead) Death(v);
        else if (target == Events && message == Kill)
        {
            var (by, whom) = ((int)Arg(0), (int)Arg(1));
            if (by < 0 || whom < 0 || by == whom) return;
            killed.Add(whom);
            var beast = actors.Values.FirstOrDefault(a => a.Slot == by && a.Creature);
            var grab = beast is null || actors.Values.Any(a => a.Slot == whom && a.Creature) ? null : Form.Of(beast.Prefab).Abilities.FirstOrDefault(a => a.Weapon > 0 && a.Weapon == Arg(4));
            if (grab is not null) beast!.ProtectedUntil = Math.Max(beast.ProtectedUntil, now + grab.Guarded);
            Board.Killed(by, beast is null ? 0 : Form.Of(beast.Prefab).Rank, whom, grab is not null);
        }
        else if (message == Damage && v.Length > 7 && v[2] is long damage && v[6] is long attacker && v[7] is long victim)
        {
            if (actors.Values.FirstOrDefault(a => a.Slot == victim && a.Alive) is { } hurt && !hurt.Protected(now)) { hurt.Fade(now); hurt.Taken += (int)damage; }
            if (mines.Count > 0 && v.Length > 12 && v[3] is byte[] { Length: >= 12 } at && v[12] is long weapon)
                Gone(attacker, victim, weapon, new(BitConverter.ToSingle(at, 0), BitConverter.ToSingle(at, 4), BitConverter.ToSingle(at, 8)));
            Hit?.Invoke((int)attacker, (int)victim, (int)damage);
        }
        else if (message == ItemChanged && target == ItemManager)
        {
            if (Arg(1) is >= 0 and var spot && Arg(0) is >= 0 and var what) items[(int)spot] = (int)what;
        }
        else if (target == itemTarget && message == ItemTaken)
        {
            if (Arg(0) >> 24 == 0x53) Armed?.Invoke((int)(Arg(0) & 0xffff));
            else if (Kind(Arg(0)) is var taken and not Item.None) Received?.Invoke(taken);
        }
        else if (target == itemTarget && message == ItemFull) { if (Kind(Arg(0)) is var refused and not Item.None) Refused?.Invoke(refused); }
        else if (Own is not null && target == commandTarget) OwnEvent(message, v, Arg);
        else if (target == Events && message == HostLeft && resultsAt >= 0) log(openMatch ? "the match is over" : "the match is over; staying in the lobby");
        else if (target == Events && message == HostLeft)
        {
            log("the host left the match");
            Rpc(Events, HostLeftReply, index);
            Rpc(Events, ModeSync, index);
            Ended = true;
        }
    }

    private void Lobby(long stage, long ready)
    {
        log($"lobby: stage {stage}, ready members {Convert.ToString(ready, 2)}");
        if (resultsAt >= 0 && lobbyAt < 0 && now - resultsAt > 5000) lobbyAt = now;
        if (index < 8 && now - readyAskedAt > 1000 && (ready >> index & 1) == 0) readyHeard = false;
    }

    private static Item Kind(long item) => item switch
    {
        VirusCapsule => Item.Virus, GreenHerb => Item.Herb, RifleAmmo or AmmoBox => Item.Ammo, _ => Item.None
    };

    private void OwnEvent(uint message, object?[] v, Func<int, long> arg)
    {
        switch (message)
        {
            case OwnDamage when arg(3) >= 0:
                Health?.Invoke((int)arg(3));
                if (arg(3) > 0 && Stun.Of(arg(0), v.Length > 4 ? Number(v[4]) : 0) is { } stun) Struck?.Invoke(stun);
                break;
            case AdjustAmmo when (arg(0) & 0xffff) is var type && (type == Who.Primary.Type || type == Who.Sidearm.Type):
                var (word, exact) = (arg(0), (arg(0) & 0x20000) != 0);
                Magazine?.Invoke(type == Who.Sidearm.Type, exact, (int)(word >> 24) * (exact || (word & 0x10000) != 0 ? 1 : -1));
                break;
            case ItemCount when arg(1) >= 0:
                if (arg(0) == Who.Primary.Ammunition) Reserve?.Invoke((int)arg(1));
                else if (countedItems.Add(arg(0))) log($"the host counts {arg(1)} of item 0x{arg(0):x} for {Who.Name}");
                break;
            case Grapple when arg(1) == 2010: Executing?.Invoke(); break;
            case Reaction when arg(3) < DeathReaction && v.Length > 2 && v[2] is byte[] { Length: >= 12 } place:
                Staggered?.Invoke(new(BitConverter.ToSingle(place, 0), BitConverter.ToSingle(place, 4), BitConverter.ToSingle(place, 8)), Stun.OfCreature(arg(3), Form.Of(Own!.Prefab).Name));
                break;
        }
    }

    private void Synchronize() { if (!Ended) Rpc(Events, ModeSync, index); }

    private void Phase(long phase)
    {
        log($"host is at start phase {phase}");
        switch (phase)
        {
            case 1: hostLoaded = true; break;
            case 3:
                phaseThreeAt = now;
                After(180, () => Rpc(Session, Abilities, index,
                    Who.Coins.Select((c, i) => (object?)new object?[] { Ability, (int)c.Kind, c.Level, (int)index, i }).ToArray()));
                break;
            case 4:
                After(190, () => Progress(4));
                After(500, Synchronize);
                break;
        }
    }

    private void Death(object?[] v)
    {
        if (v.Length < 15 || v[3] is not long killer || v[13] is not long victim) return;
        log(killer == victim ? victim == index ? "we died without an attacker" : $"slot {victim} died without an attacker" : victim == index ? $"we were killed by slot {killer}" : killer == index ? $"we killed slot {victim}" : $"slot {killer} killed slot {victim}");
        foreach (var actor in actors.Values.Where(a => a.Slot == victim)) actor.Alive = false;
    }
}
