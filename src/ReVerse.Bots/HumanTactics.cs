namespace ReVerse.Bots;

internal readonly record struct Order(Vec3 Wish, float Speed, bool Aiming = false, Contact? Target = null, float Gain = 15, Vec3? Point = null);

internal sealed class HumanTactics(Perception perception, Motor motor, Hands hands, Aim aim, Skill skill, Temper temper,
    Random random, Action<string> log)
{
    private const float JogSpeed = 3.7f, AimSpeed = 1.3f;
    private readonly List<(int Cell, float Way)> around = [];
    private Vec3? spot;
    private bool running;
    private long nextSpot, arrivedAt = -1, nextGlance;
    private Vec3 patrol;
    private bool patrolling;
    private float glance;
    private bool hurt;
    private Contact? prey;
    private long preyUntil, preyAgain;
    private long toughUntil, comboUntil, trappedAt = -100000, choseAt = -100000;
    public long HealsAt { get; set; } = -1;
    public const int HealTime = 600;
    private Vec3 anchor;
    private float leash;
    private long anchorUntil;
    private bool pistol;
    private readonly List<int> decoys = [];
    private int decoySpot = -1;
    private long decoyUntil, decoyAgain, decoyAt = -1;
    private readonly Dictionary<int, long> aimedAt = [];
    private const int Threat = 350;
    private Mine? mine;
    private long mineAt;
    private readonly Dictionary<Mine, (int Shots, float Seconds)> tried = [];
    private readonly HashSet<Mine> mineless = [];
    private Contact? heavyFoe;
    private long heavySince, heavyWait, heavyAgain;
    private Heavy? carried;

    public string State { get; private set; } = "";
    public float Health { get; set; } = 1;

    public IReadOnlyList<int> Decoys => decoys;
    public Vec3? DecoyPlace => decoySpot >= 0 ? motor.Map?.Items[decoySpot].Position : null;

    public void Reset()
    {
        (spot, running, nextSpot, arrivedAt, patrolling, hurt) = (null, false, 0, -1, false, false);
        (prey, preyUntil, preyAgain, toughUntil, comboUntil, trappedAt, choseAt, anchorUntil, pistol) = (null, 0, 0, 0, 0, -100000, -100000, 0, false);
        HealsAt = -1;
        aimedAt.Clear();
        decoys.Clear();
        (decoySpot, decoyUntil, decoyAgain, decoyAt) = (-1, 0, 0, -1);
        (mine, mineAt) = (null, 0);
        tried.Clear();
        mineless.Clear();
        (heavyFoe, heavyAgain, carried) = (null, 0, null);
    }

    public void Switch() { (spot, nextSpot, arrivedAt, patrolling) = (null, 0, -1, false); motor.Stop(); }

    public void Hurt() => hurt = true;

    public Order Run(Choice choice, long now, float seconds)
    {
        if (hands.Dodging(now)) return Dodge(now, choice.Contact, seconds);
        if (hands.Who.Name == "Lobo" && hands.Busy(now)) return Rush(now, seconds);
        var empty = hands.RifleRounds + hands.Reserve == 0;
        ChooseGun(choice, now);
        if (hands.Heavy is not null) ChooseHeavy(choice, now); else carried = null;
        if (hands.Draw(empty || pistol, now)) log(empty ? "the rifle is empty: drawing the pistol" : pistol ? "the pistol is better here" : "back to the rifle");
        if (skill.Early > 0 && Aimed(now) is { } shooter && !hands.Stance && !hands.HeavyOut && hands.CanDodge(now) && hands.Charged(now) >= skill.Early && TryDodge(now, shooter)) return Dodge(now, shooter, seconds);
        if (choice.Goal is not (Goal.Fight or Goal.Escape) && hands.CanDodge(now)
            && perception.Contacts.FirstOrDefault(c => c.Creature && c.Visible && (c.Place - motor.Position).Flat < 2.5f && now - c.Since > skill.Reaction) is { } grabber
            && random.NextSingle() < skill.Dodge * seconds * 8 && TryDodge(now, grabber)) return Dodge(now, grabber, seconds);
        Close(choice, now);
        if (DodgeIn(choice, now, seconds)) return Dodge(now, choice.Contact, seconds);
        Skills(choice, now, seconds);
        var order = Clear(choice, now, seconds) ?? Plant(choice, now, seconds) ?? choice.Goal switch
        {
            Goal.Fight => Fight(choice.Contact!, now, seconds),
            Goal.Hunt => Hunt(choice.Contact!, now, seconds),
            Goal.Reload => Reload(now, seconds),
            Goal.Escape => Escape(now, seconds),
            Goal.Heal or Goal.Capsule or Goal.Ammo or Goal.Weapon => Collect(choice, now, seconds),
            _ => Patrol(now, seconds)
        };
        hurt = false;
        return order.Speed > hands.Pace(now) ? order with { Speed = hands.Pace(now) } : order;
    }

    private static readonly (float Side, float Ahead)[] Around = [(0, 0), (0.15f, 0), (-0.15f, 0), (0, 0.3f), (0, -0.3f), (0.3f, 0), (-0.3f, 0), (0.15f, 0.3f), (-0.15f, 0.3f), (0.15f, -0.3f), (-0.15f, -0.3f), (0, 0)];
    private Order? Clear(Choice choice, long now, float seconds)
    {
        if (choice.Goal is Goal.Fight or Goal.Escape || perception.Contacts.Any(c => c.Visible) || hands.Rounds == 0 || hands.Reloading(now) || hands.Busy(now)
            || hands.HeavyOut || hands.Dart || hands.Cloaked(now) || !hands.Sidearm && !hands.Stance && hands.RifleRounds + hands.Reserve <= hands.Full / 2) { mine = null; return null; }
        if (mine is not null && !perception.Lies(motor.Map, motor.Position, mine)) mine = null;
        if (mine is null)
        {
            if (perception.Mine(motor.Map, motor.Position, aim.Look, mineless) is not { } found) return null;
            (mine, mineAt) = (found, now);
        }
        if (now - mineAt < skill.Reaction) return null;
        var (shots, time) = tried.GetValueOrDefault(mine);
        var line = mine.Place - motor.Position;
        var far = line.Flat >= Mine.Blast + 0.5f;
        var away = Angle.Wrap(line.Heading + MathF.PI);
        if (shots >= Around.Length || time > 3 || !far && motor.Room(away, 2) < 1)
        {
            log(shots > 0 ? $"the landmine at {mine.Place} does not go off" : $"no way to shoot the landmine at {mine.Place}");
            mineless.Add(mine);
            mine = null;
            return null;
        }
        State = "shooting a landmine";
        var ahead = Vec3.Along(line.Heading);
        var (side, further) = Around[shots];
        var point = mine.Place + new Vec3(ahead.Z, 0, -ahead.X) * side + ahead * further;
        var heading = (point - motor.Position).Heading;
        aim.Turn(heading, skill.TurnSpeed, seconds);
        var shot = far && MathF.Abs(Angle.Wrap(heading - aim.Look)) * line.Flat < 0.1f && hands.Shoot(now);
        tried[mine] = (shot ? shots + 1 : shots, time + seconds);
        if (shot && shots == 0) log($"shooting the landmine at {mine.Place} from {line.Flat:0.0} m");
        return new(far ? default : Vec3.Along(away) * 3, AimSpeed, true, null, Point: point);
    }

    private const float DecoyReach = 1.2f;
    private const int DecoysMost = 3;
    private Order? Plant(Choice choice, long now, float seconds)
    {
        var slot = hands.Skill(0).Kind == SkillKind.Decoy ? 0 : 1;
        if (hands.Skill(slot).Kind != SkillKind.Decoy || motor.Map is not { } map) return null;
        if (hands.Placing(now) && decoySpot >= 0)
        {
            State = "putting down a fake virus";
            aim.Turn((map.Items[decoySpot].Position - motor.Position).Heading, skill.TurnSpeed, seconds);
            return new(default, AimSpeed);
        }
        if (decoyAt >= 0 && now - decoyAt > 2500)
        {
            if (!perception.Fake(decoySpot))
            {
                log($"no fake virus at {map.Items[decoySpot].Position}");
                motor.GiveUp(map.Items[decoySpot].Position, now + 30000);
            }
            (decoySpot, decoyAt) = (-1, -1);
        }
        if (decoyAt >= 0) return null;
        decoys.RemoveAll(i => !perception.Fake(i));
        if (choice.Goal is Goal.Fight or Goal.Escape or Goal.Heal || now < decoyAgain || decoys.Count >= DecoysMost || !hands.SkillReady(slot, now)
            || perception.Contacts.Any(c => c.Visible)) { decoySpot = -1; return null; }
        if (decoySpot < 0 || perception.Fake(decoySpot) || decoySpot == choice.Spot)
        {
            decoySpot = perception.FreeSpot(map, motor.Position, choice.Goal is Goal.Patrol or Goal.Reload ? 7 : 3.5f, i => i == choice.Spot || motor.GaveUp(map.Items[i].Position, now));
            if (decoySpot < 0) { decoyAgain = now + 500; return null; }
            decoyUntil = now + 6000;
            (arrivedAt, patrolling) = (-1, false);
            motor.Stop();
        }
        var place = map.Items[decoySpot].Position;
        var line = place - motor.Position;
        var near = line.Flat <= DecoyReach && line.Length <= 1.5f && map.Clear(motor.Position + new Vec3(0, Perception.EyeHeight, 0), place);
        var wish = near ? default : motor.Toward(place, now);
        if (now > decoyUntil || !near && (motor.Arrived || wish.Flat < 0.01f || motor.RouteLeft > 10))
        {
            motor.GiveUp(place, now + 30000);
            motor.Stop();
            decoySpot = -1;
            return null;
        }
        State = "going to put down a fake virus";
        if (line.Flat < 3) aim.Turn(line.Heading, skill.TurnSpeed, seconds); else Watch(wish, now, seconds);
        if (near && MathF.Abs(Angle.Wrap(line.Heading - aim.Look)) < 0.3f && hands.UseSkill(slot, now))
        {
            log($"{hands.Who.Name}: Fake Virus on the {map.Items[decoySpot].Kind} spot at {place}, {line.Flat:0.0} m away");
            decoys.Add(decoySpot);
            (decoyAt, decoyAgain) = (now, now + 8000);
            motor.Stop();
        }
        return new(wish, JogSpeed);
    }

    public bool Pistol => pistol;

    private void ChooseGun(Choice choice, long now)
    {
        if (hands.Who.Name == "Leon" && skill.Spray && !hands.Dual && !hands.SidearmFails)
        {
            var far = choice.Contact is not { } near || (near.Place - motor.Position).Flat > 5;
            if (now - choseAt >= 3000 && far != pistol) (pistol, choseAt) = (far, now);
            return;
        }
        var glock = hands.Who.Name == "Tundra" || hands.Who.Name is "Night Howl" or "Canine" && !skill.Spray;
        var revolver = hands.Who.Name == "Claire";
        if ((glock || revolver) && !hands.SidearmFails)
        {
            var small = (revolver ? skill.Spray : !skill.Spray) || choice.Contact is not { Creature: true };
            if (now - choseAt >= 5000 && small != pistol) (pistol, choseAt) = (small, now);
            return;
        }
        if (choice.Goal is Goal.Reload or Goal.Patrol || hands.SidearmFails) pistol = false;
        if (choice.Goal != Goal.Fight || now - choseAt < 5000 || hands.Dual || hands.SidearmFails) return;
        var c = choice.Contact!;
        var distance = (c.Place - motor.Position).Flat;
        bool? wanted = hands.Who.Name switch
        {
            "Leon" => distance > (pistol ? 6 : 9),
            _ => null
        };
        if (wanted is { } gun && gun != pistol && distance > 4) (pistol, choseAt) = (gun, now);
    }

    private void ChooseHeavy(Choice choice, long now)
    {
        if (!skill.Ruthless) return;
        if (carried != hands.Heavy) (carried, heavyAgain) = (hands.Heavy, now + random.Next(300, 2500));
        var c = choice.Contact;
        var distance = c is null ? 0 : (c.Place - motor.Position).Flat;
        if (!hands.HeavyOut)
        {
            heavyFoe = null;
            if (now < heavyAgain || hands.Cloaked(now)) return;
            var good = choice.Goal switch
            {
                Goal.Fight => c!.Visible && Worth(c) && (c.Creature || now - c.FightsAt < 1500) && now - c.HurtAt > 2000 && !c.Actor.Protected(now)
                    && distance > hands.Heavy!.Blast + 3 && distance < hands.Heavy.Gun.Far,
                Goal.Escape or Goal.Reload or Goal.Heal => false,
                _ => (c is null || Worth(c)) && !perception.Contacts.Any(o => o.Visible) && hands.Rounds * 2 >= Math.Min(hands.Full, hands.Gun.Magazine),
            };
            if (good && hands.Swap(true, now)) log($"the {hands.Heavy!.Name} for {(choice.Goal == Goal.Fight ? "somebody who is busy" : "the next fight")}");
            return;
        }
        if (choice.Goal != Goal.Fight || !c!.Visible && (now - c.SeenAt >= 900 || c.Blur > 0)) { heavyFoe = null; return; }
        if (heavyFoe != c) (heavyFoe, heavySince, heavyWait) = (c, now, random.Next(250, 900));
        if (c.Actor.Protected(now)) { heavySince = now - heavyWait + 200; return; }
        if ((distance < hands.Heavy!.Blast || now - heavySince > 5000 || !Worth(c)) && hands.Swap(false, now)) heavyAgain = now + 6000;
    }

    private bool Worth(Contact c) => c.Left == 0 || c.Left > c.Actor.MaxHealth * (c.Creature ? 0.3f : 0.45f)
        || hands.Heavy is { Blast: > 0 } heavy && perception.Contacts.Any(o => o != c && o.Visible && (o.Place - c.Place).Length < heavy.Blast);

    private bool Shoot(Contact c, long now) => (!hands.HeavyOut || heavyFoe == c && now - heavySince >= heavyWait && Worth(c)) && hands.Shoot(now);

    private Order Rush(long now, float seconds)
    {
        State = "charging";
        if (!hands.Rushing(now)) return default;
        var ahead = perception.Contacts.Where(c => c.Visible && MathF.Abs(Angle.Wrap((c.Place - motor.Position).Heading - aim.Look)) < 0.8f)
            .MinBy(c => (c.Place - motor.Position).Flat);
        if (ahead is not null)
        {
            var line = ahead.Place - motor.Position;
            if (line.Flat > 1.3f) aim.Turn(line.Heading, 1.5f, seconds);
        }
        return new(Vec3.Along(aim.Look) * 3, Hands.RushSpeed, Gain: 12);
    }

    private void Close(Choice choice, long now)
    {
        var slot = hands.Skill(0) is { Damage: > 0 } ? 0 : 1;
        if (choice.Goal != Goal.Fight || hands.HeavyOut || hands.Skill(slot) is not { Kind: SkillKind.Melee } blow || hands.SkillIn(slot, now) > 300) { prey = null; return; }
        var c = choice.Contact!;
        if (prey == c && now < preyUntil && c.Visible) return;
        if (prey is not null) preyAgain = now + 4000;
        prey = null;
        var line = c.Place - motor.Position;
        if (now < preyAgain || !c.Visible || now - c.Since < skill.Reaction || c.Actor.Protected(now + 800) || MathF.Abs(line.Y) > 1.2f) return;
        var hidden = hands.Cloaked(now + 1500);
        var armored = now < toughUntil - 700 || hidden;
        if (armored ? line.Flat < 8 : !c.Creature && c.Left > 0 && c.Left <= blow.Damage && line.Flat < 4.5f)
            (prey, preyUntil) = (c, hidden ? now + 4000 : armored ? toughUntil : now + 2000);
    }

    private bool DodgeIn(Choice choice, long now, float seconds)
    {
        if (hands.Who.Name != "Jill" || hands.HeavyOut || choice.Goal != Goal.Fight || Health < 0.4f || temper == Temper.Careful) return false;
        var c = choice.Contact!;
        var line = c.Place - motor.Position;
        if (!c.Visible || now - c.Since < skill.Reaction || c.Actor.Protected(now + 1000) || line.Flat is < 4 or > 6.8f || MathF.Abs(line.Y) > 0.8f) return false;
        if (!hands.CanDodge(now) || hands.Reloading(now) || hands.Charged(now) < 2 || hands.SkillIn(0, now) > 0) return false;
        var heading = (c.Place + c.Velocity * 0.5f - motor.Position).Heading;
        if (line.Flat - hands.DodgeLength(heading) is < 0 or > 1.5f) return false;
        if (random.NextSingle() >= skill.Dodge * seconds * 6 || motor.Room(heading, 5) < 4.6f) return false;
        Switch();
        if (!hands.Dodge(now, heading)) return false;
        comboUntil = now + Hands.DodgeTime + 700;
        log($"dodging in from {line.Flat:0.0} m");
        return true;
    }

    private void Skills(Choice choice, long now, float seconds)
    {
        for (var slot = 0; slot < 2; slot++)
        {
            if (!hands.SkillReady(slot, now)) continue;
            var s = hands.Skill(slot);
            var foe = choice.Contact is { Visible: true } target ? target
                : perception.Contacts.Where(c => c.Visible).MinBy(c => (c.Place - motor.Position).Flat);
            if (foe is not null && foe.Actor.Protected(now) && s.Kind is SkillKind.Melee or SkillKind.Charge or SkillKind.Trap or SkillKind.Flash or SkillKind.Dart or SkillKind.Dual or SkillKind.Stance or SkillKind.Hook) continue;
            var line = foe is null ? default : foe.Place - motor.Position;
            var d = foe is null ? 99 : line.Flat;
            var ahead = foe is null ? 9 : MathF.Abs(Angle.Wrap(line.Heading - aim.Look));
            var seen = foe is not null && now - foe.Since > skill.Reaction;
            var planned = foe is not null && (foe == prey || now < comboUntil);
            var fight = seen && choice.Goal == Goal.Fight;
            var group = foe is not null && perception.Contacts.Any(o => o != foe && o.Visible && !o.Actor.Protected(now + 300) && (o.Place - foe.Place).Length < 6);
            var use = s.Kind switch
            {
                SkillKind.Melee => seen && d < 2.2f && ahead < 0.6f,
                SkillKind.Charge => seen && foe!.Left > 0 && foe.Left <= s.Damage && d is > 1.5f and < 9 && ahead < 0.3f && MathF.Abs(line.Y) < 1.2f && motor.Room(aim.Look, d) > d - 0.8f,
                SkillKind.Armor => seen && (foe!.Creature && d < 6 || hurt || d < 7 && choice.Goal == Goal.Fight && hands.SkillIn(1 - slot, now) == 0),
                SkillKind.Heal => Health < (now - trappedAt < 3000 ? 0.75f : 0.7f),
                SkillKind.Mine => seen && (foe!.Creature && d < 8 || choice.Goal == Goal.Escape && d < 10),
                SkillKind.Trap => seen && d < 6 && ahead < 0.8f,
                SkillKind.Flash => seen && d is > 2.5f and < 11 && ahead < 0.5f && (group || Health < 0.4f || foe!.Creature && d < 6),
                SkillKind.Deploy when s.Keep > 5 => foe is null ? choice.Goal == Goal.Hunt || skill.Spray : fight && d < 15 && d > (skill.Spray ? 4 : 8) && !hurt,
                SkillKind.Deploy => fight && foe!.Creature && d is > 3 and < 8,
                SkillKind.Drone => foe is null && choice.Goal != Goal.Escape,
                SkillKind.Sense => foe is null && choice.Goal is Goal.Hunt or Goal.Patrol && !perception.Contacts.Any(o => o.Sure(now) > 0.8f && (o.Place - motor.Position).Flat < 10),
                SkillKind.Cloak => seen && choice.Goal == Goal.Fight && d is > 3 and < 14 && (hands.SkillIn(1 - slot, now) == 0 || Health < 0.4f),
                SkillKind.Stance => seen && choice.Goal == Goal.Fight && d < 18 && (hands.RifleRounds < 8 || foe!.Creature && d < 10),
                SkillKind.Hook => seen && choice.Goal == Goal.Fight && d is > 4 and < 20 && ahead < 0.12f,
                SkillKind.Dual => foe is null ? skill.Spray : seen && choice.Goal == Goal.Fight && d < 20 && (d > 4 || hands.RifleRounds < 2),
                SkillKind.Dart => fight && foe!.Creature && d is > 5 and < 16 && ahead < 0.3f && foe.Left > 700 && now - foe.FightsAt < 1500,
                _ => false
            };
            if (!use || !planned && random.NextSingle() >= seconds * 1000 / skill.Reaction) continue;
            if (!hands.UseSkill(slot, now)) return;
            log($"{hands.Who.Name}: {s.Name}{(foe is null ? "" : $" at {d:0.0} m")}{(now < comboUntil && s.Kind == SkillKind.Melee ? " out of a dodge" : "")}");
            if (s.Kind == SkillKind.Melee) comboUntil = 0;
            if (s.Kind == SkillKind.Armor) toughUntil = now + hands.Who.ToughTime;
            if (s.Kind == SkillKind.Trap) trappedAt = now;
            if (s.Kind == SkillKind.Heal) HealsAt = now + HealTime;
            if (s.Kind == SkillKind.Cloak) preyAgain = 0;
            if (s.Keep > 0) (anchor, leash, anchorUntil) = (motor.Position, s.Keep, now + s.Lasts * 1000L);
            return;
        }
    }

    private Order Dodge(long now, Contact? target, float seconds)
    {
        if (target is not null) aim.Turn((target.Place - motor.Position).Heading, skill.TurnSpeed, seconds);
        return new(Vec3.Along(hands.DodgeHeading), hands.DodgeSpeed(now, seconds), Gain: 1000);
    }

    public Order? Rise(long now, float seconds)
    {
        State = "stunned";
        if (!hands.CanDodge(now) || random.NextSingle() >= skill.Dodge * seconds * 5) return null;
        return perception.Contacts.Where(c => c.Visible).MinBy(c => (c.Place - motor.Position).Flat) is { } near && TryDodge(now, near) ? Dodge(now, near, seconds) : null;
    }

    private Order Fight(Contact c, long now, float seconds)
    {
        var shielded = c.Actor.Protected(now);
        State = c.Creature ? "fighting a creature" : "fighting";
        var line = c.Place - motor.Position;
        var distance = line.Flat;
        var mark = Mark(c, distance);
        aim.Turn(((mark ?? Aim.Expected(c, hands.Lead(distance), motor.Position)) - motor.Position).Heading, skill.TurnSpeed, seconds);

        var rushed = c.Creature && c.Visible && distance < 3 && now - c.Since > skill.Reaction;
        if ((hurt && !hands.Stance || rushed) && hands.CanDodge(now) && random.NextSingle() < (hurt ? skill.Dodge : skill.Dodge * seconds * 5) && TryDodge(now, c))
            return Dodge(now, c, seconds);

        if (skill.Spray && hands.DodgeLoads && hands.Rounds == 0 && hands.CanDodge(now) && TryDodge(now, c)) return Dodge(now, c, seconds);

        if (hands.Rounds == 0 || shielded && hands.Rounds < hands.Full * 0.7f && c.Actor.ProtectedUntil - now > 1500) hands.Reload(now);
        var ready = !hands.Reloading(now) && !shielded;
        var close = hands.HeavyOut && hands.Heavy!.Blast > 0 ? hands.Heavy.Blast + 0.5f : c.Creature ? hands.CanDodge(now) ? 1.2f : 3.5f : Math.Min(2.5f, hands.Gun.Ideal * 0.4f);
        if (prey == c && !shielded) return new(distance > 1.4f ? motor.Toward(c.Place, now) : default, JogSpeed, false, c);
        if (distance < close || !ready && !(shielded && !c.Creature && !hands.Reloading(now))) return Away(c, now, seconds, ready);
        if (mark is not null && !c.Visible && ready && c.Blur == 0 && distance < hands.Gun.Far)
        {
            if (On(c, 0, mark)) Shoot(c, now);
            return new(default, AimSpeed, true, c, Point: mark);
        }
        if (c.Visible && distance > hands.Gun.Far + (hands.Spray && hands.Gun.Automatic ? 6 : 0)) { spot = null; return Follow(c, now); }

        if (spot is null || now >= nextSpot || Arrived(spot.Value)) Stand(c, now);
        if (spot is null && !c.Visible) return Follow(c, now);
        var wish = spot is { } place ? motor.Toward(place, now) : default;
        var shot = skill.Sharp && c.Visible && ready && hands.Rounds > 0 && !hands.Busy(now);
        if (running && !shot && spot is not null && wish.Flat > 0.01f) return new(wish, JogSpeed, false, c);
        var canShoot = c.Visible && !shielded && now - c.Since > skill.Reaction;
        var allowed = Math.Clamp(0.45f / Math.Max(distance, 1), 0.025f, 0.2f) * (hands.Trigger == Trigger.Attack ? 1.8f : 1);
        if (canShoot && On(c, allowed, mark) && Shoot(c, now) && !hands.Spray && !hands.Dart && !skill.Sharp && random.Next(6) == 0) hands.Pause(now + random.Next(500, 1100));
        return new(wish, AimSpeed, true, c, Point: mark);
    }

    private Vec3? Mark(Contact c, float distance) => hands.HeavyOut && hands.Heavy!.Blast > 0
        ? Splash.At(motor.Map, motor.Position + new Vec3(0, Perception.EyeHeight, 0), Splash.Ahead(motor.Map, c, hands.Lead(distance)), hands.Heavy.Blast) : null;

    private bool On(Contact c, float allowed, Vec3? mark = null)
    {
        var line = (mark ?? Aim.Expected(c, hands.Lead((c.Place - motor.Position).Flat), motor.Position)) - motor.Position;
        if (hands.HeavyOut) allowed = 0.4f / Math.Max(line.Flat, 1);
        else if (skill.Ruthless && !c.Creature) allowed = (c.Head ? 0.1f : 0.2f) / Math.Max(line.Flat, 1);
        return MathF.Abs(Angle.Wrap(line.Heading - aim.Look)) < allowed;
    }

    private bool Arrived(Vec3 place) => (place - motor.Position).Flat < 0.4f || motor.Arrived;

    private Contact? Aimed(long now)
    {
        Contact? longest = null;
        foreach (var c in perception.Contacts)
        {
            var line = motor.Position - c.Place;
            if (!c.Visible || c.Creature || line.Flat > 20 || c.Actor.Velocity.Flat > 3 && now - c.Actor.MovedAt < 250
                || MathF.Abs(Angle.Wrap(line.Heading - c.Actor.Heading)) > 0.05f + 0.4f / Math.Max(line.Flat, 1)) { aimedAt.Remove(c.Actor.Slot); continue; }
            if (!aimedAt.TryGetValue(c.Actor.Slot, out var since)) aimedAt[c.Actor.Slot] = since = now;
            if (now - since >= Threat && (longest is null || since < aimedAt[longest.Actor.Slot])) longest = c;
        }
        return longest;
    }

    private bool TryDodge(long now, Contact c)
    {
        var away = Angle.Wrap((c.Place - motor.Position).Heading + MathF.PI);
        var lean = c.Creature ? 0.9f : 1.45f;
        var (best, room) = (0f, 2.4f);
        foreach (var side in random.Next(2) == 0 ? new[] { lean, -lean } : [-lean, lean])
        {
            var heading = hands.Body + MathF.Round(Angle.Wrap(away + side - hands.Body) / (MathF.PI / 4)) * (MathF.PI / 4);
            if (motor.Room(heading, 5) is var r && r > room) (best, room) = (heading, r);
        }
        if (room <= 2.4f) return false;
        Switch();
        return hands.Dodge(now, Angle.Wrap(best));
    }

    private void Stand(Contact c, long now)
    {
        running = false;
        nextSpot = now + (skill.Ruthless ? random.Next(400, 900) : random.Next(900, 2200));
        var ideal = c.Creature ? Math.Clamp(hands.Gun.Ideal + 1, 7, 14) : hands.Gun.Ideal + (hands.Spray && hands.Gun.Automatic ? 2 : 0);
        if (temper == Temper.Aggressive) ideal -= 3;
        if (temper == Temper.Careful) ideal += hands.Gun.Ideal < 6 ? 1 : 3;
        ideal = Math.Max(ideal, 3.5f);
        var others = perception.Contacts.Where(o => o != c && o.Sure(now) > 0.5f).ToArray();
        var here = motor.Position;
        var exposed = now - c.HurtAt < 1500;
        var near = now < anchorUntil && (here - anchor).Flat < leash * 2;
        spot = Best(exposed ? 6 : 4, 26, Value) ?? Best(12, 40, Value);
        running = !hands.Dual && spot is { } s && (s - here).Flat > (exposed ? 2 : 3.2f) && !(c.Creature && (c.Place - here).Flat < 7);

        float Value(Vec3 p, float way)
        {
            var line = c.Place - p;
            if (!Perception.CanSee(motor.Map, p, c.Place)) return -100;
            var score = -MathF.Abs(line.Flat - ideal) * 1.6f - way * 1.2f;
            if ((p - here).Flat < 0.8f) score -= skill.Ruthless ? 15 : 6;
            var side = Vec3.Along(line.Heading + MathF.PI / 2) * 1.3f;
            if (!Perception.CanSee(motor.Map, p + side, c.Place) || !Perception.CanSee(motor.Map, p + side * -1, c.Place)) score += 9;
            if (near) score -= Math.Max(0, (p - anchor).Flat - leash) * 3;
            foreach (var o in others) if (Perception.CanSee(motor.Map, p, o.Place)) score -= 7;
            return score + random.NextSingle() * 6;
        }
    }

    private Order Away(Contact c, long now, float seconds, bool ready)
    {
        State = c.Creature ? "keeping away from a creature" : "breaking away";
        if (spot is null || now >= nextSpot || Arrived(spot.Value))
        {
            nextSpot = now + 900;
            var here = motor.Position;
            spot = Best(12, 30, (p, way) =>
            {
                var gap = (p - c.Place).Flat;
                var past = MathF.Abs(Angle.Wrap((p - here).Heading - (c.Place - here).Heading)) < 0.7f ? 20 : 0;
                return Math.Min(gap, 14) * 2 - way * 0.4f - past + (Perception.CanSee(motor.Map, p, c.Place) ? 0 : ready ? 2 : 10) + random.NextSingle() * 3;
            });
        }
        var wish = spot is { } place ? motor.Toward(place, now) : default;
        if (wish.Flat < 0.01f || !c.Creature && ready)
        {
            var mark = Mark(c, (c.Place - motor.Position).Flat);
            if (ready && c.Visible && now - c.Since > skill.Reaction && !(hands.HeavyOut && (c.Place - motor.Position).Flat < hands.Heavy!.Blast)
                && On(c, 0.25f, mark)) Shoot(c, now);
            return new(wish, AimSpeed, ready, c, Point: mark);
        }
        return new(wish, JogSpeed, false, c);
    }

    private Vec3? Best(float reach, int tries, Func<Vec3, float, float> score)
    {
        if (motor.Finder is null || motor.Cell < 0) return null;
        motor.Finder.Around(motor.Cell, reach, around);
        var (best, most) = ((Vec3?)null, -50f);
        for (var i = 0; i < tries && around.Count > 0; i++)
        {
            var (cell, way) = around[random.Next(around.Count)];
            if (motor.Map!.Free(cell) < 4) continue;
            var value = score(motor.Map.Center(cell), way);
            if (value > most) (best, most) = (motor.Map.Center(cell), value);
        }
        return best;
    }

    private Order Follow(Contact c, long now) => new(motor.Toward(c.Place, now), JogSpeed, false, c);

    private Order Hunt(Contact c, long now, float seconds)
    {
        State = c.Blur > 0 ? "checking a noise" : "hunting";
        if ((c.Place - motor.Position).Flat < 1.5f || motor.GaveUp(c.Place, now)) { c.SeenAt = -100000; return default; }
        var wish = motor.Toward(c.Place, now);
        if (motor.Arrived) c.SeenAt = -100000;
        var line = c.Place - motor.Position;
        Watch(line.Flat < 12 && Perception.CanSee(motor.Map, motor.Position, c.Place) ? line : wish, now, seconds);
        return new(wish, JogSpeed);
    }

    private Order Reload(long now, float seconds)
    {
        State = "reloading";
        if (hands.Reload(now)) log($"reloading, {hands.Rounds} rounds left and {hands.Reserve} to load");
        var near = perception.Contacts.Where(c => c.Sure(now) > 0.2f).ToArray();
        if (near.Length == 0 && hands.Who.Name == "Umber Eyes") { spot = null; return default; }
        if (near.Length == 0) return Patrol(now, seconds) with { Aiming = false };
        if (spot is null || Arrived(spot.Value) && now > nextSpot)
        {
            nextSpot = now + 1500;
            spot = Best(8, 30, (p, way) => -way + near.Sum(c => (Perception.CanSee(motor.Map, p, c.Place) ? 0 : 14 * c.Sure(now)) + Math.Min((c.Place - p).Flat, 10) * 0.5f));
        }
        var wish = spot is { } place ? motor.Toward(place, now) : default;
        Watch(near[0].Place - motor.Position, now, seconds);
        return new(wish, JogSpeed);
    }

    private Order Escape(long now, float seconds)
    {
        State = "out of ammunition";
        var c = perception.Contacts.MinBy(c => (c.Place - motor.Position).Flat);
        if (c is null) return Patrol(now, seconds);
        if ((hurt || c.Creature && (c.Place - motor.Position).Flat < 3) && hands.CanDodge(now) && random.NextSingle() < skill.Dodge && TryDodge(now, c)) return Dodge(now, c, seconds);
        var order = Away(c, now, seconds, false);
        State = "out of ammunition";
        Watch(order.Wish, now, seconds);
        return order with { Target = null };
    }

    private Order Collect(Choice choice, long now, float seconds)
    {
        State = choice.Goal switch { Goal.Heal => "going for a herb", Goal.Capsule => "going for a virus capsule", Goal.Weapon => "going for a super weapon", _ => "going for ammunition" };
        var place = motor.Map!.Items[choice.Spot].Position;
        var wish = arrivedAt < 0 ? motor.Toward(place, now) : default;
        if (arrivedAt >= 0 || motor.Arrived)
        {
            if (arrivedAt < 0) arrivedAt = now;
            if (now - arrivedAt > 1200 && !motor.GaveUp(place, now))
            {
                log($"{State}: cannot get the item at {place}");
                motor.GiveUp(place, now + 20000);
            }
            wish = place - motor.Position;
            if (wish.Flat < 0.2f) wish = default;
        }
        if (hands.Rounds < hands.Full * 2 / 5) hands.Reload(now);
        Watch(wish, now, seconds);
        return new(wish, JogSpeed);
    }

    private Order Patrol(long now, float seconds)
    {
        State = "searching";
        if (perception.Hunch(now, motor.Position, skill.Quiet) is { } hunch) (patrol, patrolling) = (hunch, true);
        if (hands.Rounds < hands.Full / 2) hands.Reload(now);
        if (motor.Map is null) return default;
        if (!patrolling || motor.Arrived || motor.GaveUp(patrol, now))
        {
            patrolling = true;
            patrol = random.Next(4) == 0 ? motor.Map.Random(random) : motor.Map.Spawns[random.Next(motor.Map.Spawns.Length)];
        }
        var wish = motor.Toward(patrol, now);
        Watch(wish, now, seconds);
        return new(wish, JogSpeed);
    }

    private void Watch(Vec3 along, long now, float seconds)
    {
        if (skill.Sharp && perception.Contacts.Where(c => !c.Visible && now - Math.Max(c.SeenAt, c.HurtAt) < 1500 && (c.Place - motor.Position).Flat < 45
            && Perception.CanSee(motor.Map, motor.Position, c.Place)).MinBy(c => (c.Place - motor.Position).Flat) is { } noise)
        {
            aim.Turn((noise.Place - motor.Position).Heading, skill.TurnSpeed, seconds);
            return;
        }
        if (along.Flat < 0.05f) return;
        if (now >= nextGlance)
        {
            glance = glance == 0 ? (random.NextSingle() - 0.5f) * 1.6f : 0;
            nextGlance = now + (glance == 0 ? random.Next(1200, 3500) : random.Next(350, 800));
        }
        aim.Turn(along.Heading + glance, Math.Min(skill.TurnSpeed, 5), seconds);
    }
}
