namespace ReVerse.Bots;

internal enum Use { Strike, Combo, Leap, Rush, Shot, Wave, Boost, Explode }

internal sealed record Ability(string Name, ushort Bit, Use Use, int Time, float Near, float Far, float Cone, float Cost, int Cooldown,
    float Travel, float Score)
{
    public int Lunge { get; init; } = 600;
    public int Second { get; init; }
    public float Flight { get; init; }
    public float Blast { get; init; }
    public int Launch { get; init; }
    public bool Lobbed { get; init; }
    public bool Walking { get; init; }
    public int Jogging { get; init; }
    public int Chain { get; init; }
    public int Blows { get; init; } = 99;
    public int Last { get; init; }
    public int Idle { get; init; }
    public int Impact { get; init; } = 700;
    public float Reach => Travel * (1 - MathF.Pow(1 - Math.Min(1, Impact / (float)Lunge), 2)) + 1.3f;
    public int Damage { get; init; }
    public int Grab { get; init; }
    public int Execution { get; init; }
    public int Guarded { get => Math.Max(guarded, Execution); init => guarded = value; }
    private readonly int guarded;
    public int Weapon { get; init; }
    public int Again => Cooldown == 0 ? 0 : Time + Cooldown;
}

internal sealed record Form(string Name, float Speed, int StartTime, int Health, float Energy, float Turn, params Ability[] Abilities)
{
    private static readonly Form[] All =
    [
        new("FatMolded", 3.8f, 750, 1400, 5, 2.6f,
            new("swing", 4, Use.Combo, 950, 0, 1.8f, 0.6f, 0, 0, 1.8f, 60) { Jogging = 570, Chain = 720, Damage = 120 },
            new("boost", 0x10, Use.Boost, 900, 0, 14, 3.2f, 60, 500, 0, 80) { Walking = true },
            new("explosion", 0x20, Use.Explode, 3200, 0, 2.0f, 3.2f, 0, 0, 0, 0)),
        new("HunterGamma", 4.6f, 750, 2000, 10, 3.2f,
            new("claws", 4, Use.Combo, 1080, 0, 1.8f, 0.6f, 0, 0, 1.5f, 60) { Damage = 120 },
            new("acid", 0x10, Use.Shot, 700, 1.5f, 8, 0.25f, 25, 800, 0, 85) { Walking = true, Flight = 18, Lobbed = true, Damage = 100 },
            new("grab", 0x20, Use.Strike, 1900, 0, 2.0f, 0.6f, 40, 1000, 0.9f, 72) { Grab = 300, Execution = 3550, Guarded = 4500, Weapon = 0x18307 }),
        new("JackBaker", 4.2f, 750, 2400, 10, 3.0f,
            new("shears", 4, Use.Combo, 1200, 0, 1.9f, 0.6f, 0, 0, 1.5f, 60) { Jogging = 1030, Idle = 1340, Damage = 140 },
            new("whirl", 0x10, Use.Strike, 2180, 0, 7, 0.6f, 50, 500, 7.2f, 82) { Lunge = 2100, Damage = 300 },
            new("punch", 0x20, Use.Strike, 1640, 0, 3.2f, 0.6f, 40, 1000, 2.9f, 72) { Grab = 400, Execution = 5250, Weapon = 0x1830d }),
        new("Lycan", 5.0f, 700, 1900, 10, 3.6f,
            new("claws", 4, Use.Combo, 1170, 0, 1.8f, 0.6f, 0, 0, 1.5f, 60) { Damage = 130 },
            new("pounce", 0x20, Use.Leap, 1300, 2.5f, 5.5f, 0.2f, 50, 1000, 4, 74) { Lunge = 1000, Grab = 200, Execution = 6550, Weapon = 0x18310 }),
        new("Nemesis", 4.2f, 800, 2800, 8, 2.4f,
            new("fists", 4, Use.Combo, 1020, 0, 2.1f, 0.6f, 0, 0, 1.8f, 60) { Jogging = 930, Chain = 740, Damage = 270 },
            new("rocket", 0x10, Use.Shot, 2250, 4, 25, 0.5f, 50, 1000, 0, 95) { Second = 500, Flight = 22, Blast = 4, Launch = 1600 },
            new("tentacles", 0x20, Use.Wave, 2060, 2, 7, 0.25f, 40, 1000, 0, 70) { Grab = 340, Execution = 5500 }),
        new("SuperTyrant", 4.8f, 600, 3100, 10, 2.6f,
            new("claws", 4, Use.Combo, 1400, 0, 2.4f, 0.6f, 0, 0, 2.1f, 60) { Jogging = 920, Idle = 1280, Chain = 740, Blows = 3, Last = 1680, Damage = 250 },
            new("dunk", 0x10, Use.Leap, 1200, 0, 5.5f, 0.45f, 30, 500, 4.6f, 85) { Lunge = 900, Idle = 1650, Impact = 750, Damage = 300 },
            new("rush", 0x20, Use.Rush, RushRun + RushLongest + RushEnd, 5, 14, 0.3f, 50, 1000, 9, 72) { Grab = 480, Execution = 5500, Weapon = 0x18304 })
    ];

    public const int RushStep = 1000, RushRun = 2200, RushLongest = 2500, RushEnd = 1750;
    public const float RushSpeed = 7.7f, RushBuild = 5.9f;

    public int Rank => Name switch { "FatMolded" => 1, "Nemesis" or "SuperTyrant" => 3, _ => 2 };

    public float Floor => Name switch { "FatMolded" => 0.18f, "HunterGamma" => 0.13f, "JackBaker" => 0.11f, "Lycan" => 0.15f, _ => 0.1f };

    public static Form Of(string prefab) => All.FirstOrDefault(f => prefab.Contains(f.Name)) ?? All[0];
}

internal sealed class CreatureTactics(Perception perception, Motor motor, Aim aim, Gait gait, Skill skill, Random random, Action<string> log)
{
    private const int Steady = 500, TransformTime = 1500, LifeTime = 120000, NextLunge = 750, Enraged = 10000, FollowTime = 2500;
    private const float EnragedSpeed = 1.3f, Far = 30, Weak = 0.35f, LastFifth = 0.2f, Better = 1;
    private const float Return = 11;
    private const float MaxEnergy = 100, NextTravel = 1.2f;
    private readonly Dictionary<Ability, long> usedAt = [];
    private Ability? acting;
    private Contact? victim;
    private long actedAt, spawnedAt, sideUntil;
    private float energy, taken;
    private Vec3 patrol;
    private Contact? prize;
    private long prizeAt;
    private bool patrolling, jogged, blocked;
    private Actor? caught;
    private Vec3 runFrom;
    private int blow;
    private long runEnd, runAt, readyAt;
    private long heldUntil;
    private long boostedUntil;
    private Ability? opened;
    private int openedOn;
    private long openedAt;
    private Contact? watched;
    private long watchedAt;
    private float full = 1;
    private Actor? self;

    public Form Form { get; private set; } = Form.Of("");
    public string State { get; private set; } = "";
    public bool Acting => gait.Acting;
    public float SpeedRate => gait.Acting && acting?.Use == Use.Explode ? 0.508f : 1;
    public Contact? Victim => acting is not null ? victim : watched;
    public bool Aiming => acting is { Flight: > 0 } || Victim is not null;
    private Ability? Lob => Form.Abilities.FirstOrDefault(a => a.Lobbed);
    private Ability? Thrown => acting ?? (watched is null ? null : Lob);
    public float Lead => Thrown is { Flight: > 0 } a && Victim is { } v ? 0.1f + (v.Place - motor.Position).Flat / a.Flight : 0.1f;
    public Vec3? Mark => Victim is not { } v ? null : Thrown is { Blast: > 0 } a ? Aimed(a, v) : Thrown is { Lobbed: true } ? Splash.At(motor.Map, motor.Position + new Vec3(0, Eye, 0), Splash.Ahead(motor.Map, v, Lead), 0) : null;
    private Vec3? Aimed(Ability a, Contact c) => Splash.At(motor.Map, motor.Position + new Vec3(0, Eye, 0),
        Splash.Ahead(motor.Map, c, 0.1f + (c.Place - motor.Position).Flat / a.Flight), a.Blast);
    public const float Eye = 1.8f;
    public float Health => Math.Clamp(1 - taken / full, 0, 1);

    public void Reset(Actor self, long now)
    {
        Form = Form.Of(self.Prefab);
        this.self = self;
        full = self.MaxHealth;
        (energy, taken, acting, victim, spawnedAt, patrolling, sideUntil, readyAt) = (MaxEnergy, 0, null, null, now, false, 0, 0);
        boostedUntil = heldUntil = 0;
        (opened, openedAt, prize, prizeAt, watched) = (null, -100000, null, now, null);
        usedAt.Clear();
        gait.Reset();
    }

    public void Switch() { patrolling = false; motor.Stop(); }
    public void Hurt(int damage) => taken += damage;
    public void Landed(int slot, int damage, long now)
    {
        if (damage > 0)
        {
            var from = usedAt.Where(u => u.Key is { Cost: > 0, Grab: 0, Use: not Use.Boost } && now - u.Value < 3500).OrderByDescending(u => u.Value).Select(u => u.Key).FirstOrDefault();
            if (from is not null) (opened, openedOn, openedAt) = (from, slot, now);
        }
        if (acting?.Use != Use.Rush) return;
        if (damage == 0 && runEnd == 0 && now - actedAt >= Form.RushStep - 100) caught ??= perception.Get(slot)?.Actor;
    }
    public void Execute(long now)
    {
        (acting, victim, watched, sideUntil, readyAt, State) = (null, null, null, 0, 0, "executing");
        heldUntil = now + (Form.Abilities.FirstOrDefault(a => a.Grab > 0)?.Execution ?? 0);
        motor.Halt();
        gait.Reset();
    }
    public void Stop() { (acting, victim, watched, sideUntil, heldUntil) = (null, null, null, 0, 0); gait.Reset(); }
    public void Interrupt() { (acting, watched, sideUntil, readyAt, heldUntil) = (null, null, 0, 0, 0); gait.Reset(); }

    public Order Run(Choice choice, long now, float seconds, ref float facing)
    {
        energy = Math.Min(MaxEnergy, energy + Form.Energy * seconds);
        if (self is not null) taken = Math.Max(taken, full * (1 - self.Limit(now)));
        if (now - spawnedAt < TransformTime) { State = "transforming"; gait.Walk(false, now, Form.StartTime); return default; }
        if (now < heldUntil) return default;

        if (victim is not null && (!victim.Actor.Alive || perception.Get(victim.Actor.Slot) != victim)) victim = null;
        if (victim is null && acting is { Flight: > 0 })
        {
            var ahead = facing;
            victim = perception.Contacts.Where(c => c.Visible).MinBy(c => MathF.Abs(Angle.Wrap((c.Place - motor.Position).Heading - ahead)));
        }
        if (gait.Acting)
        {
            if (Chain(now, facing))
            {
                var time = blow == acting!.Blows ? acting.Last : acting.Time;
                gait.Press(acting.Bit, 0, time, now);
                readyAt = now + time;
            }
            gait.Walk(false, now, Form.StartTime);
            if (gait.Acting) return Strike(now, seconds, ref facing);
            motor.Halt();
        }
        if (now >= sideUntil) acting = null;
        if (acting is null && Form.Abilities.FirstOrDefault(a => a.Use == Use.Explode) is { } bomb && now - spawnedAt >= TransformTime + 300)
        {
            if (Prize(now) is { } next) (prize, prizeAt) = (next, now);
            if (Health <= LastFifth || now - prizeAt > 500 && perception.Left(now) > Return)
            {
                log($"{Form.Name}: self-destruct, {(Health <= LastFifth ? "about to die" : "nobody in reach is worth the time")}");
                Use_(bomb, null, now);
                return default;
            }
            if (prize is not null && perception.Get(prize.Actor.Slot) == prize)
                choice = new(prize.Visible || now - prize.SeenAt < 900 && prize.Blur == 0 ? Goal.Fight : Goal.Hunt, choice.Score, prize);
        }
        Watch(choice.Goal == Goal.Fight && choice.Contact is { Visible: true } seen ? seen : null, now);
        var order = choice.Goal switch { Goal.Fight => Fight(choice.Contact!, now, seconds, facing), Goal.Hunt => Hunt(choice.Contact!, now), _ => Patrol(now) };
        if (gait.Acting) return default;

        var moving = order.Wish.Flat > 0.05f;
        var off = moving ? Angle.Wrap(order.Wish.Heading - facing) : 0;
        if (moving)
        {
            facing = Angle.Turn(facing, order.Wish.Heading, Form.Turn * seconds);
            aim.Turn(order.Target is { } t ? (Aim.Expected(t, Lead) - motor.Position).Heading : order.Wish.Heading, 5, seconds);
        }
        else if (order.Target is { Visible: true } foe)
        {
            var heading = (foe.Place - motor.Position).Heading;
            facing = Angle.Turn(facing, heading, Form.Turn * seconds);
            aim.Turn(heading, 5, seconds);
        }
        var share = gait.Walk(moving, now, Form.StartTime);
        if (share <= 0) return new(Vec3.Along(facing), motor.Speed > 0.3f ? 0.01f : 0, Gain: 6);
        var speed = Form.Speed * (now < boostedUntil ? EnragedSpeed : 1) * share * (MathF.Abs(off) < 0.5f ? 1 : MathF.Abs(off) < 1.2f ? 0.5f : 0.15f);
        var way = MathF.Abs(off) < 0.35f ? order.Wish.Heading : facing;
        return new(Vec3.Along(way) * Math.Max(order.Wish.Flat, 0.05f), speed, Gain: 8);
    }

    private Order Strike(long now, float seconds, ref float facing)
    {
        State = acting!.Name;
        if (acting.Use == Use.Rush) return Rush(now, seconds, ref facing);
        if (victim is { } v)
        {
            var heading = ((Mark ?? Aim.Expected(v, Lead)) - motor.Position).Heading;
            aim.Turn(heading, 5, seconds);
            if (now - actedAt < 350 || now - actedAt < acting.Launch) facing = Angle.Turn(facing, heading, Form.Turn * seconds);
            if ((v.Place - motor.Position).Flat < 0.9f) return default;
        }
        var (way, time) = blow > 1 ? (NextTravel, NextLunge) : (acting.Travel, acting.Lunge);
        var left = 1 - (now - actedAt) / (float)time;
        return way <= 0 || left <= 0 ? default : new(Vec3.Along(facing), way * 2000 / time * left, Gain: 200);
    }

    private Order Rush(long now, float seconds, ref float facing)
    {
        var t = now - actedAt;
        if (runEnd == 0)
        {
            if (caught is not null || t >= Form.RushRun + Form.RushLongest)
            {
                runEnd = now;
                gait.Finish(now + Form.RushEnd);
            }
            else
            {
                var close = false;
                if (victim is { } v)
                {
                    var line = Aim.Expected(v, 0.1f + (v.Place - motor.Position).Flat / Form.RushSpeed) - motor.Position;
                    close = (v.Place - motor.Position).Flat < 0.8f;
                    aim.Turn(line.Heading, 5, seconds);
                    if (!close && (t < Form.RushRun || MathF.Abs(Angle.Wrap(line.Heading - facing)) < 1))
                        facing = Angle.Turn(facing, line.Heading, (t < Form.RushRun ? Form.Turn : 0.7f) * seconds);
                }
                if (t < Form.RushStep) { (runFrom, runAt) = (motor.Position, now); return default; }
                if (now - runAt >= 250)
                {
                    var way = motor.Position - runFrom;
                    blocked |= t > Form.RushRun + 400 && !close && way.Flat * MathF.Cos(Angle.Wrap(way.Heading - facing)) < 0.5f;
                    (runFrom, runAt) = (motor.Position, now);
                }
                if (blocked || close) { motor.Halt(); return default; }
                var speed = t < Form.RushRun ? 2 + (Form.RushBuild - 2) * (t - Form.RushStep) / (Form.RushRun - Form.RushStep) : Form.RushSpeed;
                return new(Vec3.Along(facing), speed, Gain: 20);
            }
        }
        if (caught is { } prey && (prey.Position - motor.Position).Flat < 1.1f) { motor.Halt(); return default; }
        var rest = 1 - (now - runEnd) / 600f;
        return rest <= 0 || motor.Speed < 0.1f ? default : new(Vec3.Along(facing), 5 * rest, Gain: 1);
    }

    private bool Chain(long now, float facing)
    {
        if (Form.Rank == 1 && (Health <= LastFifth || victim is { Left: > 120 } dying && Finishes(dying, now) && (dying.Place - motor.Position).Flat < 2.1f)) return false;
        if (acting is not { Chain: > 0 } || gait.Over(now) || jogged || blow >= acting.Blows || now - actedAt < acting.Chain || victim is not { Visible: true } v) return false;
        var line = v.Place - motor.Position;
        if (line.Flat > acting.Far || MathF.Abs(Angle.Wrap(line.Heading - facing)) > acting.Cone) return false;
        actedAt = now;
        blow++;
        return true;
    }

    private void Watch(Contact? c, long now)
    {
        if (c is not null && (Lob is not { } lob || (c.Place - motor.Position).Flat > lob.Far + 4)) c = null;
        if (c != watched) (watched, watchedAt) = (c, now);
    }

    private Order Fight(Contact c, long now, float seconds, float facing)
    {
        State = "chasing";
        var line = Aim.Expected(c) - motor.Position;
        var off = MathF.Abs(Angle.Wrap(line.Heading - facing));
        if (acting is null && now >= readyAt && c.Visible && !c.Actor.Protected(now + 300) && now - c.Since > skill.Reaction && MathF.Abs(line.Y - Perception.ChestHeight) < 1.6f)
        {
            Ability? best = null;
            var most = 0f;
            var rushes = Form.Abilities.Any(a => a.Use == Use.Rush);
            var risky = rushes || Health < Weak && perception.Contacts.Any(o => o != c && o.Visible && (o.Place - motor.Position).Flat < 12);
            var finisher = c.Creature || c.Left == 0 ? null : Form.Abilities.FirstOrDefault(a => a.Grab > 0 && c.Left <= a.Grab);
            var special = Form.Abilities.Any(a => a.Cost > 0 && a.Grab == 0);
            foreach (var a in Form.Abilities)
            {
                if (energy < a.Cost || now - usedAt.GetValueOrDefault(a, -100000) < a.Again || a.Lobbed && (watched != c || now - watchedAt < Steady)) continue;
                if (finisher is not null && a == finisher && risky) continue;
                if (finisher is not null && !risky && a != finisher && a.Cost > 0 && energy - a.Cost < finisher.Cost) continue;
                var follows = a.Grab > 0 && opened is not null && openedOn == c.Actor.Slot && now - openedAt < FollowTime && !risky;
                if (a.Grab > 0 && a.Use != Use.Rush && a != finisher && !follows && special && energy < 90) continue;
                var score = follows && a.Use != Use.Rush ? 96 : a.Use == Use.Explode ? Explosion(now) : a == finisher ? 100 : a.Use == Use.Rush ? CatchUp(c, line) : a.Score;
                if (line.Flat < a.Near || line.Flat > a.Far || off > a.Cone || score <= most) continue;
                if (a.Use == Use.Leap && (Aim.Expected(c, a.Impact / 1000f) - motor.Position).Flat > a.Reach) continue;
                if ((a.Use is Use.Leap or Use.Rush || a.Use == Use.Strike && a.Travel > 2) && motor.Room(facing, Math.Min(a.Travel, line.Flat)) < Math.Min(a.Travel, line.Flat) - 0.8f) continue;
                (best, most) = (a, score);
            }
            if (best is not null && (best.Cost == 0 || random.NextSingle() < seconds * 1000 / skill.Reaction)) { Use_(best, c, now); if (!best.Walking) return default; }
        }
        if (acting is null && now >= readyAt && !c.Visible && c.Blur == 0 && !c.Actor.Protected(now + 1000) && Form.Abilities.FirstOrDefault(a => a.Blast > 0) is { } rocket
            && energy >= rocket.Cost && now - usedAt.GetValueOrDefault(rocket, -100000) >= rocket.Again && line.Flat < rocket.Far && off < rocket.Cone && Aimed(rocket, c) is not null
            && random.NextSingle() < seconds * 1000 / skill.Reaction)
        {
            log($"{Form.Name}: at the wall next to them");
            Use_(rocket, c, now);
            return default;
        }
        if (c.Visible && line.Flat < 1.1f && MathF.Abs(line.Y - Perception.ChestHeight) < 1.6f) return new(default, 0, Target: c);
        if (c.Visible && motor.Map is { } map && motor.Cell >= 0 && line.Flat < 6 && map.Straight(motor.Cell, motor.Position, c.Place, -1, 3))
            return new(line with { Y = 0 }, 0, Target: c);
        return new(motor.Toward(c.Place, now), 0, Target: c);
    }

    private void Use_(Ability a, Contact? c, long now)
    {
        if (a.Use == Use.Boost) boostedUntil = now + Enraged;
        (acting, victim, actedAt, usedAt[a]) = (a, c, now, now);
        energy -= a.Cost;
        (jogged, blow, runEnd, caught, blocked) = (gait.Walking, 1, 0, null, false);
        if (!a.Walking) readyAt = now + Math.Max(a.Idle, jogged && a.Jogging > 0 ? a.Jogging : a.Time);
        if (a.Walking) { gait.Tap(a.Bit, now); sideUntil = now + a.Time; }
        else gait.Press(a.Bit, a.Second, jogged && a.Jogging > 0 ? a.Jogging : a.Time, now);
        if (c is not null && (a.Cost > 0 || a.Use == Use.Explode))
            log($"{Form.Name}: {a.Name} at {(c.Place - motor.Position).Flat:0.0} m{(a.Grab > 0 && !c.Creature && c.Left > 0 && c.Left <= a.Grab ? $" to finish ({c.Left} left)" : "")}");
    }

    private float Blast(long now)
    {
        var gauge = Math.Min(1, (now - spawnedAt) * 0.000033f);
        var share = gauge < 0.28f ? 0.35f + 0.1f * gauge / 0.28f : gauge < 0.7f ? 0.45f + 0.2f * (gauge - 0.28f) / 0.42f : 0.65f + 0.35f * (gauge - 0.7f) / 0.3f;
        return 600 * share * (now < boostedUntil ? 1.5f : 1);
    }

    private float Explosion(long now)
    {
        var caught = perception.Contacts.Where(c => c.Visible && !c.Actor.Protected(now + 300) && (c.Place - motor.Position).Flat < 2.2f && (Aim.Expected(c, 0.3f) - motor.Position).Flat < 2.1f).ToArray();
        return caught.Any(c => Finishes(c, now)) || caught.Length > 0 && (Health <= LastFifth || now - spawnedAt > LifeTime - 8000) ? 110 : 0;
    }

    private bool Finishes(Contact c, long now) => c.Left > 0 && c.Left <= Blast(now) * 0.9f;

    private Contact? Prize(long now)
    {
        (Contact? best, var most, var pace, var left) = (null, 0f, Better * perception.Pace(now), perception.Left(now));
        foreach (var c in perception.Contacts)
        {
            var line = c.Place - motor.Position;
            if (c.Sure(now) < 0.3f || c.Actor.Protected(now + 2500) || line.Flat > Far) continue;
            var way = Math.Max(0, line.Flat + MathF.Abs(line.Y) * 2 - 1.8f) / (now < boostedUntil ? 3.5f : 2.7f);
            var blows = Finishes(c, now + (long)(way * 1000)) ? 0 : MathF.Ceiling(c.Rest / 120f);
            var time = 0.4f + way + blows * 0.95f;
            if (time > left) continue;
            var least = pace * Math.Min(1, Math.Max(0, left - Return) / time);
            var rate = perception.Worth(c, Form.Rank) * MathF.Exp(-time / (30 * Math.Max(Health, 0.05f))) / time;
            if (c == prize) rate *= 1.3f;
            if (rate > Math.Max(most, least)) (best, most) = (c, rate);
        }
        return best;
    }

    private static float CatchUp(Contact c, Vec3 line)
    {
        var away = line.Flat < 0.1f ? 0 : (c.Velocity.X * line.X + c.Velocity.Z * line.Z) / line.Flat;
        return line.Flat > 6 || away > 1.5f ? 75 : 0;
    }

    private Order Hunt(Contact c, long now)
    {
        State = "creature: hunting";
        if ((c.Place - motor.Position).Flat < 1.5f || motor.GaveUp(c.Place, now)) { c.SeenAt = -100000; return default; }
        var wish = motor.Toward(c.Place, now);
        if (motor.Arrived) c.SeenAt = -100000;
        return new(wish, 0);
    }

    private Order Patrol(long now)
    {
        State = "creature: searching";
        if (perception.Hunch(now, motor.Position, skill.Scent) is { } hunch) (patrol, patrolling) = (hunch, true);
        if (motor.Map is null) return default;
        if (!patrolling || motor.Arrived || motor.GaveUp(patrol, now))
            (patrol, patrolling) = (motor.Map.Spawns[random.Next(motor.Map.Spawns.Length)], true);
        return new(motor.Toward(patrol, now), 0);
    }
}
