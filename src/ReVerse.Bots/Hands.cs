namespace ReVerse.Bots;

internal sealed class Hands(Skill skill, Random random)
{
    private const int AttackHold = 100, ReloadHold = 500, DodgeHold = 200;
    private const int SprayInterval = 100;
    public const int DodgeTime = 740;
    private const int DodgeGap = 820;
    private int staminaMax = 2, charge = 5000;
    private float stamina = 2;
    private long chargedAt;
    private const uint SpreadTable = 0x21340007;
    private const int SwitchTime = 1100, Doubt = 30;
    private const int SkillHold = 500, SkillRest = 150;
    private const uint DualWord = 0x20d;
    private const ushort DualBit = 0x10;
    public const int DualTime = 10000, DualRounds = 12, DualInterval = 167;
    private const int DualDraw = 820, DualBack = 600, DualLoad = 1400, DualSlow = 300, DualRest = 1000;
    private long dualUntil, changeAt;
    private int dual;
    private const uint StancePart = 0x10000;
    private const int StanceInterval = 83;
    private long stanceUntil;
    private const int DartDraw = 1350, DartLoad = 750, DartEnd = 500, DartWait = 6000;
    private enum Darts { None, Draw, First, Load, Second, End }
    private Darts darts;
    private long dartAt;
    private const int RushTime = 2000, RushHit = 950;
    public const float RushSpeed = 5.6f;
    private long clock;
    private readonly long[] usedAt = [-1, -1];
    private long rushUntil;
    private int thrown;
    public uint Shell { get; private set; }
    private Survivor who = Survivor.Jill;
    private readonly long[] skillReady = new long[2];
    private const int BlowTime = 450;
    private long skillBusy, blowUntil;
    public Survivor Who => who;
    public int Full => who.Primary.Magazine;
    private int PistolFull => who.Sidearm.Magazine;
    private uint Rifle => 0x200u | (uint)who.Primary.Index;
    private uint Pistol => 0x100u | (uint)who.Sidearm.Index;

    private long until, nextShot, reloadUntil, dodgedAt = -100000, drawnAt = -100000;
    private float dodgeWay;
    private long shotAt = -100000;
    private byte fireId;
    private int loading;
    private long droppedAt;
    private int dropped;
    private long loadedAt;
    private int loaded;
    private int rifle = 30, pistol = 15, misses;

    public int Burst { get; private set; }
    public Trigger Trigger { get; private set; }
    public byte TriggerId { get; private set; }
    public bool Sidearm { get; private set; }
    public bool SidearmFails { get; private set; }
    public bool Dual => dualUntil > 0;
    public bool Stance => stanceUntil > 0;
    public bool Dart => darts != Darts.None;
    public bool DartReady => darts is Darts.First or Darts.Second;
    public bool Cloaked(long now) => Lasting(SkillKind.Cloak, now);
    public bool Rushing(long now) => now < rushUntil;
    public int Rounds
    {
        get => Dual ? dual : Dart ? DartReady ? 1 : 0 : Stance ? Full : Sidearm ? pistol : rifle;
        private set { value = Math.Max(value, 0); if (Dual) dual = value; else if (Dart || Stance) return; else if (Sidearm) pistol = value; else rifle = value; }
    }
    public Gun Gun => Dual ? who.Sidearm with { Ideal = 9, Far = 22 } : Sidearm ? who.Sidearm : who.Primary;
    public ushort Skills => Dual ? DualBit : (ushort)(Bits(0) | Bits(1) << 4 | (Stance ? 0x20 : 0));
    private int Bits(int slot)
    {
        var s = slot == 0 ? who.First : who.Second;
        if (s.Kind == SkillKind.Dart) return darts switch { Darts.Draw => 1, Darts.First or Darts.Load => 3, Darts.Second => 0xb, Darts.End => 9, _ => 0 };
        if (usedAt[slot] < 0) return 0;
        var ms = clock - usedAt[slot];
        foreach (var (time, bits) in s.Word)
            if (ms < time) return bits; else ms -= time;
        return 0;
    }

    private bool Lasting(SkillKind kind, long now) =>
        who.First.Kind == kind && usedAt[0] >= 0 && now - usedAt[0] < who.First.Lasts * 1000L
        || who.Second.Kind == kind && usedAt[1] >= 0 && now - usedAt[1] < who.Second.Lasts * 1000L;
    public int RifleRounds => rifle;
    private int Capacity => Dual ? DualRounds : Sidearm ? PistolFull : Full;
    private bool Free => Dual || Sidearm;
    public int Reserve { get; private set; } = 38;
    public float DodgeHeading { get; private set; }

    public void Reset(string prefab = "Jill", long now = 0)
    {
        who = Survivor.Of(prefab);
        (staminaMax, charge, stamina, chargedAt) = (who.Stamina, who.Charge, who.Stamina, now);
        (skillReady[0], skillReady[1], skillBusy) = (now + who.First.Cooldown * 500L, now + who.Second.Cooldown * 500L, 0);
        (dualUntil, changeAt, dual, blowUntil, shotAt) = (0, 0, 0, 0, -100000);
        (usedAt[0], usedAt[1], stanceUntil, darts, rushUntil, thrown, Shell, clock) = (-1, -1, 0, Darts.None, 0, 0, 0, now);
        Burst = 0;
        (until, nextShot, reloadUntil, dodgedAt, fireId, Trigger, TriggerId) = (0, 0, 0, -100000, 0, Trigger.None, 0);
        (rifle, pistol, Reserve, loading, Sidearm, misses, droppedAt, loadedAt) = (Full, PistolFull, who.Reserve, 0, false, 0, -100000, -100000);
    }

    public bool Reloading(long now) => now < reloadUntil;
    public bool Dodging(long now) => now - dodgedAt < DodgeTime;
    public bool CanDodge(long now) => Trigger is Trigger.None && now >= blowUntil && now - dodgedAt > DodgeGap && Charged(now) >= 1 && !Rushing(now);
    public float Charged(long now)
    {
        if (now > chargedAt) (stamina, chargedAt) = (Math.Min(staminaMax, stamina + (now - chargedAt) / (float)charge), now);
        return stamina;
    }

    public void Magazine(bool sidearm, bool exact, int rounds, long now)
    {
        if (Dual)
        {
            if (sidearm) pistol = Math.Clamp(exact ? rounds : pistol + rounds, 0, PistolFull);
            else rifle = Math.Clamp(exact ? rounds : rifle + rounds, 0, Full);
            return;
        }
        if (Dart && sidearm || Stance && !sidearm) return;
        if (!exact && rounds < 0 && sidearm == Sidearm)
        {
            bool Was(int count) => rounds < -1 || count == 1;
            if (loading > 0 && Was(loading)) { Interrupt(now); return; }
            if (now - droppedAt < 1000 && Was(dropped)) return;
            if (rounds < -1 || loaded == 1 && now - loadedAt < 1000 && Trigger != Trigger.Attack)
                if (!sidearm) Reserve += Math.Min(-rounds, rifle);
        }
        if (exact && sidearm == Sidearm) Interrupt(now);
        if (exact && !sidearm && rounds > rifle + (Full == 1 && now - shotAt > 1000 ? 0 : 1)) Reserve = Math.Max(Reserve - (rounds - rifle), 0);
        var held = exact ? rounds : (sidearm ? pistol : rifle) + rounds;
        if (sidearm) pistol = Math.Clamp(held, 0, PistolFull);
        else rifle = Math.Clamp(held, 0, Full);
    }

    public void Landed() => misses = 0;

    public bool Draw(bool sidearm, long now)
    {
        if (Dual || Dart || Stance || sidearm == Sidearm || sidearm && SidearmFails || Trigger != Trigger.None || Dodging(now)) return false;
        Interrupt(now);
        (Sidearm, misses) = (sidearm, 0);
        nextShot = Math.Max(nextShot, now + SwitchTime);
        drawnAt = now;
        return true;
    }

    public void Drop(long now)
    {
        Interrupt(now);
        if (Dodging(now)) dodgedAt = now - DodgeTime;
        BreakOff(now);
        if (Trigger != Trigger.None) Release();
    }

    private void BreakOff(long now)
    {
        if (now < skillBusy) for (var i = 0; i < 2; i++) if (usedAt[i] >= 0 && now - usedAt[i] < (i == 0 ? who.First : who.Second).Busy) usedAt[i] = -1;
        (skillBusy, rushUntil) = (Math.Min(skillBusy, now), 0);
        if (Stance) EndStance(now);
    }

    private void EndStance(long now)
    {
        if (Trigger == Trigger.Attack) Release();
        stanceUntil = 0;
        var slot = who.First.Kind == SkillKind.Stance ? 0 : 1;
        (usedAt[slot], skillReady[slot]) = (-1, now + (slot == 0 ? who.First : who.Second).Cooldown * 1000L);
    }

    public void RushLanded(long now)
    {
        if (!Rushing(now)) return;
        (rushUntil, skillBusy) = (0, now + RushHit);
    }

    private void Interrupt(long now)
    {
        if (loading > 0) (droppedAt, dropped) = (now, loading);
        (loading, reloadUntil) = (0, Math.Min(reloadUntil, now));
    }

    public void Carried(int rounds) => Reserve = Math.Max(rounds, 0);
    public void Found(int rounds) => Reserve += rounds;

    public void Tick(long now)
    {
        clock = now;
        if (loading > 0 && now >= reloadUntil)
        {
            loading = Math.Min(Free ? loading : Math.Min(loading, Reserve), Capacity - Rounds);
            Rounds += loading;
            if (!Free) Reserve -= loading;
            (loaded, loadedAt, loading) = (loading, now, 0);
        }
        if (Trigger != Trigger.None && now >= until) Release();
        if (Dual && now >= dualUntil) EndDual(now);
        if (Stance && now >= stanceUntil) EndStance(now);
        if (Dart && now >= dartAt) NextDart(now);
        if (changeAt > 0 && now >= changeAt && Trigger == Trigger.None) { changeAt = 0; Set(Trigger.ChangeWeapon, now + 10); }
    }

    private void NextDart(long now)
    {
        (darts, dartAt) = darts switch
        {
            Darts.Draw => (Darts.First, now + DartWait),
            Darts.Load => (Darts.Second, now + DartWait),
            Darts.End => (Darts.None, 0),
            _ => (Darts.End, now + DartEnd)
        };
        if (darts == Darts.End) skillReady[0] = now + who.First.Cooldown * 1000L + DartEnd;
        nextShot = now + (darts == Darts.None ? 100 : 0);
    }

    private void EndDual(long now)
    {
        if (Trigger is Trigger.Attack or Trigger.Reload) Release();
        (loading, reloadUntil, dualUntil) = (0, Math.Min(reloadUntil, now), 0);
        (nextShot, drawnAt, changeAt) = (now + DualBack, now, now + 10);
        var slot = who.First.Kind == SkillKind.Dual ? 0 : 1;
        skillReady[slot] = now + (slot == 0 ? who.First : who.Second).Cooldown * 1000L + DualRest;
    }

    private void Release()
    {
        if (Trigger == Trigger.Attack && Dart) (darts, dartAt) = darts == Darts.First ? (Darts.Load, clock + DartLoad) : (Darts.End, clock + DartEnd);
        else if (Trigger == Trigger.Attack) Rounds--;
        if (darts == Darts.End) skillReady[0] = clock + who.First.Cooldown * 1000L + DartEnd;
        Burst = 0;
        Set(Trigger.None, 0);
    }

    private void Set(Trigger value, long end)
    {
        Trigger = value;
        TriggerId++;
        until = end;
    }

    public bool Spray => (skill.Spray || who.Name == "Lobo") && !Dart && (Dual || !Sidearm && who.Primary.Automatic);

    public bool Shoot(long now)
    {
        var firing = Trigger == Trigger.Attack;
        if (now < nextShot || now < skillBusy || Reloading(now) || Dodging(now) || Rounds <= (firing ? 1 : 0)) return false;
        var spray = Spray;
        var pace = Dual ? DualInterval : Stance ? StanceInterval : SprayInterval;
        if (Trigger != Trigger.None && !(firing && spray)) return false;
        shotAt = now;
        if (firing) Rounds--;
        Burst = firing ? Burst + 1 : 0;
        if (Sidearm && !Dual && ++misses >= Doubt) SidearmFails = true;
        Set(Trigger.Attack, now + (spray ? pace + 50 : AttackHold));
        fireId = (byte)(fireId + 1 & 15);
        nextShot = !spray ? now + (long)((Dual ? DualSlow : Gun.Interval) / skill.Burst * (skill.Sharp ? 1 : 0.9 + random.NextDouble() * 0.3))
            : firing && now - nextShot < 50 ? Math.Max(nextShot + pace, now + pace - 20) : now + pace;
        return true;
    }

    public void Pause(long time) => nextShot = Math.Max(nextShot, time);

    public bool Reload(long now)
    {
        if (Dart || Stance || Trigger != Trigger.None || Reloading(now) || Dodging(now) || now < skillBusy || now - drawnAt < SwitchTime || Rounds >= Capacity
            || !Free && Reserve <= 0) return false;
        (loading, reloadUntil) = (Free ? Capacity - Rounds : Math.Min(Capacity - Rounds, Reserve), now + (Dual ? DualLoad : Gun.Load));
        Set(Trigger.Reload, now + ReloadHold);
        return true;
    }

    public bool Dodge(long now, float heading)
    {
        if (!CanDodge(now)) return false;
        (dodgedAt, DodgeHeading, dodgeWay) = (now, heading, DodgeLength(heading));
        stamina -= 1;
        BreakOff(now);
        Set(Trigger.Dodge, now + DodgeHold);
        Interrupt(now);
        return true;
    }

    public SurvivorSkill Skill(int slot) => slot == 0 ? who.First : who.Second;
    public bool SkillReady(int slot, long now) => now >= skillReady[slot] && Trigger is Trigger.None && !Dodging(now) && now >= skillBusy
        && !Dart && !Stance && !Dual && (!Reloading(now) || Skill(slot).Kind == SkillKind.Stance)
        && Skill(slot).Kind switch { SkillKind.Dart => Sidearm && now - drawnAt > SwitchTime, SkillKind.Stance => !Sidearm, _ => true };
    public long SkillIn(int slot, long now) => Math.Max(0, skillReady[slot] - now);
    public long SkillSince(int slot) => skillReady[slot];
    public bool Busy(long now) => now < skillBusy;
    public bool Placing(long now) => Busy(now) && (usedAt[0] > usedAt[1] ? who.First : who.Second).Kind == SkillKind.Decoy;

    public bool UseSkill(int slot, long now)
    {
        if (!SkillReady(slot, now)) return false;
        var s = Skill(slot);
        if (s.Kind == SkillKind.Dual)
        {
            (dualUntil, dual, changeAt, nextShot, drawnAt) = (now + DualTime, DualRounds, now + 10, now + DualDraw, now);
            skillReady[slot] = dualUntil + 1;
            return true;
        }
        if (s.Kind == SkillKind.Stance)
        {
            Interrupt(now);
            (stanceUntil, usedAt[slot], changeAt, nextShot, drawnAt) = (now + s.Lasts * 1000L, now, now + 10, now + 300, now);
            return true;
        }
        if (Survivor.Bit(slot, s) is var bit and not Trigger.None) Set(bit, now + SkillHold);
        if (s.Kind == SkillKind.Dart)
        {
            (darts, dartAt, skillReady[slot]) = (Darts.Draw, now + DartDraw, long.MaxValue);
            return true;
        }
        usedAt[slot] = now;
        if (s.Shell > 0) Shell = (uint)s.Shell << 16 | (uint)++thrown;
        if (s.Kind == SkillKind.Charge) rushUntil = now + RushTime;
        skillReady[slot] = now + s.Busy + SkillRest + s.Cooldown * 1000L + (s.Kind is SkillKind.Sense or SkillKind.Cloak ? s.Lasts * 1000L : 0);
        if (s.Damage > 0) blowUntil = now + BlowTime;
        skillBusy = now + s.Busy;
        return true;
    }

    private const float FullDodge = 5.28f;
    private static readonly float[] DodgeShare = [0.016f, 0.087f, 0.18f, 0.277f, 0.381f, 0.485f, 0.571f, 0.656f, 0.732f, 0.798f, 0.853f, 0.899f, 0.935f, 0.962f, 0.982f, 1];

    public float Body { get; set; }

    public float DodgeLength(float heading)
    {
        var side = MathF.Abs(Angle.Wrap(heading - Body)) / (MathF.PI / 2) % 1;
        return FullDodge * MathF.Sqrt((1 - side) * (1 - side) + side * side);
    }

    public float DodgeSpeed(long now, float seconds)
    {
        return seconds <= 0 ? 0 : dodgeWay * (Share(now - dodgedAt) - Share(now - dodgedAt - seconds * 1000)) / seconds;

        static float Share(float ms)
        {
            if (ms <= 0) return DodgeShare[0] * Math.Max(0, 1 + ms / 17);
            var i = Math.Min((int)(ms / 50), DodgeShare.Length - 2);
            return Math.Min(1, DodgeShare[i] + (DodgeShare[i + 1] - DodgeShare[i]) * (ms / 50 - i));
        }
    }

    public bool DodgeStarts(long now) => now == dodgedAt;

    public uint WeaponSync => Dual ? (uint)dual << 24 | DualWord : Stance ? (uint)rifle << 24 | StancePart | Rifle
        : Dart && darts is not (Darts.Draw or Darts.End) ? (DartReady ? 1u << 24 : 0) | Pistol : (uint)(Rounds + loading) << 24 | (Sidearm ? Pistol : Rifle);
    public uint Spread => SpreadTable | (Trigger == Trigger.Attack ? UserCommand.FireBits(fireId) : 0);
}

internal sealed class Aim(Skill skill, Random random)
{
    private const float HeadLift = 0.27f;
    private float rate;
    private Vec3 error, errorGoal;
    private long nextError;
    public float Look { get; private set; }

    public void Reset(float heading) => (Look, rate, error) = (heading, 0, default);

    public void Turn(float heading, float fastest, float seconds)
    {
        var wanted = Math.Clamp(Angle.Wrap(heading - Look) * Math.Min(skill.Snap, Math.Max(14, 0.8f / seconds)), -fastest, fastest);
        rate += Math.Clamp(wanted - rate, -skill.Swing * seconds, skill.Swing * seconds);
        Look = Angle.Wrap(Look + rate * seconds);
    }

    public static Vec3 Expected(Contact c, float lead = 0.1f) => c.Place + c.Velocity * lead + new Vec3(0, Perception.ChestHeight, 0);

    public Vec3 Point(Vec3 eye, Contact? target, int burst, long now, float lead = 0.1f)
    {
        if (now >= nextError)
        {
            nextError = now + random.Next(150, 400);
            errorGoal = new((random.NextSingle() - 0.5f) * 2, (random.NextSingle() - 0.5f) * 2, (random.NextSingle() - 0.5f) * 2);
        }
        error += (errorGoal - error) * 0.15f;
        var line = target is null ? Vec3.Along(Look) * 10 : Expected(target, lead) - eye;
        var spread = skill.AimError * Math.Min(1 + burst * 0.12f, 2.5f);
        if (target is { Creature: false } && line.Flat * spread < 0.17f) line += new Vec3(0, HeadLift, 0);
        var flat = Vec3.Along(Look) * line.Flat;
        return eye + (flat with { Y = line.Y }) + error * (Math.Max(line.Length, 0.5f) * spread);
    }
}
