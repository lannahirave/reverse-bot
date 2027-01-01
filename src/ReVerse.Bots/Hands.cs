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
    private const int StanceInterval = 83, StanceDraw = 700;
    private long stanceUntil, stanceAt = -1;
    private bool stanceMark;
    private const ushort HeatBit = 0x100;
    private const int HeatAfter = 517, HeatStays = 3270;
    private long burstAt, heatUntil;
    private bool dodgeLoads;
    private const int DartDraw = 1283, DartLoad = 815, DartAway = 280, DartEnd = 300, DartWait = 12000;
    private const int DartSeen = 100;
    private const int DartLoadKey = 617, DartHold = 500, Frame = 16;
    private enum Darts { None, Draw, First, Load, Second, Away, End }
    private Darts darts;
    private long dartFrom, dartAt, keyAt;
    private bool dartHit;
    private const uint HeavySlot = 0x300;
    private const int HeavyBack = 860;
    private long heavyShot = -1;
    private Heavy? spare;
    private long held;
    private bool heavyGone;
    private const int RushTime = 2000;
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
    public bool StanceStarts(long now) => now == stanceAt;
    public bool Dart => darts != Darts.None;
    public bool DartReady => (darts is Darts.First or Darts.Second) && Trigger != Trigger.Attack;
    public bool DartHits { set { if (darts == Darts.First && Trigger == Trigger.Attack) dartHit = value; } }
    public bool Cloaked(long now) => Lasting(SkillKind.Cloak, now);
    public bool Rushing(long now) => now < rushUntil;
    public int Rounds
    {
        get => HeavyOut ? 1 : Dual ? dual : Dart ? DartReady ? 1 : 0 : Stance ? Full : Sidearm ? pistol : rifle;
        private set { value = Math.Max(value, 0); if (HeavyOut) return; else if (Dual) dual = value; else if (Dart || Stance) return; else if (Sidearm) pistol = value; else rifle = value; }
    }
    public Gun Gun => HeavyOut ? Heavy!.Gun : Dual ? who.Sidearm with { Ideal = 9, Far = 22 } : Sidearm || Dart ? who.Sidearm : who.Primary;
    public ushort Skills => Dual ? DualBit : (ushort)(Bits(0) | Bits(1) << 4 | (stanceMark ? 0x20 : 0) | (clock < heatUntil ? HeatBit : 0));
    private const int ToughDraw = 600;
    private int Bits(int slot)
    {
        var s = slot == 0 ? who.First : who.Second;
        if (s.Kind == SkillKind.Dart) return darts switch
        {
            Darts.Draw => 1, Darts.First or Darts.Load => 3, Darts.Second => 0xb,
            Darts.Away => dartHit ? 0xb : 3, Darts.End => dartHit ? 9 : 1, _ => 0
        };
        if (usedAt[slot] < 0) return 0;
        var ms = clock - usedAt[slot];
        if (s.Kind == SkillKind.Armor) return ms >= who.ToughTime ? 0 : ms < ToughDraw ? 1 : 3;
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
        (skillReady[0], skillReady[1], skillBusy) = (now + who.Recharge(0) / 2, now + who.Recharge(1) / 2, 0);
        (dualUntil, changeAt, dual, blowUntil, shotAt) = (0, 0, 0, 0, -100000);
        (usedAt[0], usedAt[1], stanceUntil, darts, rushUntil, thrown, Shell, clock) = (-1, -1, 0, Darts.None, 0, 0, 0, now);
        (stanceAt, stanceMark, heatUntil, dartHit) = (-1, false, 0, false);
        (Burst, dodgeLoads) = (0, false);
        (Heavy, spare, HeavyOut, heavyShot, heavyGone, held) = (null, null, false, -1, false, 0);
        (until, nextShot, reloadUntil, dodgedAt, fireId, Trigger, TriggerId) = (0, 0, 0, -100000, 0, Trigger.None, 0);
        (rifle, pistol, Reserve, loading, Sidearm, misses, droppedAt, loadedAt) = (Full, PistolFull, who.Reserve, 0, false, 0, -100000, -100000);
    }

    public bool Reloading(long now) => now < reloadUntil;
    public bool Dodging(long now) => now - dodgedAt < DodgeTime;
    public bool DodgeLoads => who.DodgeLoads && Sidearm && !Dual && !HeavyOut;
    public bool CanDodge(long now) => Trigger is Trigger.None && now >= blowUntil && now - dodgedAt > DodgeGap && Charged(now) >= 1 && !Rushing(now)
        && Doing(now) is not { Kind: SkillKind.Hook };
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
        if (exact && !sidearm && rounds > rifle + (now - shotAt > 1000 ? 0 : 1)) Reserve = Math.Max(Reserve - (rounds - rifle), 0);
        var held = exact ? rounds : (sidearm ? pistol : rifle) + rounds;
        if (sidearm) pistol = Math.Clamp(held, 0, PistolFull);
        else rifle = Math.Clamp(held, 0, Full);
    }

    public void Landed() => misses = 0;

    public bool Draw(bool sidearm, long now)
    {
        if (HeavyOut || Dual || Dart || Stance || sidearm == Sidearm || sidearm && SidearmFails || Trigger != Trigger.None || Dodging(now) || Busy(now)) return false;
        Interrupt(now);
        (Sidearm, misses) = (sidearm, 0);
        nextShot = Math.Max(nextShot, now + SwitchTime);
        drawnAt = now;
        return true;
    }

    public Heavy? Heavy { get; private set; }
    public float Lead(float distance) => HeavyOut ? 0.1f + Heavy!.Flight(distance) : skill.Sharp && !Dart && !Gun.Flies ? -1 : 0.1f;
    public float Lift(float distance) => HeavyOut && Heavy!.Flight(distance) is var t ? Heavy!.Drop * t * t : 0;
    public bool HeavyOut { get; private set; }
    public void Arm(Heavy? heavy) { if (Heavy is null) Heavy = heavy; else spare ??= heavy; }

    public bool Swap(bool heavy, long now)
    {
        if (Heavy is null || heavy == HeavyOut || Dual || Dart || Stance || Trigger != Trigger.None || Dodging(now) || Busy(now) || Reloading(now) || now < changeAt || now - drawnAt < SwitchTime || now < held) return false;
        (HeavyOut, nextShot, drawnAt) = (heavy, Math.Max(nextShot, now + SwitchTime), now);
        Set(Trigger.ChangeWeapon, now + 10);
        return true;
    }

    public void Hold(long until) => held = until;

    public void Drop(long now)
    {
        Interrupt(now);
        if (Dodging(now)) (dodgedAt, dodgeLoads) = (now - DodgeTime, false);
        BreakOff(now);
        blowUntil = Math.Min(blowUntil, now);
        if (Trigger != Trigger.None) Release();
        if (darts is Darts.Draw or Darts.Load or Darts.Away) { EndDart(now); (darts, dartAt) = (Darts.None, 0); }
    }

    private void BreakOff(long now)
    {
        if (now < skillBusy) for (var i = 0; i < 2; i++) if (usedAt[i] >= 0 && Skill(i).Kind != SkillKind.Armor && now - usedAt[i] < (i == 0 ? who.First : who.Second).Busy) usedAt[i] = -1;
        (skillBusy, rushUntil) = (Math.Min(skillBusy, now), 0);
        if (Stance) EndStance(now);
    }

    private void EndStance(long now)
    {
        if (Trigger == Trigger.Attack) Release();
        stanceUntil = 0;
        var slot = who.First.Kind == SkillKind.Stance ? 0 : 1;
        (usedAt[slot], skillReady[slot]) = (-1, now + who.Recharge(slot));
    }

    private void Interrupt(long now)
    {
        if (loading > 0) (droppedAt, dropped) = (now, loading);
        (loading, reloadUntil) = (0, Math.Min(reloadUntil, now));
    }

    public void Carried(int rounds) => Reserve = Math.Max(rounds, 0);
    public void Found() => Reserve = Math.Min(Reserve + who.Primary.Box, who.Primary.Most);

    public void Tick(long now)
    {
        clock = now;
        if (heavyGone && now > heavyShot) (Heavy, spare, HeavyOut, heavyGone) = (spare, null, false, false);
        if (dodgeLoads && !Dodging(now)) (pistol, dodgeLoads) = (PistolFull, false);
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
        if (DartReady && now >= dartAt) { if (!Shoot(now)) dartAt = now + 100; }
        else if (Dart && now >= dartAt && Trigger != Trigger.Attack) NextDart(now);
        if (Dart) DartKey(now);
        if (who.Name == "Lobo" && Trigger == Trigger.Attack && Burst > 0 && now - burstAt >= HeatAfter) heatUntil = shotAt + HeatStays;
        if (changeAt > 0 && now >= changeAt && Trigger == Trigger.None) { changeAt = 0; Set(Trigger.ChangeWeapon, now + 10); }
    }

    private void NextDart(long now)
    {
        (darts, dartAt, dartFrom) = darts switch
        {
            Darts.Draw => (Darts.First, now + DartWait, now),
            Darts.Load => (Darts.Second, now + DartWait, now),
            Darts.Away => (Darts.End, now + DartEnd, now),
            _ => (Darts.None, 0L, now)
        };
        if (darts is Darts.First or Darts.Second) nextShot = now + DartSeen;
        if (darts == Darts.End) EndDart(now);
        if (darts == Darts.None && Trigger != Trigger.None) Set(Trigger.None, 0);
    }

    private void EndDart(long now)
    {
        skillReady[0] = now + who.Recharge(0) + DartEnd;
        if (Sidearm) nextShot = Math.Max(nextShot, now + DartEnd + 100); else (nextShot, drawnAt) = (now + SwitchTime, now);
    }

    private void DartKey(long now)
    {
        if (Trigger is Trigger.Attack or Trigger.Dodge) return;
        var ms = now - dartFrom;
        var key = darts switch
        {
            Darts.Draw => ms < Frame ? Trigger.Skill1Upper : ms < Frame * 3 ? Trigger.ChangeWeapon : ms < DartLoadKey ? Trigger.None : Trigger.LoadDart,
            Darts.Load => ms < DartHold ? Trigger.Skill1Upper : Trigger.LoadDart,
            Darts.Away => Trigger.Skill1Upper,
            Darts.End => ms < Frame ? Trigger.ChangeWeapon : Trigger.None,
            _ => Trigger.None
        };
        if (key == Trigger && !(key is Trigger.LoadDart or Trigger.ChangeWeapon && now - keyAt >= Frame)) return;
        keyAt = now;
        Set(key, long.MaxValue);
    }

    private void EndDual(long now)
    {
        if (Trigger is Trigger.Attack or Trigger.Reload) Release();
        (loading, reloadUntil, dualUntil) = (0, Math.Min(reloadUntil, now), 0);
        (nextShot, drawnAt, changeAt) = (now + DualBack, now, now + 10);
        var slot = who.First.Kind == SkillKind.Dual ? 0 : 1;
        skillReady[slot] = now + who.Recharge(slot) + DualRest;
    }

    private void Release()
    {
        if (Trigger == Trigger.Attack && Dart)
            (darts, dartFrom, dartAt) = darts == Darts.First && dartHit ? (Darts.Load, clock, shotAt + DartLoad) : (Darts.Away, clock, shotAt + DartAway);
        else if (Trigger == Trigger.Attack && shotAt != heavyShot) Rounds--;
        Burst = 0;
        Set(Trigger.None, 0);
    }

    private void Set(Trigger value, long end)
    {
        Trigger = value;
        TriggerId++;
        until = end;
    }

    public bool Spray => (skill.Spray || who.Name == "Lobo") && !Dart && !HeavyOut && (Dual || !Sidearm && who.Primary.Automatic);

    public bool Shoot(long now)
    {
        var firing = Trigger == Trigger.Attack;
        if (heavyGone || now < held || now < nextShot || now < skillBusy || Reloading(now) || Dodging(now) || Rounds <= (firing ? 1 : 0)) return false;
        var spray = Spray;
        var pace = Dual ? DualInterval : Stance ? StanceInterval : SprayInterval;
        if (Trigger != Trigger.None && !(firing && spray)) return false;
        shotAt = now;
        if (HeavyOut)
        {
            (heavyShot, heavyGone, Burst, changeAt, nextShot, drawnAt) = (now, true, 0, now + HeavyBack, now + SwitchTime, now);
            if (Heavy!.Shell > 0) Shell = (uint)Heavy.Shell << 16 | (uint)++thrown;
            Set(Trigger.Attack, now + AttackHold);
            fireId = (byte)(fireId + 1 & 15);
            return true;
        }
        if (firing) Rounds--;
        Burst = firing ? Burst + 1 : 0;
        if (!firing) burstAt = now;
        if (Sidearm && !Dual && ++misses >= Doubt) SidearmFails = true;
        Set(Trigger.Attack, now + (Dart ? Frame : spray ? pace + 50 : AttackHold));
        fireId = (byte)(fireId + 1 & 15);
        nextShot = !spray && skill.Spray && Gun.Rapid > 0 ? now + Gun.Rapid : !spray ? now + (long)((Dual ? DualSlow : Gun.Interval) / skill.Burst * (skill.Sharp ? 1 : 0.9 + random.NextDouble() * 0.3))
            : firing && now - nextShot < 50 ? Math.Max(nextShot + pace, now + pace - 20) : now + pace;
        return true;
    }

    public void Pause(long time) => nextShot = Math.Max(nextShot, time);

    public bool Reload(long now)
    {
        if (now < held || HeavyOut || Dart || Stance || Trigger != Trigger.None || Reloading(now) || Dodging(now) || now < skillBusy || now - drawnAt < SwitchTime || Rounds >= Capacity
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
        dodgeLoads = DodgeLoads;
        return true;
    }

    public SurvivorSkill Skill(int slot) => slot == 0 ? who.First : who.Second;
    public bool SkillReady(int slot, long now) => now >= skillReady[slot] && now >= held && Trigger is Trigger.None && !Dodging(now) && now >= skillBusy
        && !Dart && !Stance && !Dual && !HeavyOut && (!Reloading(now) || Skill(slot).Kind == SkillKind.Stance)
        && Skill(slot).Kind switch { SkillKind.Dart => now - drawnAt > SwitchTime, SkillKind.Stance => !Sidearm,
            SkillKind.Hook => !Sidearm && rifle > 0, _ => true };
    public long SkillIn(int slot, long now) => Math.Max(0, skillReady[slot] - now);
    public bool Busy(long now) => now < skillBusy;
    public bool Jogging { get; set; }
    private int version;
    public int SkillVersion(long now) => SkillStarts(now) ? version : 0;
    public bool SkillStarts(long now) => Busy(now) && now == Math.Max(usedAt[0], usedAt[1]);
    private const float Coughing = 3;
    public float Pace(long now) => Doing(now) is not { } s ? now < held ? Coughing : 99 : s.Kind is SkillKind.Mine or SkillKind.Deploy && version != 0 ? version == SurvivorSkill.Jogging ? 2.3f : 1.2f : s.Pace;
    public SurvivorSkill? Doing(long now) => !Busy(now) ? null : usedAt[0] > usedAt[1] ? who.First : who.Second;
    public bool Placing(long now) => Doing(now) is { Aimed: true };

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
            (stanceUntil, usedAt[slot], changeAt, nextShot, drawnAt) = (now + s.Lasts * 1000L, now, now + 10, now + StanceDraw, now);
            (stanceAt, stanceMark) = (now, true);
            return true;
        }
        if (s.Kind == SkillKind.Dart)
        {
            (darts, dartFrom, dartAt, dartHit, skillReady[slot]) = (Darts.Draw, now, now + DartDraw, false, long.MaxValue);
            DartKey(now);
            return true;
        }
        if (Survivor.Bit(slot, s) is var bit and not Trigger.None) Set(bit, now + SkillHold);
        (usedAt[slot], version) = (now, s.Version(Jogging));
        if (s.Shell > 0) Shell = (uint)s.Shell << 16 | (uint)++thrown;
        if (s.Kind == SkillKind.Charge) (rushUntil, stanceMark) = (now + RushTime, false);
        skillReady[slot] = now + s.Busy + SkillRest + who.Recharge(slot) + (s.Kind is SkillKind.Sense or SkillKind.Cloak ? s.Lasts * 1000L : s.Kind == SkillKind.Armor ? who.ToughTime - s.Busy : 0);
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

    public uint WeaponSync => HeavyOut ? 1u << 24 | HeavySlot | (uint)Heavy!.Index : Dual ? (uint)dual << 24 | DualWord : Stance ? (uint)rifle << 24 | StancePart | Rifle
        : darts == Darts.Draw ? (uint)pistol << 24 | Pistol : Dart && darts != Darts.End ? (DartReady ? 1u << 24 : 0) | Pistol : (uint)(Rounds + loading) << 24 | (Sidearm ? Pistol : Rifle);
    public uint Spread => SpreadTable | (Trigger == Trigger.Attack ? UserCommand.FireBits(fireId) : 0);
}

internal sealed class Aim(Skill skill, Random random)
{
    private const float HeadLift = Perception.HeadHeight - Perception.ChestHeight;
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

    public static Vec3 Expected(Contact c, float lead = 0.1f) => (lead < 0 && c.Visible ? c.Shown : c.Place + c.Velocity * Math.Max(0, lead)) + new Vec3(0, Perception.ChestHeight, 0);

    public static Vec3 Expected(Contact c, float lead, Vec3 from)
    {
        var chest = Expected(c, lead);
        var line = chest - from;
        return lead < 0 && line.Flat is > 2 and < 13 ? chest + Vec3.Along(line.Heading + MathF.PI / 2) * 0.05f : chest;
    }

    public Vec3 Point(Vec3 eye, Contact? target, int burst, long now, float lead = 0.1f, Vec3? place = null, float? lift = null)
    {
        if (now >= nextError)
        {
            nextError = now + random.Next(150, 400);
            errorGoal = new((random.NextSingle() - 0.5f) * 2, (random.NextSingle() - 0.5f) * 2, (random.NextSingle() - 0.5f) * 2);
        }
        error += (errorGoal - error) * 0.15f;
        var line = place is { } spot ? spot - eye : target is null ? Vec3.Along(Look) * 10 : Expected(target, lead, eye) - eye;
        var spread = skill.AimError * Math.Min(1 + burst * 0.12f, 2.5f);
        if (lift is { } up && target is not null) line += new Vec3(0, up, 0);
        else if (place is null && target is { Creature: false, Head: true } && (skill.Ruthless || line.Flat * spread < 0.17f)) line += new Vec3(0, HeadLift, 0);
        var flat = Vec3.Along(Look) * line.Flat;
        return eye + (flat with { Y = line.Y }) + error * (Math.Max(line.Length, 0.5f) * spread);
    }
}
