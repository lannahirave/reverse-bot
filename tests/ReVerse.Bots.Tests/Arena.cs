using System.Diagnostics;

namespace ReVerse.Bots;

internal sealed partial class Arena
{
    private const int Tick = 16;

    private sealed class Shape
    {
        public int Lives, Kills, Points;
        public long Time, Damage, Open, Loading, Skill, Fired;
    }

    private sealed class Member(Arena arena, int slot) : IWorld
    {
        public IEnumerable<Actor> Actors => arena.members.Where(m => m.Own is not null).Select(m => m.Own!);
        public Actor? Own { get; set; }
        public int OwnSlot => slot;
        public bool Fighting => arena.now > 1500;
        public bool Ended => false;
        public long EndsAt => arena.end - arena.now <= 60000 ? arena.end : -1;
        public IReadOnlyDictionary<int, int> Items => arena.items;
        public IReadOnlyList<Mine> Mines => arena.mines;
        public Scoreboard Board => arena.board;
        public event Action<Actor>? Spawned;
        public event Action<int, int, int>? Hit;
        public event Action<Item>? Received, Refused;
        public event Action<int>? Armed;
        public event Action<int>? Health;
        public event Action<bool, bool, int>? Magazine;
        public event Action<int>? Reserve;
        public event Action<Vec3, int>? Staggered;
        public event Action<Stun>? Struck;
        public event Action? Executing;
        public event Action? MatchOver { add { } remove { } }

        public required Brain Brain { get; set; }
        public bool Measured;
        public bool Tried;
        public Points Won;
        public readonly Shape[] Shapes = [new(), new(), new()];
        public Shape Now => Shapes[Form is null ? 0 : Form.Rank == 1 ? 1 : 2];
        public readonly Dictionary<string, Shape> Plays = [];
        public Shape? Play => Form is not null ? null : Plays.TryGetValue(Who.Name, out var play) ? play : Plays[Who.Name] = new();
        public int Lost, BestStreak, Choices, Valued;
        public int Guard;
        public bool RollLoads;
        public Heavy? Heavy, Spare;
        public readonly List<int> Waited = [];
        public long HeavyAt = -1;
        public Actor? Foe;
        public long FoeAt, FoeSeen;
        public readonly Dictionary<int, long> Shelves = [];
        public Member? Awaited;
        public long AwaitedAt;
        public bool Ready;
        public readonly List<int> Waits = [];
        public int Ignored;
        public int Life, Rounds, Carried, Capsules, Kills, Deaths, Shots, Hits, Empty, Dodges, Pistol;
        public bool Sidearm;
        public long DrawnAt;
        public float Left, Full, Energy;
        public int Action;
        public long AttackAt = -1, PressedAt, Raised, EnergyAt, StaminaAt;
        public float Stamina;
        public Survivor Who = Survivor.Jill;
        public Vec3 Before;
        public float Faced, RollSum, RollShort = 99, RollMost;
        public int Rolls;
        public int[] Walls = [];
        public int Level;
        public long SawAt = -1, BlankAt;
        public readonly List<int> First = [];
        public bool Dual, Changed;
        public int Pair;
        public long DualAt, PairLoadAt = -1, BlowAt = -10000, RollAt = -10000;
        public Vec3 RollFrom;
        public float RollBody, RollLength;
        public readonly long[] SkillAt = new long[2];
        public ushort Skills;
        public uint Shell, ShellBefore;
        public long StanceAt = -1, DartAt, RunUntil;
        public long AimedUntil, HookUntil, DecoyAt = -1;
        public long HeldFrom, HeldAt = -100000;
        public int DecoySpot;
        public int Darts, DartHits;
        public bool Loading;
        public int LoadKeys;
        public Trigger Trigger;
        public UserCommand? Command;
        public Goal Goal;
        public readonly Dictionary<Ability, long> UsedAt = [];
        public Ability? Doing;
        public int Blow;
        public bool Jogged;
        public long StunnedUntil, ReadyAt;
        public long StunnedAt, RiseAt, CoughUntil;
        public float Looking, Pace;
        public long DazedUntil;
        public bool Tough => Form is null && (Who.First.Kind == SkillKind.Armor && (Skills & 1) != 0 || Who.Second.Kind == SkillKind.Armor && (Skills & 0x10) != 0);
        public long ThrownAt = -10000, SpawnAt, BornAt, DodgedAt = -10000, BusyUntil, HeldUntil, HeldFor, ReloadAt = -1, WalkSince, StillSince, SentAt;
        public long SafeUntil => arena.now - DodgedAt is >= 280 and < 740 ? DodgedAt + 740 : 0;
        public ushort Word;
        public byte TriggerId;
        public int Fire = -1;
        public Vec3 Last, Still;
        public Form? Form;
        public long Moved;
        public readonly Dictionary<string, int> Counts = [];
        public readonly Dictionary<string, long> States = [];
        public void Count(string what, int by = 1) => Counts[what] = Counts.GetValueOrDefault(what) + by;

        public void Spawn(Actor actor) { Own = actor; Spawned?.Invoke(actor); }
        public void Tell(int attacker, int victim, int damage) => Hit?.Invoke(attacker, victim, damage);
        public void Take(Item item) { Count(item.ToString()); Received?.Invoke(item); }
        public void Arm(Heavy? heavy) { if (Heavy is null) Heavy = heavy; else { Spare = heavy; Count("second super weapons"); } Count("super weapons"); Armed?.Invoke(heavy?.Type ?? 0x7202); }
        public void Refuse(Item item) => Refused?.Invoke(item);
        public void Tell(int health) => Health?.Invoke(health);
        public void Correct() => Magazine?.Invoke(Sidearm, true, Sidearm ? Pistol : Rounds);
        public void TakeBack(int rounds) => Magazine?.Invoke(Sidearm, false, -rounds);
        public void Carry(int rounds) => Reserve?.Invoke(rounds);
        public void Throw(Vec3 place, int time) => Staggered?.Invoke(place, time);
        public void Strike(Stun stun) => Struck?.Invoke(stun);
        public void Execute() => Executing?.Invoke();
    }

    private readonly NavMap map;
    private readonly Member[] members;
    private readonly Random random;
    private readonly Dictionary<int, int> items = [];
    private readonly Supply supply;
    private readonly Dictionary<int, Member> fakes = [];
    private readonly List<(long At, Action Run)> timers = [];
    private readonly List<Mine> mines = [];
    private readonly Dictionary<Mine, (Vec3 Place, long At)> laid = [];
    private readonly Dictionary<string, (int Count, string Example)> faults = [];
    private readonly Scoreboard board = new();
    private readonly bool verbose;
    private readonly TextWriter output;
    private long now, end = long.MaxValue;

    private readonly Survivor[] characters;
    public static bool Humans { get; set; }
    public static Survivor? Focus { get; set; }

    public Arena(NavMap map, int skill, int bots, int seed, bool verbose, Survivor[]? characters, TextWriter output, int versus = -1, string? tried = null, int side = 1)
    {
        (this.map, this.verbose, this.output, random) = (map, verbose, output, new Random(seed));
        this.characters = characters ?? [Survivor.Jill];
        members = new Member[bots];
        for (var i = 0; i < bots; i++)
        {
            var slot = i;
            var member = members[i] = new Member(this, i) { Brain = null!, Walls = new int[bots + map.Items.Length], Guard = i % 2 == 0 ? 0 : 1 + i / 2 % 3, Level = versus >= 0 && i % 2 == side ? versus : skill, Measured = Focus is null || i % 4 < 2, Tried = tried is not null && (versus >= 0 ? i % 2 != side : i % (Focus is null ? 2 : 4) == side) };
            member.Brain = new Brain(member, [map], member.Level, seed * 100 + i, text => { if (verbose) output.WriteLine($"{now / 1000f,8:0.00} [{slot}] {text}"); }, member.Tried ? Changed(Skill.Level(member.Level), tried!.Split('|')[0]) : tried?.Split('|') is [_, var rest] ? Changed(Skill.Level(member.Level), rest) : null);
        }
        supply = new Supply(map.Name);
    }

    private void Fault(string what, Member m, string detail)
    {
        var (count, example) = faults.GetValueOrDefault(what);
        faults[what] = (count + 1, example ?? $"{now / 1000f:0.00} slot {m.OwnSlot} {m.Own?.Prefab.Split('/')[^1]} '{m.Brain.State}' at {m.Last}: {detail}");
        if (verbose) output.WriteLine($"{now / 1000f,8:0.00} FAULT [{m.OwnSlot}] {what}: {detail}");
    }

    public int Run(int seconds)
    {
        var (thinking, commands) = Play(seconds);
        return Report(seconds, thinking, commands);
    }

    private (TimeSpan Thinking, long Commands) Play(int seconds)
    {
        foreach (var m in members) Spawn(m);
        var thinking = new Stopwatch();
        var commands = 0L;
        end = seconds * 1000L;
        for (now = 0; now < seconds * 1000L; now += 8)
        {
            foreach (var timer in timers.Where(t => t.At <= now).ToArray()) { timers.Remove(timer); timer.Run(); }
            foreach (var mine in mines.ToArray())
                if (now - laid[mine].At > 500 && members.FirstOrDefault(m => m.OwnSlot != mine.Slot && m.Own is { Alive: true } && now >= m.SafeUntil && (m.Last - laid[mine].Place).Length < 1.2f) is { } victim)
                { victim.Count("mines stepped on"); Explode(mine); }
            foreach (var o in members)
                if (o.Own is { Alive: true } own && own.ProtectedUntil <= now && own.ProtectedUntil > now - 8 && now > 2000)
                    foreach (var m in members)
                        if (m != o && m.Own is { Alive: true } && m.Form is null && Seen(m, o) && m.ReloadAt < 0 && now - m.DrawnAt > 1000 && m.Rounds > 0 && now - m.ThrownAt > 600
                            && !members.Any(e => e != m && e != o && e.Own is { Alive: true } && Seen(m, e)))
                            (m.Awaited, m.AwaitedAt, m.Ready) = (o, now, m.Brain.Goal.Contact?.Actor == own);
            foreach (var m in members)
                if (m.Awaited is { } awaited)
                    if (m.Own is not { Alive: true } || awaited.Own is not { Alive: true } || !Seen(m, awaited)) m.Awaited = null;
                    else if (now - m.AwaitedAt > 2000)
                    {
                        m.Ignored++;
                        m.Awaited = null;
                        if (verbose) output.WriteLine($"{now / 1000f,8:0.00} [{m.OwnSlot}] did not shoot at {awaited.OwnSlot}, whose protection ended 2 s ago {(m.Last - awaited.Last).Flat:0.0} m away: {m.Brain.State}, {m.Brain.Goal.Goal} {m.Brain.Goal.Contact?.Actor.Slot}, chosen before: {m.Ready}");
                    }
            supply.Update(now, members.Sum(m => m.Capsules), items, random);
            foreach (var m in members)
            {
                if (m.Own is null && m.SpawnAt > 0 && now >= m.SpawnAt) Spawn(m);
                thinking.Start();
                var command = m.Brain.Think(now);
                thinking.Stop();
                if (command is null || m.Own is null) continue;
                if (!m.Own.Alive) { Dead(m, command); continue; }
                m.Now.Time += now - m.SentAt;
                if (m.Play is { } play)
                {
                    var passed = now - m.SentAt;
                    play.Time += passed;
                    if (members.Any(o => o != m && o.Own is { Alive: true } own && !own.Protected(now) && Seen(m, o)))
                    {
                        play.Open += passed;
                        if (m.Brain.Hands.Reloading(now)) play.Loading += passed;
                        else if (m.Brain.Hands.Busy(now)) play.Skill += passed;
                        else if (now - m.AttackAt < 450) play.Fired += passed;
                    }
                }
                commands++;
                Check(m, command);
                if (m.Own is { Alive: true }) Play(m, command);
                if (m.Form is null) Roll(m, command);
                (m.Before, m.Faced) = (command.Position, command.Facing);
            }
        }
        return (thinking.Elapsed, commands);
    }

    private int Report(int seconds, TimeSpan thinking, long commands)
    {
        output.WriteLine($"{map.Name}: {members.Length} bots, {seconds} s played, {commands} commands, {thinking.TotalMilliseconds * 1000 / Math.Max(1, commands):0} us each");
        foreach (var m in members)
        {
            output.WriteLine($"  slot {m.OwnSlot} ({m.Brain.Temper}): {board.Score(m.OwnSlot)} points, {m.Kills} kills, {m.Deaths} deaths, {m.Shots} shots, {m.Hits} hits, {m.Dodges} dodges, {m.Brain.Motor.Stalls} replans, " +
                $"walked {m.Moved / 1000} m; " + string.Join(", ", m.Counts.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}")));
            var total = Math.Max(1, m.States.Values.Sum());
            output.WriteLine($"      points: {m.Won.Base} kills, {m.Won.Revenge} revenge, {m.Won.Shutdown} ended streaks, {m.Won.Place} leaders, {m.Won.Grab} grabs, -{m.Lost} deaths; best streak {m.BestStreak}");
            output.WriteLine("      " + string.Join(", ", m.States.Where(s => s.Value * 100 / total > 0).OrderByDescending(s => s.Value).Select(s => $"{s.Key} {s.Value * 100 / total}%")));
        }
        if (members.Select(m => m.Level).Distinct().Count() > 1)
            foreach (var level in members.GroupBy(m => m.Level))
                output.WriteLine($"  level {level.Key}: {level.Average(m => board.Score(m.OwnSlot)):0} points on average, {level.Sum(m => m.Kills)} kills, {level.Sum(m => m.Deaths)} deaths");
        if (members.SelectMany(m => m.First).Order().ToArray() is { Length: > 0 } first)
            output.WriteLine($"  first shot: {first[first.Length / 2]} ms after an enemy came into the open (half of {first.Length}), the fastest tenth {first[first.Length / 10]} ms");
        if (members.SelectMany(m => m.Waits).Order().ToArray() is { Length: > 0 } waits)
            output.WriteLine($"  protection over in the open: {waits.Length} shot at, half of them within {waits[waits.Length / 2]} ms, nine in ten within {waits[waits.Length * 9 / 10]} ms; {members.Sum(m => m.Ignored)} not within 2 s");
        if (members.SelectMany(m => m.Waited).Order().ToArray() is { Length: > 0 } waited)
            output.WriteLine($"  super weapons fired {waited[waited.Length / 10]}, {waited[waited.Length / 2]}, {waited[waited.Length * 9 / 10]} ms after the enemy came into view (tenth, half, nine tenths of {waited.Length})");
        if (members.Sum(m => m.Rolls) is var rolls and > 0) output.WriteLine($"  dodges: {rolls} measured, {members.Sum(m => m.RollSum) / rolls:0.00} m on average, {members.Min(m => m.RollShort):0.00} to {members.Max(m => m.RollMost):0.00}");
        foreach (var (what, (count, example)) in faults) output.WriteLine($"  FAULT {what}: {count} times, first: {example}");
        var stalls = members.Sum(m => m.Brain.Motor.Stalls);
        var good = faults.Count == 0 && members.Sum(m => m.Kills) > 0;
        output.WriteLine($"ARENA {(good ? "PASS" : "FAIL")} {map.Name}: {members.Sum(m => m.Kills)} kills, {faults.Sum(f => f.Value.Count)} faults, {stalls} replans");
        return good ? 0 : 1;
    }

    private static readonly string[][] Forms = [["FatMolded"], ["HunterGamma", "JackBaker", "Lycan"], ["Nemesis", "SuperTyrant"]];

    private void Spawn(Member m)
    {
        var creature = m.Life > 0 && m.Form is null && !Humans;
        var place = map.Spawns.OrderByDescending(s => members.Where(o => o.Own is not null && o != m).Select(o => (o.Last - s).Flat).DefaultIfEmpty(99).Min() + random.NextSingle() * 25).First();
        if (creature && map.Nearest(m.Last, 0.9f, map.Nearest(map.Spawns[0])) is >= 0 and var grave) place = map.Center(grave);
        if (!creature) m.Who = Focus is not null && m.Measured ? Focus : characters[random.Next(characters.Length)];
        var name = creature ? Forms[m.Capsules] is var f ? f[random.Next(f.Length)] : "" : m.Who.Prefab[0];
        m.Form = creature ? Form.Of(name) : null;
        m.Life++;
        m.Now.Lives++;
        if (m.Play is { } play) play.Lives++;
        (m.Full, m.Energy) = (m.Form is { } form ? form.Health * 1.3f : m.Who.FullHealth, 100);
        (m.Stamina, m.StaminaAt) = (m.Who.Stamina, now);
        (m.SkillAt[0], m.SkillAt[1]) = (now + m.Who.Recharge(0) / 2, now + m.Who.Recharge(1) / 2);
        m.Left = m.Full;
        (m.Pistol, m.Sidearm, m.DrawnAt) = (m.Who.Sidearm.Magazine, false, now - 5000);
        (m.AttackAt, m.Raised, m.EnergyAt, m.Trigger) = (-1, 0, now, Trigger.None);
        m.Action++;
        m.UsedAt.Clear();
        (m.Rounds, m.Carried, m.Word, m.TriggerId, m.Fire, m.ReloadAt, m.BusyUntil, m.HeldUntil) = (m.Who.Primary.Magazine, m.Who.Reserve, 0, 0, -1, -1, 0, 0);
        (m.Doing, m.StunnedUntil, m.ReadyAt, m.RiseAt, m.CoughUntil) = (null, 0, 0, 0, 0);
        (m.Dual, m.Changed, m.DualAt, m.PairLoadAt) = (false, true, -100000, -1);
        (m.AimedUntil, m.HookUntil, m.DecoyAt, m.RollLoads, m.DazedUntil) = (0, 0, -1, false, 0);
        (m.Heavy, m.Spare, m.HeavyAt) = (null, null, -1);
        (m.Skills, m.Shell, m.StanceAt, m.Darts, m.DartHits, m.RunUntil) = (0, 0, -1, 0, 0, 0);
        if (!creature) m.Capsules = 0;
        (m.BornAt, m.WalkSince, m.StillSince, m.SentAt, m.Last, m.Still) = (now, now, now, now, place, place);
        m.Spawn(new Actor { Slot = m.OwnSlot, Generation = m.Life, Position = place, MovedAt = now, SpawnedAt = now,
            Lasting = m.Who.Coins.FirstOrDefault(c => c.Kind == Coin.CreatureTime).Level, Keeping = m.Who.Coins.FirstOrDefault(c => c.Kind == Coin.CreatureMinimum).Level,
            ProtectedUntil = now + Actor.SpawnProtection(creature, m.Guard), Tougher = (int)MathF.Round(m.Full * 100 / (creature ? m.Form!.Health : m.Who.Health)) - 100,
            Prefab = creature ? $"Character/BOW/{name}/Prefab/PREF_BOW_{name}.pfb" : $"Character/Player/{name}/Prefab/PREF_Pl_{name}.pfb" });
        if (verbose) output.WriteLine($"{now / 1000f,8:0.00} [{m.OwnSlot}] spawns as {name}");
    }

    private void Check(Member m, UserCommand c)
    {
        var seconds = Math.Max(1, now - m.SentAt) / 1000f;
        var step = (c.Position - m.Last).Flat; m.Looking = c.Look; m.Pace = step / seconds;
        if (now > m.BornAt && now - m.ThrownAt > 1500)
        {
            if (step > 11.5f * seconds + 0.03f) Fault("jump", m, $"{step:0.00} m in {seconds:0.000} s");
            var cell = map.Nearest(c.Position, 0.3f);
            if (cell < 0 || (map.Center(cell) - c.Position).Flat > 0.55f || now - m.BornAt > 1500 && MathF.Abs(map.Center(cell).Y - c.Position.Y) > 0.6f) Fault("off the floor", m, $"{c.Position}");
        }
        var state = m.Brain.State;
        m.States[state] = m.States.GetValueOrDefault(state) + now - m.SentAt;
        if (m.Goal == Goal.Reload && m.Brain.Goal.Goal != Goal.Reload) m.StillSince = Math.Max(m.StillSince, now);
        m.Goal = m.Brain.Goal.Goal;
        if ((c.Position - m.Still).Flat > 0.5f || now < 2000) (m.Still, m.StillSince) = (c.Position, Math.Max(m.StillSince, now));
        else if (now - m.StillSince > (m.Form is not null || m.Brain.Goal.Goal == Goal.Reload ? 8000 : 4000)) { Fault("stands around", m, $"goal {m.Brain.Goal.Goal} {m.Brain.Goal.Spot}, {m.Brain.Motor}"); m.StillSince = now; }

        if (m.Form is { } form)
        {
            var word = c.CreatureActions;
            var (was, sub) = (m.Word, word & 0x7f00);
            if (word != was) { if ((was & 0x7f00) != sub) { Walked(m, was, word, form); m.WalkSince = now; } }
            else if (sub == 0x200 && now - m.WalkSince > 1100) { Fault("slides in the walk start", m, $"{now - m.WalkSince} ms"); m.WalkSince = now; }
            if (now - m.BornAt < 1300 && (word != 0 || step > 0.01f)) Fault("acts during the transformation", m, $"{word:x}");
            if ((word & 0x600) != 0 && now < m.StunnedUntil - 40) Fault("walks while it is thrown", m, $"{m.StunnedUntil - now} ms");
            if ((word & 0x600) != 0 && (word & 0x34) == 0 && now < m.BusyUntil - 40 && m.Doing is { Walking: false }) Fault("walks during an attack", m, $"{m.Doing.Name}, {m.BusyUntil - now} ms");
            if (now < m.HeldUntil - 40 && step / seconds > 0.6f) Fault("moves during an execution", m, $"{step / seconds:0.0} m/s, {m.HeldUntil - now} ms left");
            if (word == 0 && (now > m.BusyUntil || now < m.StunnedUntil) && now - m.ThrownAt > 100 && step / seconds > 0.6f) Fault("slides without walking", m, $"{step / seconds:0.0} m/s");
        }
        m.Moved += (long)(step * 1000);
        if (m.Own is { } own && now - own.MovedAt >= 100 && step >= 0)
        {
            var elapsed = now - own.MovedAt;
            own.Heading = c.Facing;
            if ((c.Position - own.Position).Length > 0.002f)
            {
                own.Velocity = elapsed < 1000 ? (c.Position - own.Position) * (1000f / elapsed) * 0.5f + own.Velocity * 0.5f : default;
                own.Moved(c.Position, now);
            }
        }
        (m.Last, m.SentAt) = (c.Position, now);
    }

    private void Dead(Member m, UserCommand c)
    {
        if (c.Trigger != Trigger.None || c.CreatureActions != 0 || c.Hold || c.MovePower != 0 || (c.Position - m.Last).Flat > 0.02f && now - m.ThrownAt > 1500)
            Fault("acts while dead", m, $"{c.Trigger} {c.CreatureActions:x} {(c.Position - m.Last).Flat:0.00} m");
        m.Last = c.Position;
    }

    private void Walked(Member m, ushort was, ushort word, Form form)
    {
        int from = was >> 8 & 0x7f, to = word >> 8 & 0x7f;
        var pressed = ((was | word) & 0x34) != 0;
        var good = to switch { 2 => from is 0 or 8 || pressed, 4 => from == 2 && now - m.WalkSince >= form.StartTime - 40,
            8 => from == 4 || from == 2 && now - m.WalkSince >= form.StartTime - 40, _ => from is 8 or 0 || pressed };
        if (!good) Fault("walk in the wrong order", m, $"{was:x4} -> {word:x4} after {now - m.WalkSince} ms");
    }

    private void Play(Member m, UserCommand c)
    {
        if (Skill.Level(m.Level).Ruthless) Keep(m);
        if (m.Form is { } form) { Creature(m, c, form); return; }
        var (pistolWord, rifleWord) = (0x100u | (uint)m.Who.Sidearm.Index, 0x200u | (uint)m.Who.Primary.Index);
        Dual(m, c);
        if (m.Dual) (pistolWord, rifleWord) = (0x20d, 0x20d);
        Down(m, c);
        States(m, c);
        Watch(m, c);
        if (c.SkillVersion != 0 && (c.TriggerId == m.TriggerId || c.Trigger is not (Trigger.Skill1 or Trigger.Skill2))) Fault("a skill's version without its key", m, $"{c.Trigger} {c.SkillVersion}");
        if (m.AimedUntil > now && !c.Hold && c.Trigger != Trigger.Dodge) { Fault("does not aim during a skill that needs it", m, $"{m.AimedUntil - now} ms left"); m.AimedUntil = 0; }
        var heavy = (c.WeaponSync >> 8 & 0xff) == 3;
        Heavies(m, c, heavy);
        if (c.WeaponSync != 0 && !heavy && (c.WeaponSync & 0xffff) is var word && word != pistolWord && word != rifleWord)
            Fault("a weapon the character does not carry", m, $"{word:x4} for {m.Who.Name}, the bot thinks {m.Brain.Hands.Who.Name}");
        if (!m.Dual && !heavy && c.WeaponSync != 0 && (c.WeaponSync & 0xffff) == pistolWord != m.Sidearm)
        {
            (m.Sidearm, m.DrawnAt, m.ReloadAt) = (!m.Sidearm, now, -1);
            m.Count(m.Sidearm ? "pistol drawn" : "rifle drawn");
        }
        if (m.RollLoads && now >= m.RollAt + 600) { if (m.Sidearm) { m.Pistol = m.Who.Sidearm.Magazine; m.Count("loaded by a dodge"); } m.RollLoads = false; }
        if (m.Sidearm && m.ReloadAt >= 0 && now >= m.ReloadAt) (m.Pistol, m.ReloadAt) = (m.Who.Sidearm.Magazine, -1);
        if (m.ReloadAt >= 0 && now >= m.ReloadAt)
        {
            var load = Math.Min(m.Who.Primary.Magazine - m.Rounds, m.Carried);
            (m.Rounds, m.Carried, m.ReloadAt) = (m.Rounds + load, m.Carried - load, -1);
        }
        if (m.ReloadAt < 0 && !m.Dual && !heavy && m.Darts == 0 && c.Trigger != Trigger.Reload && random.Next(400) == 0) m.Correct();
        var held = (int)(c.WeaponSync >> 24);
        if (c.WeaponSync != 0 && held > (m.Dual ? Hands.DualRounds : m.Sidearm ? m.Who.Sidearm.Magazine : m.Who.Primary.Magazine)) Fault("impossible magazine", m, $"{c.WeaponSync:x8}");
        if (c.Trigger == Trigger.Attack && !c.Hold) Fault("fires without aiming", m, "");
        if (c.TriggerId != m.TriggerId)
        {
            if (c.Trigger == Trigger.Attack)
            {
                if (m.Trigger == Trigger.Attack && !((Skill.Level(m.Level).Spray || m.Who.Name == "Lobo") && (m.Dual || !m.Sidearm))) Fault("automatic fire", m, $"skill {m.Level}");
                if (now - m.AttackAt < (m.Dual ? 145 : m.StanceAt >= 0 ? 60 : m.Sidearm ? 145 : 80)) Fault("fires too fast", m, $"{now - m.AttackAt} ms");
                m.AttackAt = now;
            }
            m.Trigger = c.Trigger;
            m.TriggerId = c.TriggerId;
            if (c.Trigger == Trigger.ChangeWeapon) m.Changed = true;
            if (heavy && c.Trigger is not (Trigger.None or Trigger.Attack or Trigger.ChangeWeapon or Trigger.Dodge)) Fault("does something else with a super weapon in the hand", m, $"{c.Trigger}");
            if (c.Trigger == Trigger.Reload && now - m.DrawnAt < 1000) Fault("reloads while drawing", m, "");
            if (c.Trigger == Trigger.Reload && m.Dual) { m.PairLoadAt = now + 1350; m.Count("pair reloads"); }
            else if (c.Trigger == Trigger.Reload) { m.ReloadAt = now + (m.Sidearm ? m.Who.Sidearm : m.Who.Primary).Load - 100; m.Count("reloads"); }
            if (verbose) output.WriteLine($"{now / 1000f,8:0.00} [{m.OwnSlot}] {c.Trigger} real {m.Rounds}+{m.Carried} word {c.WeaponSync >> 24} thinks {m.Brain.Hands.Rounds}+{m.Brain.Hands.Reserve}");
            if (c.Trigger == Trigger.Dodge)
            {
                m.AimedUntil = 0;
                if (now < m.HookUntil) Fault("dodges out of the arrow", m, $"{m.HookUntil - now} ms left");
                m.Stamina = Math.Min(m.Who.Stamina, m.Stamina + (now - m.StaminaAt) / (float)m.Who.Charge);
                m.StaminaAt = now;
                if (m.Stamina < 0.98f) Fault("dodges without stamina", m, $"{m.Stamina:0.00} points");
                m.Stamina -= 1;
                if (now - m.BlowAt < 400) Fault("dodges out of its own blow", m, $"{now - m.BlowAt} ms");
            }
            if (c.Trigger is Trigger.Skill1 or Trigger.Skill2 or Trigger.Skill1Upper or Trigger.Skill2Upper && !(c.Trigger == Trigger.Skill1Upper && m.Darts > 0 && m.AttackAt > m.DartAt)) UseSkill(m, c);
            if (c.Trigger == Trigger.Dodge)
            {
                var side = MathF.Abs(Angle.Wrap(c.MoveHeading - m.Faced)) / (MathF.PI / 2) % 1;
                (m.RollAt, m.RollFrom, m.RollBody, m.RollLength) = (now, m.Before, m.Faced, 5.28f * MathF.Sqrt((1 - side) * (1 - side) + side * side));
            }
            if (c.Trigger == Trigger.Dodge) { m.Dodges++; m.DecoyAt = -1; (m.DodgedAt, m.ReloadAt, m.PairLoadAt) = (now, -1, -1); m.RollLoads = m.Who.Name == "Claire" && m.Sidearm; }
            if (c.Trigger == Trigger.Attack && (int)(c.Spread >> 12 & 15) != m.Fire)
            {
                m.Fire = (int)(c.Spread >> 12 & 15);
                Shoot(m, c);
            }
        }
        if (m.DecoyAt >= 0 && now - m.DecoyAt >= 600)
        {
            var there = map.Items[m.DecoySpot].Position;
            if ((c.Aim - there).Length > 0.05f || (c.Position - there).Length > 1.6f) Fault("does not stay at the spot of its fake virus", m, $"{(c.Position - there).Length:0.0} m, aim {(c.Aim - there).Length:0.0} m off");
            else { (items[m.DecoySpot], fakes[m.DecoySpot]) = (IWorld.FakeVirus, m); supply.Taken(m.DecoySpot, now); m.Count("fake viruses put down"); }
            m.DecoyAt = -1;
        }
        for (var i = 0; i < map.Items.Length; i++)
        {
            var (kind, place) = map.Items[i];
            if (fakes.TryGetValue(i, out var owner))
            {
                if (owner == m || (place - c.Position).Length > 2) continue;
                fakes.Remove(i);
                items[i] = 0;
                owner.Count("fake virus hits");
                Damage(owner, m, 300, true);
                return;
            }
            if (items.GetValueOrDefault(i) == 0 || (place - c.Position).Flat > 0.95f || MathF.Abs(place.Y - c.Position.Y) > 1.7f) continue;
            if (items[i] > 21)
            {
                var found = Heavy.OfItem(items[i]);
                if (m.Spare is not null) continue;
                items[i] = 0;
                supply.Taken(i, now);
                m.Arm(found);
                continue;
            }
            if (kind == Item.Virus && m.Capsules == 2 || kind == Item.Herb && m.Left >= m.Full) { if (now % 800 < 16) m.Refuse(kind); continue; }
            items[i] = 0;
            supply.Taken(i, now);
            if (kind == Item.Virus) m.Capsules++;
            if (kind == Item.Herb) m.Left = Math.Min(m.Full, m.Left + 200);
            m.Take(kind);
            if (kind == Item.Ammo) { m.Carried = Math.Min(m.Carried + m.Who.Primary.Box, m.Who.Primary.Most); m.Carry(m.Carried); }
        }
    }

    private void Roll(Member m, UserCommand c)
    {
        var t = now - m.RollAt;
        if (t > 760 || now - m.ThrownAt < 1500) return;
        if (t < 735 && c.Intent is Intent.Idle && MathF.Abs(Angle.Wrap(c.Facing - m.RollBody)) > 0.01f) { Fault("turns during a dodge", m, $"{Angle.Wrap(c.Facing - m.RollBody):0.00} after {t} ms"); m.RollAt = -10000; return; }
        if (t < 735) return;
        var way = (c.Position - m.RollFrom).Flat;
        m.RollAt = -10000;
        if (way > m.RollLength + 0.12f) Fault("dodges too far", m, $"{way:0.00} m instead of {m.RollLength:0.00}");
        (m.Rolls, m.RollSum, m.RollMost, m.RollShort) = (m.Rolls + 1, m.RollSum + way, Math.Max(m.RollMost, way), Math.Min(m.RollShort, way));
    }

    private void Shoot(Member m, UserCommand c)
    {
        m.Shots++;
        Valued(m);
        if (m.Awaited is not null) { m.Waits.Add((int)(now - m.AwaitedAt)); m.Awaited = null; }
        if (m.HeavyAt >= 0) { Launch(m, c); return; }
        if (m.Dual)
        {
            if (now - m.DualAt < 800) Fault("fires while drawing", m, "the pair");
            if (m.PairLoadAt >= 0 || m.Pair <= 0) { m.Empty++; Fault("fires an empty weapon", m, $"pair {m.Pair}, loaded in {m.PairLoadAt - now}"); return; }
            if ((int)(c.WeaponSync >> 24) > m.Pair) Fault("claims more rounds than it has", m, $"{c.WeaponSync >> 24}, pair {m.Pair}");
            m.Pair--;
            m.Count("pair shots");
        }
        else if (m.StanceAt >= 0) m.Count("rounds of the stance");
        else if (m.Darts > 0)
        {
            if (!m.Loading) { Fault("fires a dart that is not loaded", m, $"step {m.Darts}"); return; }
            m.Loading = false;
            m.Count("darts");
        }
        else if (now - m.DrawnAt < 1000 && now - m.DualAt > 1000) { Fault("fires while drawing", m, ""); return; }
        else if ((m.Sidearm ? m.Pistol : m.Rounds) <= 0 || m.ReloadAt >= 0) { m.Empty++; if (verbose) output.WriteLine($"{now / 1000f,8:0.00} [{m.OwnSlot}] empty shot, real {m.Rounds}+{m.Carried}, thinks {m.Brain.Hands.Rounds}+{m.Brain.Hands.Reserve}, reload {m.ReloadAt - now}"); Fault("fires an empty weapon", m, $"real {m.Rounds}+{m.Carried} pistol {m.Pistol}, reload {(m.ReloadAt < 0 ? 0 : m.ReloadAt - now)}"); return; }
        else if ((int)(c.WeaponSync >> 24) > (m.Sidearm ? m.Pistol : m.Rounds)) Fault("claims more rounds than it has", m, $"{c.WeaponSync >> 24}, real {m.Rounds}");
        if (m.Dual || m.StanceAt >= 0 || m.Darts > 0) { }
        else if (m.Sidearm) { m.Pistol--; m.Count("pistol shots"); } else m.Rounds--;
        var ray = (c.Aim - c.Eye) * (1 / Math.Max(0.01f, (c.Aim - c.Eye).Length));
        var atMine = m.Brain.State == "shooting a landmine" && m.Brain.Goal.Contact?.Actor is { } chosen && Off(chosen.Position + new Vec3(0, Perception.ChestHeight, 0) - c.Eye, ray) > 0.3f;
        if (!atMine && m.Brain.Goal.Contact?.Actor is { Alive: true } aimed && aimed.Protected(now + 50)) { m.Count("shots at protected"); if (now + 50 < aimed.ProtectedUntil && !Begun(aimed)) Fault("shoots at a protected enemy", m, $"{aimed.ProtectedUntil - now} ms left"); }
        if (Skill.Level(m.Level).Ruthless && m.Brain.State is ("fighting" or "breaking away") && m.Brain.Goal.Contact is { Creature: false, Visible: true } foe)
        {
            var off = Off(Aim.Expected(foe, m.Brain.Hands.Lead(0), c.Eye) + new Vec3(0, foe.Head ? Perception.HeadHeight - Perception.ChestHeight : 0, 0) - c.Eye, ray);
            m.Count(foe.Head ? "shots at heads" : "shots at bodies");
            if (off > (foe.Head ? 0.18f : 0.25f)) Fault("does not aim at the head", m, $"{off:0.00} m off at {(foe.Place - m.Last).Flat:0.0} m, {m.Brain.State}");
        }
        var reach = 60f;
        var flies = (m.Sidearm || m.Dual ? m.Who.Sidearm : m.Who.Primary).Flies;
        var body = Aimed(m, c.Eye, ray, flies, out var beside);
        if (body is not null) reach = (body.Last - m.Last).Flat;
        foreach (var mine in mines.ToArray())
        {
            var line = laid[mine].Place - c.Eye;
            var along = line.X * ray.X + line.Y * ray.Y + line.Z * ray.Z;
            if (along < 0 || along > reach || (line - ray * along).Length > 0.15f || !map.Clear(c.Eye, laid[mine].Place + new Vec3(0, 0.3f, 0))) continue;
            if (m.Brain.State == "shooting a landmine")
            {
                m.Count("mines shot");
                if (mine.Slot == m.OwnSlot) Fault("shoots its own landmine", m, "");
                if (line.Flat < Mine.Blast) Fault("shoots a landmine next to itself", m, $"{line.Flat:0.0} m");
            }
            else m.Count("mines hit by accident");
            Explode(mine);
        }
        if (m.Brain.State == "shooting a landmine") m.Count("shots at mines");
        if (now < m.DazedUntil) return;
        if (body is { } victim && random.NextSingle() < Hits((victim.Last - m.Last).Flat, beside, victim.Form is not null, flies))
        {
            m.Hits++;
            if (m.Darts > 0 && ++m.DartHits == 2) m.Count("both darts hit"); else if (m.Darts > 0) m.Count("first dart hits");
            var head = random.NextSingle() < (victim.Form is not null ? 0.04f : Off((flies ? victim.Last : victim.Own!.Seen(now)) + new Vec3(0, Perception.HeadHeight, 0) - c.Eye, ray) < 0.2f ? 0.2f : 0.03f);
            if (victim.Form is null) m.Count(head ? "head hits" : "body hits");
            Damage(m, victim, m.Darts > 0 ? m.DartHits == 2 ? 800 : 0 : (int)(Bullet(m, (victim.Last - m.Last).Flat) * (head ? 1.5f : 1)), false, word: m.Who.Name == "Ada" && !m.Sidearm ? Blow : 0);
        }
    }

    private static readonly (float Beside, float Share)[] AtSurvivors = [(0, 0.6f), (0.1f, 0.57f), (0.2f, 0.33f), (0.3f, 0.19f), (0.45f, 0.12f), (0.7f, 0.04f), (0.9f, 0)],
        AtCreatures = [(0, 0.52f), (0.4f, 0.5f), (0.55f, 0.15f), (0.8f, 0.05f), (0.9f, 0)], Bolts = [(0, 0.85f), (0.4f, 0.8f), (0.6f, 0.1f), (0.9f, 0)];

    private static float Hits(float distance, float beside, bool creature, bool bolt)
    {
        var table = bolt ? Bolts : creature ? AtCreatures : AtSurvivors;
        var i = Array.FindIndex(table, t => t.Beside > beside);
        if (i < 0) return 0;
        var (from, to) = (table[Math.Max(0, i - 1)], table[i]);
        var share = i == 0 ? to.Share : from.Share + (to.Share - from.Share) * (beside - from.Beside) / (to.Beside - from.Beside);
        return Math.Min(0.95f, share * (distance < 3 ? 0.3f : bolt ? 1 : creature ? distance < 5 ? 0.8f : 1.2f : distance > 13 ? 1.4f : 1));
    }

    private Member? Aimed(Member m, Vec3 eye, Vec3 ray, bool bolt, out float beside)
    {
        (Member? best, var least, beside) = (null, 120f, 0);
        foreach (var o in members)
        {
            if (o == m || o.Own is not { Alive: true } own) continue;
            var place = bolt ? o.Last + own.Velocity * 0.05f : own.Seen(now);
            var line = place + new Vec3(0, 0.95f, 0) - eye;
            var along = line.X * ray.X + line.Y * ray.Y + line.Z * ray.Z;
            if (along is < 0 or > 60) continue;
            var miss = line - ray * along;
            if (miss.Flat > 0.35f) along += 60;
            if (along < least && miss.Flat < 0.9f && MathF.Abs(miss.Y) < 0.9f && map.Clear(eye, o.Last + new Vec3(0, 1.1f, 0))) (best, least, beside) = (o, along, miss.Flat);
        }
        return best;
    }

    private static float Bullet(Member m, float distance)
    {
        var gun = m.Dual || m.Sidearm ? m.Who.Sidearm : m.Who.Primary;
        const Coin none = 0;
        var (damage, kind, critical) = gun.Name switch
        {
            "Quickdraw Army" => (100, Coin.QuickdrawDamage, Coin.Health), "MUP" or "USW" => (105, none, Coin.Health), "Samurai Edge" or "M45A1" => (110, none, Coin.Health),
            "Glock 17" => (100, Coin.GlockDamage, Coin.GlockCritical), "W870" => ((int)Math.Clamp(300 - 25 * distance, 60, 260), none, Coin.Health), "MQ11" => (40, none, Coin.Health),
            "M4" => (50, Coin.RifleDamage, Coin.RifleCritical), "AKM" => (50, Coin.AkmDamage, Coin.Health), "LE5" => (50, none, Coin.Health), "Crossbow" => (240, Coin.CrossbowDamage, Coin.CrossbowCritical),
            "M110" => (150, Coin.M110Damage, Coin.M110Critical), "PKM" => (55, Coin.PkmDamage, Coin.Health), _ => (100, none, Coin.Health)
        };
        int Level(Coin coin) => m.Who.Coins.FirstOrDefault(c => c.Kind == coin).Level;
        var more = Level(kind) switch { 1 => 1.08f, 2 => 1.12f, 3 => 1.15f, _ => 1 };
        return damage * more * (1 + 0.5f * (critical == Coin.Health ? 0.1f : 0.1f + Level(critical) switch { 1 => 0.15f, 2 => 0.23f, 3 => 0.3f, _ => 0 }));
    }

    private void Heavies(Member m, UserCommand c, bool heavy)
    {
        if (heavy && (m.Heavy is null || (c.WeaponSync & 0xff) != (uint)m.Heavy.Index)) { Fault("a super weapon it does not have", m, $"{c.WeaponSync:x8}, has {m.Heavy?.Name}"); return; }
        if (heavy && !Skill.Level(m.Level).Ruthless) Fault("a super weapon below nightmare", m, "");
        if (heavy && c.WeaponSync >> 24 != 1) Fault("impossible magazine", m, $"{c.WeaponSync:x8}");
        if (m.HeavyAt == -2) (m.HeavyAt, m.DrawnAt) = (-1, now);
        if (heavy == m.HeavyAt >= 0) return;
        if (!(c.Trigger == Trigger.ChangeWeapon && c.TriggerId != m.TriggerId)) Fault("changes to or from a super weapon without the key", m, $"{c.Trigger}");
        if (heavy) (m.HeavyAt, m.ReloadAt) = (now, -1); else (m.HeavyAt, m.DrawnAt) = (-1, now);
        m.Count(heavy ? "super weapon drawn" : "super weapon put away");
    }

    private void Launch(Member m, UserCommand c)
    {
        var heavy = m.Heavy!;
        if (now - m.HeavyAt < 1000) Fault("fires while drawing", m, heavy.Name);
        if ((c.WeaponSync >> 8 & 0xff) != 3) Fault("fires another weapon than the one in the hand", m, $"{c.WeaponSync:x8}");
        if (heavy.Shell > 0 != (c.Shell != m.ShellBefore)) Fault("puts down the wrong thing", m, $"{heavy.Name}: {c.Shell:x}");
        if (m.Brain.Goal.Contact?.Actor is { Alive: true } aimed && now + 50 < aimed.ProtectedUntil && !Begun(aimed)) Fault("shoots at a protected enemy", m, heavy.Name);
        if (m.Foe is null || now - m.FoeAt < 180) Fault("fires a super weapon by reflex", m, $"{heavy.Name}, {now - m.FoeAt} ms after it came into view");
        if (m.Brain.Goal.Contact is { Left: > 0 } weak && weak.Left < weak.Actor.MaxHealth * 0.3f && heavy.Blast == 0) Fault("wastes a super weapon", m, $"{weak.Left} of {weak.Actor.MaxHealth} left");
        m.Waited.Add((int)(now - m.FoeAt));
        if (m.Brain.Goal.Contact is { } target) m.Count(target.Left > 0 && target.Left * 4 <= target.Actor.MaxHealth ? "super weapon at a weak enemy" : target.Creature ? "super weapon at a creature" : "super weapon at a survivor");
        (m.Heavy, m.Spare, m.HeavyAt) = (m.Spare, null, -2);
        m.Count("super weapon shots");
        var (ray, eye, drops) = ((c.Aim - c.Eye) * (1 / Math.Max(0.01f, (c.Aim - c.Eye).Length)), c.Eye, random.Next(2) == 0);
        if (heavy.Speed == 0)
        {
            if (Target(m, eye, ray, 40) is not { } struck) return;
            m.Count("super weapon hits");
            var life = struck.Life;
            foreach (var (at, damage) in new[] { (100, 120), (590, 120), (1080, 120), (1580, 120), (1960, 240) })
                timers.Add((now + at, () => { if (struck.Life == life && struck.Own is { Alive: true }) Damage(m, struck, damage, false, word: at == 100 ? Current : 0); }));
            return;
        }
        Fly(m, "super weapon", eye, ray, heavy.Speed, drops && heavy.Drop > 0 ? 5 : 0, heavy.Blast + 0.5f, heavy.Item switch { 22 => 650, 24 or 27 => 350, _ => 450 }, 0, eye);
    }

    private void Fly(Member m, string name, Vec3 eye, Vec3 ray, float speed, float drop, float blast, int damage, float t, Vec3 from)
    {
        const float step = 0.016f;
        t += step;
        var to = eye + ray * (speed * t) + new Vec3(0, -drop * t * t, 0);
        var floor = map.Nearest(to, 1.5f) is >= 0 and var cell ? map.Center(cell).Y : float.MinValue;
        var body = members.Any(o => o != m && o.Own is { Alive: true } && (o.Last - to).Flat < 0.5f && to.Y - o.Last.Y is > -0.1f and < 1.9f);
        var wall = to.Y <= floor ? to with { Y = floor + 0.1f } : map.Hit(from, to);
        if (!body && wall is null && t < 3) { timers.Add((now + 16, () => Fly(m, name, eye, ray, speed, drop, blast, damage, t, to))); return; }
        var place = wall ?? to;
        var caught = members.Where(o => o != m && o.Own is { Alive: true } && now >= o.SafeUntil && (o.Last + new Vec3(0, 1, 0) - place).Length < blast
            && map.Clear(place, o.Last + new Vec3(0, 1, 0))).ToArray();
        if ((m.Last - place).Flat < 2.5f) m.Count(name + " at its own feet");
        foreach (var o in caught) Damage(m, o, (int)(damage * (1 - 0.35f * Math.Min(1, (o.Last + new Vec3(0, 1, 0) - place).Length / blast))), true, word: name == "super weapon" ? Blown : 0);
        m.Count(caught.Length == 0 ? name + " misses" : body ? name + " hits" : name + " hits by the explosion");
    }

    private void Valued(Member m)
    {
        if (m.Brain.Goal.Contact?.Actor is not { Alive: true } chosen) return;
        var open = members.Where(o => o != m && o.Own is { Alive: true } own && !own.Protected(now) && Seen(m, o)).ToArray();
        if (open.Length < 2 || open.All(o => o.Own != chosen)) return;
        var worth = open.Select(o => board.Worth(m.OwnSlot, m.Form?.Rank ?? 0, o.OwnSlot).Total).ToArray();
        if (worth.Min() == worth.Max()) return;
        m.Choices++;
        if (worth[Array.FindIndex(open, o => o.Own == chosen)] == worth.Max()) m.Valued++;
    }

    private bool Seen(Member m, Member o) => (o.Last - m.Last).Flat < 20 && Perception.CanSee(map, m.Last, o.Last, Perception.ChestHeight, ref m.Walls[o.OwnSlot]);

    private void Keep(Member m)
    {
        var goal = m.Brain.Goal;
        if (goal is { Goal: Goal.Fight, Contact: { Visible: true } foe })
        {
            if (m.Foe != foe.Actor || now - m.FoeSeen > 900) (m.Foe, m.FoeAt) = (foe.Actor, now);
            m.FoeSeen = now;
        }
        foreach (var i in map.Shelves)
            if (map.Items[i].Position is var place && (place - m.Last).Flat is var d && d < 26
                && (d < 3 || map.Clear(m.Last + new Vec3(0, Perception.EyeHeight, 0), place + new Vec3(0, 0.3f, 0), ref m.Walls[members.Length + i]))) m.Shelves[i] = now;
        if (goal.Goal == Goal.Weapon && (map.Items[goal.Spot].Position - m.Last).Flat > 38 && now - m.Shelves.GetValueOrDefault(goal.Spot, -100000) > 61000)
            Fault("runs for a super weapon it cannot know of", m, $"{(map.Items[goal.Spot].Position - m.Last).Flat:0} m away");
    }

    private static float Off(Vec3 line, Vec3 ray) => (line - ray * (line.X * ray.X + line.Y * ray.Y + line.Z * ray.Z)).Length;

    private void Watch(Member m, UserCommand c)
    {
        var open = members.Any(o => o != m && o.Own is { Alive: true } own && !own.Protected(now) && Seen(m, o));
        if (!open) { (m.BlankAt, m.SawAt) = (now, -1); return; }
        if (m.SawAt == -1) m.SawAt = now - m.BlankAt < 50 && m.ReloadAt < 0 && now - m.DrawnAt > 1000 && m.Rounds > 0 ? now : -2;
        if (m.SawAt < 0) return;
        if (now - m.SawAt > 3000 || m.ReloadAt >= 0) m.SawAt = -2;
        else if (c.Trigger == Trigger.Attack) { m.First.Add((int)(now - m.SawAt)); m.SawAt = -2; }
    }

    private void States(Member m, UserCommand c)
    {
        var fresh = c.TriggerId != m.TriggerId;
        if (c.Shell != m.Shell && (c.Shell & 0xffff) != (m.Shell & 0xffff) + 1) Fault("shell numbers out of order", m, $"{m.Shell:x} -> {c.Shell:x}");
        for (var slot = 0; slot < 2; slot++)
        {
            var s = slot == 0 ? m.Who.First : m.Who.Second;
            var (was, bits) = (m.Skills >> slot * 4 & 15, c.Skills >> slot * 4 & 15);
            if (s.Kind == SkillKind.Dual) continue;
            var again = s.Kind == SkillKind.Dart && m.Darts > 0 && m.AttackAt > m.DartAt;
            var pressed = fresh && !again && Survivor.Bit(slot, s) is var bit and not Trigger.None && c.Trigger == bit;
            if (pressed && bits != 1) Fault("a skill without its state", m, $"{s.Name}: {bits}");
            if (pressed && (c.Shell != m.Shell) != (s.Shell > 0) || pressed && s.Shell > 0 && c.Shell >> 16 != s.Shell) Fault("puts down the wrong thing", m, $"{s.Name}: {c.Shell:x}");
            if (s.Kind == SkillKind.Dart) Darts(m, c, was, bits);
            if (s.Kind is SkillKind.Cloak or SkillKind.Stance && (bits & 1) != (was & 1))
            {
                if ((bits & 1) == 0) { m.SkillAt[slot] = now + m.Who.Recharge(slot); if (s.Kind == SkillKind.Stance) m.StanceAt = -1; continue; }
                if (now < m.SkillAt[slot] - 20) Fault("uses a skill during its cooldown", m, $"{s.Name}, {m.SkillAt[slot] - now} ms early");
                m.Count(s.Name);
                if (s.Kind == SkillKind.Stance) (m.StanceAt, m.ReloadAt) = (now, -1);
            }
            if (s.Kind == SkillKind.Stance)
            {
                if ((c.WeaponSync >> 16 & 0xff) != (uint)(bits & 1)) Fault("stance: state and gun do not match", m, $"{c.Skills:x} {c.WeaponSync:x8}");
                if (m.StanceAt >= 0 && now - m.StanceAt > 15060) Fault("stance: too long", m, "");
            }
        }
        (m.Skills, m.ShellBefore, m.Shell) = (c.Skills, m.Shell, c.Shell);
    }

    private void Darts(Member m, UserCommand c, int was, int bits)
    {
        var (word, rounds) = (c.WeaponSync & 0xffff, c.WeaponSync >> 24);
        var pistol = 0x100u | (uint)m.Who.Sidearm.Index;
        var away = bits is 1 or 9 && was is not 0 and not 1 || m.Darts == 5 && bits == was;
        var step = bits switch { 0 => 0, _ when away => 5, 1 => 1, 3 => m.Darts == 1 ? rounds == 1 ? 2 : 1 : m.Darts, 0xb => 4, _ => -1 };
        if (step is > 0 and < 5 && word != pistol) Fault("darts without the pistol", m, $"{c.WeaponSync:x8}");
        if (c.TriggerId != m.TriggerId && c.Trigger == Trigger.LoadDart) m.LoadKeys++;
        if (step is 2 or 4 && step != m.Darts)
        {
            var least = step == 2 ? 1270 : 790;
            if (now - (step == 2 ? m.DartAt : m.AttackAt) < least) Fault("loads a dart too fast", m, $"step {step}, {now - (step == 2 ? m.DartAt : m.AttackAt)} ms");
            if (m.LoadKeys < 10) Fault("a dart without loading it", m, $"step {step}, {m.LoadKeys} keys");
            if (rounds != 1) Fault("a dart without a round", m, $"{c.WeaponSync:x8}");
            if (step == 4) m.Count("second darts");
            (m.Loading, m.LoadKeys) = (true, 0);
        }
        if (step == m.Darts) { if (step is 2 or 4 && c.Trigger == Trigger.Attack && rounds != 0) Fault("a round left during a dart's shot", m, $"{c.WeaponSync:x8}"); return; }
        if (step < 0 || step is > 0 and < 5 && step != m.Darts + (step == 4 ? 2 : 1)) Fault("darts out of order", m, $"{m.Darts} -> {step}, {was:x} -> {bits:x}");
        if (step == 1) (m.DartHits, m.LoadKeys, m.DartAt) = (0, 0, now);
        if (step == 5 || step == 0 && m.Darts != 5) m.SkillAt[0] = now + m.Who.Recharge(0);
        m.Darts = step;
        if (step == 0) m.Loading = false;
    }

    private void Lay(Member m, int life) => timers.Add((now + 230, () =>
    {
        if (m.Life != life || m.Own is not { Alive: true } own) return;
        var place = Mine.Laid(m.Last, default, m.Faced);
        var mine = new Mine(m.OwnSlot, place + new Vec3(random.NextSingle() - 0.5f, 0, random.NextSingle() - 0.5f) * 0.4f);
        if (mines.Where(o => o.Slot == m.OwnSlot).ToArray() is { Length: >= Mine.Most } old) { mines.Remove(old[0]); laid.Remove(old[0]); }
        mines.Add(mine);
        laid[mine] = (place, now);
    }));

    private void Explode(Mine mine)
    {
        var place = laid[mine].Place;
        mines.Remove(mine);
        laid.Remove(mine);
        var owner = members[mine.Slot];
        foreach (var o in members)
            if (o != owner && o.Own is { Alive: true } && (o.Last - place).Length < Mine.Blast) { owner.Count("mine hits"); Damage(owner, o, 300, true); }
    }

    private void Dual(Member m, UserCommand c)
    {
        var (bit, word) = (m.Who.Second.Kind == SkillKind.Dual && (c.Skills & 0x10) != 0, (c.WeaponSync & 0xffff) == 0x20d);
        if (bit != word) Fault("dual wield: skill bit and weapon word do not match", m, $"{c.Skills:x} {c.WeaponSync:x8}");
        if (!m.Changed && now - Math.Max(m.DualAt, m.DrawnAt) > 60 && c.Trigger is Trigger.None) { m.Changed = true; Fault("dual wield: no ChangeWeapon after it", m, ""); }
        if (m.Dual && m.PairLoadAt >= 0 && now >= m.PairLoadAt) (m.Pair, m.PairLoadAt) = (Hands.DualRounds, -1);
        if (m.Dual && now - m.DualAt > Hands.DualTime + 60) Fault("dual wield: too long", m, $"{now - m.DualAt} ms");
        if (word == m.Dual) return;
        m.Changed = false;
        if (word)
        {
            var slot = m.Who.First.Kind == SkillKind.Dual ? 0 : 1;
            if ((slot == 0 ? m.Who.First : m.Who.Second).Kind != SkillKind.Dual) Fault("a weapon the character does not carry", m, $"the pair for {m.Who.Name}");
            if (now < m.SkillAt[slot] - 20) Fault("uses a skill during its cooldown", m, $"dual wield, {m.SkillAt[slot] - now} ms early");
            (m.Dual, m.DualAt, m.Pair, m.PairLoadAt, m.ReloadAt) = (true, now, Hands.DualRounds, -1, -1);
            m.Count("dual wield");
            return;
        }
        (m.Dual, m.DualAt, m.SkillAt[0], m.SkillAt[1]) = (false, now, m.Who.First.Kind == SkillKind.Dual ? now + m.Who.Recharge(0) : m.SkillAt[0], m.Who.Second.Kind == SkillKind.Dual ? now + m.Who.Recharge(1) : m.SkillAt[1]);
        m.DrawnAt = now - 500;
    }

    private Member? Target(Member m, Vec3 eye, Vec3 ray, float reach)
    {
        (Member? best, var least) = (null, reach);
        foreach (var o in members)
        {
            if (o == m || o.Own is not { Alive: true }) continue;
            var line = o.Last + new Vec3(0, 0.95f, 0) - eye;
            var along = line.X * ray.X + line.Y * ray.Y + line.Z * ray.Z;
            if (along < 0 || along > least) continue;
            var miss = line - ray * along;
            var wide = o.Form is null ? 0.3f : 0.5f;
            if (miss.Flat < wide && MathF.Abs(miss.Y) < 0.9f && map.Clear(eye, o.Last + new Vec3(0, 1.1f, 0))) (best, least) = (o, along);
        }
        return best;
    }

    private void Creature(Member m, UserCommand c, Form form)
    {
        m.Command = c;
        if (c.Hold) { if (now - m.HeldAt > 200) m.HeldFrom = now; m.HeldAt = now; }
        m.Energy = Math.Min(100, m.Energy + (now - m.EnergyAt) / 1000f * form.Energy);
        m.EnergyAt = now;
        m.Left = Math.Min(m.Left, m.Full * m.Own!.Limit(now));
        if (now - m.BornAt > 120000) { Kill(null, m); return; }
        var pressed = c.CreatureActions & ~m.Word & 0x34;
        var walking = (m.Word & 0x600) != 0;
        m.Word = c.CreatureActions;
        if (pressed == 0) return;
        var a = form.Abilities.First(a => a.Bit == pressed);
        if (now < m.StunnedUntil - 40) { Fault("attacks while it is thrown", m, a.Name); return; }
        if (a.Second > 0 && m.Doing == a && m.Raised > 0 && now < m.BusyUntil)
        {
            if (Math.Abs(now - m.Raised - a.Second) > 40) Fault("second tap at the wrong time", m, $"{now - m.Raised} ms");
            var (alive, shot) = (m.Life, m.Action);
            timers.Add((Math.Max(m.Raised + 1200, now + 250), () =>
            {
                if (m.Life != alive || m.Own is not { Alive: true } || m.Action != shot) return;
                var line = m.Command!.Aim - m.Command.Eye;
                if (!m.Command.Hold) { Fault("throws without aiming", m, a.Name); return; }
                m.Count(a.Name + " shots");
                Fly(m, a.Name, m.Command.Eye, line * (1 / Math.Max(0.01f, line.Length)), a.Flight, 0, a.Blast, 400, 0, m.Command.Eye);
            }));
            m.Raised = 0;
            return;
        }
        var next = now < m.BusyUntil - 40;
        if (next && (m.Doing != a || a.Chain == 0 || m.Jogged || m.Blow >= a.Blows)) { Fault("presses a key while busy", m, $"{a.Name} during {m.Doing?.Name} {m.Blow}"); return; }
        if (next && now - m.PressedAt < a.Chain - 30) { Fault("combo too early", m, $"{now - m.PressedAt} ms"); return; }
        if (!next && now < m.ReadyAt - 40) { Fault("attacks before the last one is over", m, $"{a.Name}, {m.ReadyAt - now} ms"); return; }
        if (m.Energy < a.Cost - 1) Fault("not enough energy", m, $"{a.Name}: {m.Energy:0} of {a.Cost}");
        if (m.UsedAt.TryGetValue(a, out var used) && now - used < a.Again - 20) Fault("uses an ability during its cooldown", m, a.Name);
        (m.Energy, m.UsedAt[a], m.PressedAt, m.Raised) = (m.Energy - a.Cost, now, now, a.Second > 0 ? now : 0);
        if (a.Use == Use.Combo && !members.Any(o => o != m && o.Own is { Alive: true } && (o.Last - m.Last).Flat < 4)) Fault("strikes at nobody", m, a.Name);
        (m.Doing, m.Jogged, m.Blow) = (a, !next && walking, next ? m.Blow + 1 : 1);
        m.BusyUntil = now + (m.Jogged && a.Jogging > 0 ? a.Jogging : m.Blow == a.Blows ? a.Last : a.Time) + 20;
        m.ReadyAt = a.Walking ? 0 : Math.Max(m.BusyUntil, now + a.Idle);
        m.Count(a.Name);
        m.StillSince = now;
        var (life, action) = (m.Life, ++m.Action);
        if (a.Use == Use.Rush) { timers.Add((now + Form.RushRun, () => Run(m, life, action, now + Form.RushLongest))); return; }
        if (a.Second > 0)
        {
            timers.Add((m.BusyUntil, () => { if (m.Life == life && m.Own is { Alive: true } && m.Action == action && m.Raised > 0) Fault("raises the launcher and does not fire", m, a.Name); }));
            return;
        }
        if (a.Lobbed) { Lob(m, c, a); return; }
        var enraged = m.UsedAt.Any(u => u.Key.Use == Use.Boost && now - u.Value < 10000);
        var gauge = Math.Min(1, (now - m.BornAt) / 30000f);
        var blast = 600 * (gauge < 0.28f ? 0.35f + 0.36f * gauge : gauge < 0.7f ? 0.45f + 0.476f * (gauge - 0.28f) : 0.65f + 1.167f * (gauge - 0.7f)) * (enraged ? 1.5f : 1);
        timers.Add((now + (a.Use == Use.Explode ? 300 : a.Use == Use.Leap ? a.Impact : 380), () =>
        {
            if (m.Life != life || m.Own is not { Alive: true } || a.Use != Use.Explode && (m.Action != action || now < m.DazedUntil)) return;
            foreach (var o in members)
            {
                if (o == m || o.Own is not { Alive: true } || now < o.SafeUntil) continue;
                var line = o.Last - m.Last;
                var off = MathF.Abs(Angle.Wrap(line.Heading - c.Facing));
                var hit = a.Use switch
                {
                    Use.Boost => false,
                    Use.Explode => line.Flat < 2.3f,
                    Use.Wave => line.Flat < a.Far && off < 0.35f && Perception.CanSee(map, m.Last, o.Last),
                    Use.Leap => line.Flat < 2.2f,
                    _ => line.Flat < 1.9f && off < 0.9f
                } && MathF.Abs(line.Y) < 2;
                if (verbose && a.Use == Use.Combo) output.WriteLine($"{now / 1000f,8:0.00} [{m.OwnSlot}] {a.Name} at {o.OwnSlot}: {line.Flat:0.0} m, off {off:0.0}, up {line.Y:0.0}, {(hit ? "hit" : "miss")}");
                if (hit) { m.Count(a.Name + " hits"); Damage(m, o, a.Grab > 0 ? a.Grab : a.Use == Use.Explode ? (int)blast : enraged ? a.Damage * 3 / 2 : a.Damage, true, a.Grab > 0, a.Use == Use.Combo && m.Blow == a.Blows ? Fall : 0);
                    if (a.Name == "pounce" && o.Own is { Alive: true } && o.Life is var held) timers.Add((now + 500, () => { if (o.Life == held && o.Own is { Alive: true }) Damage(m, o, 150, false, m.Life == life && m.Own is { Alive: true }); })); }
            }
            if (a.Use == Use.Explode) { m.Count($"explosions that hit {members.Count(o => o != m && (o.Last - m.Last).Flat < 2.3f && o.Own is not null && o.SafeUntil <= now)}"); Kill(null, m); }
        }));
    }

    private void Lob(Member m, UserCommand c, Ability a)
    {
        if (!c.Hold) Fault("throws without aiming", m, a.Name);
        var held = c.Hold && now - m.HeldFrom >= 200;
        var (from, to) = (m.Last, held ? c.Aim : m.Last + Vec3.Along(c.Facing) * 2.6f);
        if (!held) m.Count(a.Name + " along the body");
        var close = held && (to - from).Flat < 1.5f;
        if (close) to = from + Vec3.Along((to - from).Heading) * 4.5f;
        if (map.Hit(from + new Vec3(0, Perception.EyeHeight, 0), to) is { } wall) to = wall;
        timers.Add((now + 40 + (long)((to - from).Flat / a.Flight * 1000), () =>
        {
            var caught = members.Where(o => o != m && o.Own is { Alive: true } && now >= o.SafeUntil && (o.Last - to).Flat < 2.2f && MathF.Abs(o.Last.Y - to.Y) < 2
                && map.Clear(to + new Vec3(0, 0.3f, 0), o.Last + new Vec3(0, 1, 0))).ToArray();
            foreach (var o in caught) Damage(m, o, (o.Last - to).Flat < 1.5f ? 100 : 50, false);
            m.Count(caught.Length > 0 ? a.Name + " hits" : a.Name + " misses");
        }));
    }

    private void UseSkill(Member m, UserCommand c)
    {
        var slot = c.Trigger is Trigger.Skill1 or Trigger.Skill1Upper ? 0 : 1;
        var s = slot == 0 ? m.Who.First : m.Who.Second;
        if (Survivor.Bit(slot, s) != c.Trigger) { Fault("wrong skill bit", m, $"{c.Trigger} for {s.Name}"); return; }
        if (now < m.SkillAt[slot] - 20) Fault("uses a skill during its cooldown", m, $"{s.Name}, {m.SkillAt[slot] - now} ms early");
        m.SkillAt[slot] = now + m.Who.Recharge(slot);
        m.Count(s.Name);
        var known = s.Name switch
        {
            "Pipe Bomb Arrow" or "Kick" or "Hidden Blade" or "Hot Dogger" or "Charge Fist" => c.SkillVersion == 4,
            "Landmine" or "Turret" or "Sonic Jam" => c.SkillVersion is 4 or 5,
            _ => c.SkillVersion == 0
        };
        if (!known) Fault("starts a skill with the wrong version", m, $"{s.Name}: {c.SkillVersion}");
        if (s.Name == "Pipe Bomb Arrow" && (m.Sidearm || m.Rounds == 0)) Fault("shoots the arrow without a loaded crossbow", m, $"{m.Rounds}, {c.WeaponSync:x8}");
        m.HookUntil = s.Kind == SkillKind.Hook ? now + s.Busy : 0;
        m.AimedUntil = s.Kind is SkillKind.Decoy or SkillKind.Hook or SkillKind.Trap or SkillKind.Flash or SkillKind.Mine ? now + s.Busy - 20 : 0;
        if (s.Kind == SkillKind.Mine) Lay(m, m.Life);
        if (s.Name is "Turret" or "Drone") Guard(m, m.Life, s.Name == "Turret" ? m.Last : null, s.Name, now + 12000);
        if (s.Kind == SkillKind.Decoy)
        {
            var spot = Enumerable.Range(0, map.Items.Length).MinBy(i => (map.Items[i].Position - c.Aim).Length);
            var line = map.Items[spot].Position - c.Position;
            if ((map.Items[spot].Position - c.Aim).Length > 0.05f || line.Length > 1.6f || MathF.Abs(Angle.Wrap(line.Heading - c.Facing)) > 1.05f)
                Fault("a fake virus away from an item spot", m, $"aim {(map.Items[spot].Position - c.Aim).Length:0.0} m off, {line.Length:0.0} m away, {Angle.Wrap(line.Heading - c.Facing):0.0} rad to the side");
            else if (fakes.ContainsKey(spot)) Fault("a fake virus on another one", m, $"spot {spot}");
            else (m.DecoyAt, m.DecoySpot) = (now, spot);
        }
        if (s.Damage > 0) m.BlowAt = now;
        if (s.Kind == SkillKind.Charge) { m.RunUntil = now + 2000; Charge(m, m.Life, []); }
        Effect(m, s);
        if (s.Kind != SkillKind.Melee || now < m.DazedUntil) return;
        foreach (var o in members)
        {
            if (o == m || o.Own is not { Alive: true } || now < o.SafeUntil) continue;
            var line = o.Last - m.Last;
            if (line.Flat < 2.3f && MathF.Abs(Angle.Wrap(line.Heading - c.Look)) < 0.9f && MathF.Abs(line.Y) < 2)
            { m.Count(s.Name + " hits"); Damage(m, o, s.Damage, true); }
        }
    }

    private void Effect(Member m, SurvivorSkill s)
    {
        var life = m.Life;
        void After(int ms, Action act) => timers.Add((now + ms, () => { if (m.Life == life && m.Own is { Alive: true }) act(); }));
        IEnumerable<Member> Others(Func<Member, bool> which) => members.Where(o => o != m && o.Own is { Alive: true } && now >= o.SafeUntil && which(o)).ToArray();
        void Daze(Member o) { if (!o.Own!.Protected(now)) o.DazedUntil = Math.Max(o.DazedUntil, now + 2000); }
        bool Ahead(Member o, float far, float wide)
        {
            var line = o.Last - m.Last;
            return line.Flat < far && MathF.Abs(Angle.Wrap(line.Heading - m.Looking)) * line.Flat < wide && Perception.CanSee(map, m.Last, o.Last);
        }
        switch (s.Kind)
        {
            case SkillKind.Hook:
                After(650, () =>
                {
                    if (Others(o => Ahead(o, 25, 1)).MinBy(o => (o.Last - m.Last).Flat) is not { } hit || random.Next(5) == 0) return;
                    var end = hit.Last;
                    foreach (var o in Others(o => (o.Last - end).Length < 3 && Perception.CanSee(map, end, o.Last))) { m.Count("arrow hits"); Damage(m, o, 270, true, word: Bolt); }
                });
                break;
            case SkillKind.Trap:
                After(400, () => { foreach (var o in Others(o => Ahead(o, 6.5f, 1.5f))) { m.Count("trap hits"); Daze(o); Damage(m, o, 50, false, word: Current); } });
                break;
            case SkillKind.Flash:
                After(1000, () =>
                {
                    var end = m.Last;
                    for (var way = 0.5f; way < 6.5f && map.Clear(m.Last + new Vec3(0, 1, 0), m.Last + Vec3.Along(m.Looking) * way + new Vec3(0, 1, 0)); way += 0.5f) end = m.Last + Vec3.Along(m.Looking) * way;
                    foreach (var o in Others(o => (o.Last - end).Flat < 6 && Perception.CanSee(map, end, o.Last) && MathF.Abs(Angle.Wrap((end - o.Last).Heading - o.Looking)) < 1.5f))
                    { m.Count("flash hits"); Daze(o); if (!o.Own!.Protected(now)) Strike(o, Flash); }
                });
                break;
            case SkillKind.Heal:
                m.Own!.ProtectedUntil = Math.Max(m.Own.ProtectedUntil, now + m.Who.HealGuard);
                After(600, () => { m.Left = Math.Min(m.Full, m.Left + m.Full / 5); m.Stamina = Math.Min(m.Who.Stamina, m.Stamina + 2); });
                break;
        }
    }

    private void Charge(Member m, int life, List<Member> hit) => timers.Add((now + 50, () =>
    {
        if (now > m.RunUntil || m.Life != life || m.Own is not { Alive: true }) return;
        foreach (var o in members.Where(o => o != m && !hit.Contains(o) && o.Own is { Alive: true } && now >= o.SafeUntil && (o.Last - m.Last).Length < 1.3f).ToArray())
        { hit.Add(o); m.Count("charge hits"); Damage(m, o, 215, true); }
        Charge(m, life, hit);
    }));

    private void Down(Member m, UserCommand c)
    {
        var pressed = c.TriggerId != m.TriggerId && c.Trigger is not (Trigger.None or Trigger.ChangeWeapon) ? c.Trigger : Trigger.None;
        if (pressed is Trigger.Attack && now < m.CoughUntil - 40) Fault("shoots while it coughs", m, $"{m.CoughUntil - now} ms left");
        if (now >= m.StunnedUntil - 40 || now - m.StunnedAt < 40) return;
        if (pressed == Trigger.Dodge)
        {
            if (now < m.RiseAt - 40) Fault("rolls out of a hit too early", m, $"{m.RiseAt - now} ms");
            m.Count("rolls out of a hit");
            m.StunnedUntil = now;
        }
        else if (pressed != Trigger.None) Fault("acts while it is stunned", m, $"{pressed}, {m.StunnedUntil - now} ms left");
        else if (m.Pace > 0.6f) Fault("moves while it is stunned", m, $"{m.Pace:0.0} m/s, {m.StunnedUntil - now} ms left");
    }

    private void Guard(Member m, int life, Vec3? place, string name, long end) => timers.Add((now + 1000, () =>
    {
        if (now > end || m.Life != life || m.Own is not { Alive: true }) return;
        var from = place ?? m.Last;
        var foe = members.Where(o => o != m && o.Own is { Alive: true } && now >= o.SafeUntil && (o.Last - from).Flat < (place is null ? 10 : 15) && Perception.CanSee(map, from, o.Last)).MinBy(o => (o.Last - from).Flat);
        if (foe is not null && random.Next(2) == 0) { m.Count(name + " hits"); Damage(m, foe, 100, false); }
        Guard(m, life, place, name, end);
    }));

    private void Run(Member m, int life, int action, long end)
    {
        if (m.Life != life || m.Own is not { Alive: true } || m.Action != action) return;
        var hit = now < m.DazedUntil ? null : members.FirstOrDefault(o => o != m && o.Own is { Alive: true } && now >= o.SafeUntil && (o.Last - m.Last).Flat < 1.5f && MathF.Abs(o.Last.Y - m.Last.Y) < 2);
        if (hit is null && now < end) { timers.Add((now + 50, () => Run(m, life, action, end))); return; }
        m.BusyUntil = m.ReadyAt = now + Form.RushEnd + 20;
        if (hit is null) return;
        m.Count("rush touches");
        foreach (var o in members) o.Tell(m.OwnSlot, hit.OwnSlot, 0);
        timers.Add((now + 250, () =>
        {
            if (m.Life != life || m.Own is not { Alive: true } || m.Action != action || hit.Own is not { Alive: true } || (hit.Last - m.Last).Flat > 2) return;
            m.Count("rush hits");
            Damage(m, hit, 480, true, true);
            if (hit.Own is not { Alive: true }) m.Count("rush kills");
        }));
    }

    private const long Blow = 0x4010100, Fall = 0x4020300, Bolt = 0x4010300, Blown = 0x4010400, Current = 0x4000700, Flash = 0x4000500;

    private void Strike(Member m, long word)
    {
        if (m.Form is not null || m.Own is not { Alive: true } || m.Tough && word is not (Current or Flash) || Stun.Of(word, 0) is not { } stun) return;
        m.Count("stunned");
        (m.StunnedAt, m.StunnedUntil, m.RiseAt) = (now, Math.Max(m.StunnedUntil, now + stun.Time), Math.Max(m.RiseAt, now + stun.Roll));
        (m.StillSince, m.AimedUntil, m.HookUntil, m.DecoyAt, m.RollLoads, m.RunUntil) = (m.StunnedUntil, 0, 0, -1, false, 0);
        m.Action++;
        m.Strike(stun);
    }

    private bool Begun(Actor aimed) => members.FirstOrDefault(m => m.Own == aimed) is { } m && m.HeldUntil > 0 && now - (m.HeldUntil - m.HeldFor) < 100;

    private void Damage(Member from, Member to, int damage, bool heavy, bool held = false, long word = 0)
    {
        if (now < to.SafeUntil) return;
        if (now - to.DodgedAt < 280) damage = (damage + 1) / 2;
        if (to.Own is { } body && body.Protected(now))
        {
            from.Count("hits on protected");
            foreach (var m in members) m.Tell(from.OwnSlot, to.OwnSlot, damage);
            return;
        }
        if (to.Form is not null && to.Own is { } fading) to.Left = Math.Min(to.Left, to.Full * fading.Limit(now));
        if (from.Play is { } play) play.Damage += (long)Math.Min(damage, to.Left);
        to.Left = !to.Tough ? to.Left - damage : to.Left > 50 ? Math.Max(to.Left - damage, 50) : to.Left;
        if (to.Own is { } hurt) { hurt.Fade(now); hurt.Taken += damage; }
        foreach (var m in members) m.Tell(from.OwnSlot, to.OwnSlot, damage);
        if (to.Left <= 0)
        {
            var grabbed = held && to.Form is null;
            Kill(from, to, grabbed);
            if (grabbed) Execute(from);
            return;
        }
        if (heavy && to.Form is null) to.Tell((int)to.Left);
        var thrown = (heavy || word != 0) && !(to.Tough && word is not (Current or Flash));
        if (thrown && to.Form is not null) { if (heavy) Throw(to); }
        else if (thrown) Strike(to, word != 0 ? word : damage >= 200 ? Fall : Blow);
        if (to.ReloadAt >= 0 && thrown)
        {
            to.ReloadAt = -1;
            to.TakeBack((to.Sidearm ? to.Who.Sidearm.Magazine : to.Who.Primary.Magazine) - (to.Sidearm ? to.Pistol : to.Rounds));
        }
    }

    private void Execute(Member m)
    {
        if (m.Form?.Abilities.FirstOrDefault(a => a.Execution > 0) is not { } a) return;
        m.Count("executions");
        m.StillSince = m.BusyUntil = m.ReadyAt = m.HeldUntil = now + a.Execution;
        m.Own!.ProtectedUntil = Math.Max(m.Own.ProtectedUntil, now + a.Guarded);
        m.HeldFor = a.Execution;
        m.Execute();
    }

    private void Throw(Member m)
    {
        m.Last += new Vec3(random.NextSingle() - 0.5f, 0, random.NextSingle() - 0.5f);
        (m.Word, m.WalkSince, m.BusyUntil, m.ThrownAt, m.Raised, m.AimedUntil, m.HookUntil, m.RollLoads, m.HeldUntil) = (0, now, now, now, 0, 0, 0, false, 0);
        m.Action++;
        var heavy = random.Next(4) == 0;
        var time = Stun.OfCreature(heavy ? 3002 : 3001, m.Form!.Name);
        m.StillSince = m.StunnedUntil = Math.Max(m.StunnedUntil, now + time);
        (m.Doing, m.ReadyAt) = (null, 0);
        m.Throw(m.Last, time);
    }

    private void Kill(Member? by, Member m, bool held = false)
    {
        m.Lost += Math.Min(Scoreboard.Death, board.Score(m.OwnSlot));
        if (by is null) board.Died(m.OwnSlot);
        else
        {
            var p = board.Killed(by.OwnSlot, by.Form?.Rank ?? 0, m.OwnSlot, held);
            by.Kills++;
            by.Won = new(by.Won.Base + p.Base, by.Won.Revenge + p.Revenge, by.Won.Shutdown + p.Shutdown, by.Won.Place + p.Place, by.Won.Grab + p.Grab);
            by.Now.Points += p.Total;
            by.Now.Kills++;
            if (by.Play is { } play) (play.Kills, play.Points) = (play.Kills + 1, play.Points + p.Total);
            by.BestStreak = Math.Max(by.BestStreak, board.Streak(by.OwnSlot));
        }
        m.Deaths++;
        if (verbose) output.WriteLine($"{now / 1000f,8:0.00} [{m.OwnSlot}] dies{(by is null ? "" : $" by {by.OwnSlot}")}");
        m.Own!.Alive = false;
        var life = m.Life;
        m.SpawnAt = now + (m.Form is null && !Humans ? 1900 : 8000);
        timers.Add((now + (m.Form is null ? 1700 : 3000), () => { if (m.Life == life) m.Own = null; }));
    }

    public static int CheckNavigation(NavMap[] maps, TextWriter output)
    {
        var bad = 0;
        foreach (var map in maps)
        {
            var random = new Random(1);
            var problems = new List<string>();
            var motor = new Motor(text => problems.Add(text));
            var home = map.Nearest(map.Spawns[0]);
            var (metres, tight, detour, seconds, trips) = (0f, 0f, 0f, 0f, 0);
            for (var trip = 0; trip < 1000; trip++)
            {
                var from = trip % 2 == 0 ? map.Spawns[random.Next(map.Spawns.Length)] : map.Random(random);
                if (!map.Connected(map.Nearest(from), home)) continue;
                Vec3 to;
                do to = map.Random(random); while (!map.Connected(map.Nearest(to), home));
                motor.Place(map, from);
                long now = 1;
                var plan = 0f;
                for (; now < plan / 3.7f * 1000 * 1.6f + 3000 && !motor.Arrived; now += 16)
                {
                    if (plan == 0) plan = motor.RouteLeft;
                    motor.Settle(0.016f);
                    var before = motor.Position;
                    motor.Walk(motor.Toward(to, now), 3.7f, 15, 0.016f);
                    var walked = (motor.Position - before).Flat;
                    metres += walked;
                    if (map.Free(motor.Cell) <= 4) tight += walked;
                }
                if (!motor.Arrived) problems.Add($"trip {trip} from {from} to {to} ended at {motor.Position}");
                (trips, detour, seconds) = (trips + 1, detour + plan, seconds + now / 1000f);
            }
            var reachable = map.Items.Count(i => map.Nearest(i.Position, 0.9f, home) is var c and >= 0 && (map.Center(c) - i.Position).Flat < 0.95f);
            output.WriteLine($"{(problems.Count == 0 ? "PASS" : "FAIL")} {map.Name}: {trips} trips, {metres:0} m ({metres / Math.Max(detour, 1):0.00} of the plan, {metres / Math.Max(seconds, 1):0.00} m/s), " +
                $"{tight * 100 / Math.Max(metres, 1):0.0}% closer than 0.5 m to a wall, {motor.Stalls} stalls; {reachable} of {map.Items.Length} item spots in reach" +
                (map.Spawns.Count(s => !map.Connected(map.Nearest(s), home)) is var lost and > 0 ? $"; {lost} of {map.Spawns.Length} spawn points in other areas" : ""));
            foreach (var problem in problems.Take(5)) output.WriteLine("   " + problem);
            bad += problems.Count;
        }
        return bad == 0 ? 0 : 1;
    }
}
