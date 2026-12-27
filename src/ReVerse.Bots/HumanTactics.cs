namespace ReVerse.Bots;

internal readonly record struct Order(Vec3 Wish, float Speed, bool Aiming = false, Contact? Target = null, float Gain = 15);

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
    private Vec3 anchor;
    private float leash;
    private long anchorUntil;
    private bool pistol;
    private readonly List<Vec3> decoys = [];

    public string State { get; private set; } = "";
    public float Health { get; set; } = 1;

    public void Reset()
    {
        (spot, running, nextSpot, arrivedAt, patrolling, hurt) = (null, false, 0, -1, false, false);
        (prey, preyUntil, preyAgain, toughUntil, comboUntil, trappedAt, choseAt, anchorUntil, pistol) = (null, 0, 0, 0, 0, -100000, -100000, 0, false);
        decoys.Clear();
    }

    public void Switch() { (spot, nextSpot, arrivedAt, patrolling) = (null, 0, -1, false); motor.Stop(); }

    public void Hurt() => hurt = true;

    public Order Run(Choice choice, long now, float seconds)
    {
        if (hands.Dodging(now)) return Dodge(now, choice.Contact, seconds);
        if (hands.Who.Name == "Lobo" && hands.Busy(now)) return Rush(now, seconds);
        var empty = hands.RifleRounds + hands.Reserve == 0;
        ChooseGun(choice, now);
        if (hands.Draw(empty || pistol, now)) log(empty ? "the rifle is empty: drawing the pistol" : pistol ? "the pistol is better here" : "back to the rifle");
        if (choice.Goal is not (Goal.Fight or Goal.Escape) && hands.CanDodge(now)
            && perception.Contacts.FirstOrDefault(c => c.Creature && c.Visible && (c.Place - motor.Position).Flat < 2.5f && now - c.Since > skill.Reaction) is { } grabber
            && random.NextSingle() < skill.Dodge * seconds * 8 && TryDodge(now, grabber)) return Dodge(now, grabber, seconds);
        Close(choice, now);
        if (DodgeIn(choice, now, seconds)) return Dodge(now, choice.Contact, seconds);
        Skills(choice, now, seconds);
        var order = choice.Goal switch
        {
            Goal.Fight => Fight(choice.Contact!, now, seconds),
            Goal.Hunt => Hunt(choice.Contact!, now, seconds),
            Goal.Reload => Reload(now, seconds),
            Goal.Escape => Escape(now, seconds),
            Goal.Heal or Goal.Capsule or Goal.Ammo => Collect(choice, now, seconds),
            _ => Patrol(now, seconds)
        };
        hurt = false;
        return order;
    }

    public bool Pistol => pistol;

    private void ChooseGun(Choice choice, long now)
    {
        var glock = hands.Who.Name is "Night Howl" or "Tundra" || hands.Who.Name == "Canine" && !skill.Spray;
        if (glock && !hands.SidearmFails)
        {
            var small = !skill.Spray || choice.Contact is not { Creature: true } || hands.Who.Name == "Tundra" && hands.SkillIn(0, now) == 0;
            if (now - choseAt >= 5000 && small != pistol) (pistol, choseAt) = (small, now);
            return;
        }
        if (choice.Goal is Goal.Reload or Goal.Patrol || hands.SidearmFails) pistol = false;
        if (choice.Goal != Goal.Fight || now - choseAt < 5000 || hands.Dual || hands.SidearmFails) return;
        var c = choice.Contact!;
        var distance = (c.Place - motor.Position).Flat;
        bool? wanted = hands.Who.Name switch
        {
            "Claire" => !c.Creature && (!skill.Spray || distance > 10),
            "Leon" => distance > (pistol ? 6 : 9),
            _ => null
        };
        if (wanted is { } gun && gun != pistol && distance > 4) (pistol, choseAt) = (gun, now);
    }

    private Order Rush(long now, float seconds)
    {
        State = "charging";
        if (!hands.Rushing(now)) return default;
        var ahead = perception.Contacts.Where(c => c.Visible && MathF.Abs(Angle.Wrap((c.Place - motor.Position).Heading - aim.Look)) < 0.8f)
            .MinBy(c => (c.Place - motor.Position).Flat);
        if (ahead is not null)
        {
            var line = ahead.Place - motor.Position;
            if (line.Flat < 1.3f) { hands.RushLanded(now); return default; }
            aim.Turn(line.Heading, 1.5f, seconds);
        }
        return new(Vec3.Along(aim.Look) * 3, Hands.RushSpeed, Gain: 12);
    }

    private void Close(Choice choice, long now)
    {
        var slot = hands.Skill(0) is { Damage: > 0 } ? 0 : 1;
        if (choice.Goal != Goal.Fight || hands.Skill(slot) is not { Kind: SkillKind.Melee } blow || hands.SkillIn(slot, now) > 300) { prey = null; return; }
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
        if (hands.Who.Name != "Jill" || choice.Goal != Goal.Fight || Health < 0.4f || temper == Temper.Careful) return false;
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
            var use = s.Kind switch
            {
                SkillKind.Melee => seen && d < 2.2f && ahead < 0.6f,
                SkillKind.Charge => seen && d is > 1.5f and < 9 && ahead < 0.3f && MathF.Abs(line.Y) < 1.2f && motor.Room(aim.Look, d) > d - 0.8f,
                SkillKind.Armor => seen && (foe!.Creature && d < 6 || hurt || d < 7 && choice.Goal == Goal.Fight && hands.SkillIn(1 - slot, now) == 0),
                SkillKind.Heal => Health < (now - trappedAt < 3000 ? 0.75f : 0.55f),
                SkillKind.Mine => seen && (foe!.Creature && d < 8 || choice.Goal == Goal.Escape && d < 10),
                SkillKind.Trap => seen && d < 6 && ahead < 0.8f,
                SkillKind.Flash => seen && d is > 2.5f and < 11 && ahead < 0.5f,
                SkillKind.Deploy => seen && choice.Goal == Goal.Fight && d < (s.Keep > 5 ? 15 : 10),
                SkillKind.Drone => choice.Goal is Goal.Fight or Goal.Hunt && (foe is null || d < 20),
                SkillKind.Sense => foe is null ? choice.Goal is Goal.Hunt or Goal.Patrol : seen && d is > 5 and < 25,
                SkillKind.Decoy => (foe is null || d > 4) && !decoys.Any(p => (p - motor.Position).Flat < 4)
                    && (perception.EmptySpot(motor.Map, motor.Position, 2.5f) is not null || Waited(slot) > 4000),
                SkillKind.Cloak => seen && choice.Goal == Goal.Fight && d is > 3 and < 14 && (hands.SkillIn(1 - slot, now) == 0 || Health < 0.4f),
                SkillKind.Stance => seen && choice.Goal == Goal.Fight && d < 18 && (hands.RifleRounds < 8 || foe!.Creature && d < 10),
                SkillKind.Hook => seen && choice.Goal == Goal.Fight && d is > 4 and < 20 && ahead < 0.12f,
                SkillKind.Dual => seen && choice.Goal == Goal.Fight && d < 20 && (d > 4 || hands.RifleRounds < 2),
                SkillKind.Dart => seen && choice.Goal == Goal.Fight && d is > 2 and < 16 && ahead < 0.3f,
                _ => false
            };
            if (!use || !planned && random.NextSingle() >= seconds * 1000 / skill.Reaction) continue;
            if (!hands.UseSkill(slot, now)) return;
            log($"{hands.Who.Name}: {s.Name}{(foe is null ? "" : $" at {d:0.0} m")}{(now < comboUntil && s.Kind == SkillKind.Melee ? " out of a dodge" : "")}");
            if (s.Kind == SkillKind.Melee) comboUntil = 0;
            if (s.Kind == SkillKind.Armor) toughUntil = now + 4500;
            if (s.Kind == SkillKind.Trap) trappedAt = now;
            if (s.Kind == SkillKind.Cloak) preyAgain = 0;
            if (s.Keep > 0) (anchor, leash, anchorUntil) = (motor.Position, s.Keep, now + s.Lasts * 1000L);
            if (s.Kind == SkillKind.Decoy)
            {
                decoys.Add(motor.Position);
                if (decoys.Count > 3) decoys.RemoveAt(0);
            }
            return;
        }

        long Waited(int slot) => now - hands.SkillSince(slot);
    }

    private Order Dodge(long now, Contact? target, float seconds)
    {
        if (target is not null) aim.Turn((target.Place - motor.Position).Heading, skill.TurnSpeed, seconds);
        return new(Vec3.Along(hands.DodgeHeading), hands.DodgeSpeed(now, seconds), Gain: 1000);
    }

    private Order Fight(Contact c, long now, float seconds)
    {
        var shielded = c.Actor.Protected(now);
        State = c.Creature ? "fighting a creature" : "fighting";
        var line = c.Place - motor.Position;
        var distance = line.Flat;
        aim.Turn((Aim.Expected(c) - motor.Position).Heading, skill.TurnSpeed, seconds);

        var rushed = c.Creature && c.Visible && distance < 3 && now - c.Since > skill.Reaction;
        if ((hurt && !hands.Stance || rushed) && hands.CanDodge(now) && random.NextSingle() < (hurt ? skill.Dodge : skill.Dodge * seconds * 5) && TryDodge(now, c))
            return Dodge(now, c, seconds);

        if (hands.Rounds == 0 || shielded && hands.Rounds < hands.Full * 0.7f && c.Actor.ProtectedUntil - now > 1500) hands.Reload(now);
        var ready = !hands.Reloading(now) && !shielded;
        var close = c.Creature ? hands.CanDodge(now) ? 1.2f : 3.5f : Math.Min(2.5f, hands.Gun.Ideal * 0.4f);
        if (prey == c && !shielded) return new(distance > 1.4f ? motor.Toward(c.Place, now) : default, JogSpeed, false, c);
        if (distance < close || !ready && !(shielded && !c.Creature && !hands.Reloading(now))) return Away(c, now, seconds, ready);
        if (c.Visible && distance > hands.Gun.Far + (hands.Spray && hands.Gun.Automatic ? 6 : 0)) { spot = null; return Follow(c, now); }

        if (spot is null || now >= nextSpot || Arrived(spot.Value)) Stand(c, now);
        if (spot is null && !c.Visible) return Follow(c, now);
        var wish = spot is { } place ? motor.Toward(place, now) : default;
        var shot = skill.Sharp && c.Visible && ready && hands.Rounds > 0 && !hands.Busy(now);
        if (running && !shot && spot is not null && wish.Flat > 0.01f) return new(wish, JogSpeed, false, c);
        var canShoot = c.Visible && !shielded && now - c.Since > skill.Reaction;
        var off = MathF.Abs(Angle.Wrap((Aim.Expected(c) - motor.Position).Heading - aim.Look));
        var allowed = Math.Clamp(0.45f / Math.Max(distance, 1), 0.025f, 0.2f) * (hands.Trigger == Trigger.Attack ? 1.8f : 1);
        if (canShoot && off < allowed && hands.Shoot(now) && !hands.Spray && !hands.Dart && !skill.Sharp && random.Next(6) == 0) hands.Pause(now + random.Next(500, 1100));
        return new(wish, AimSpeed, true, c);
    }

    private bool Arrived(Vec3 place) => (place - motor.Position).Flat < 0.4f || motor.Arrived;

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
        nextSpot = now + random.Next(900, 2200);
        var ideal = c.Creature ? Math.Clamp(hands.Gun.Ideal + 1, 7, 14) : hands.Gun.Ideal + (hands.Spray && hands.Gun.Automatic ? 2 : 0);
        if (temper == Temper.Aggressive) ideal -= 3;
        if (temper == Temper.Careful) ideal += hands.Gun.Ideal < 6 ? 1 : 3;
        ideal = Math.Max(ideal, 3.5f);
        var others = perception.Contacts.Where(o => o != c && o.Sure(now) > 0.5f).ToArray();
        var here = motor.Position;
        var exposed = now - c.HurtAt < 1500;
        spot = Best(exposed ? 6 : 4, 26, Value) ?? Best(12, 40, Value);
        running = !hands.Dual && spot is { } s && (s - here).Flat > (exposed ? 2 : 3.2f) && !(c.Creature && (c.Place - here).Flat < 7);

        float Value(Vec3 p, float way)
        {
            var line = c.Place - p;
            if (!Perception.CanSee(motor.Map, p, c.Place)) return -100;
            var score = -MathF.Abs(line.Flat - ideal) * 1.6f - way * 1.2f;
            if ((p - here).Flat < 0.8f) score -= 6;
            var side = Vec3.Along(line.Heading + MathF.PI / 2) * 1.3f;
            if (!Perception.CanSee(motor.Map, p + side, c.Place) || !Perception.CanSee(motor.Map, p + side * -1, c.Place)) score += 9;
            if (now < anchorUntil) score -= Math.Max(0, (p - anchor).Flat - leash) * 3;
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
            if (ready && c.Visible && now - c.Since > skill.Reaction
                && MathF.Abs(Angle.Wrap((c.Place - motor.Position).Heading - aim.Look)) < 0.25f) hands.Shoot(now);
            return new(wish, AimSpeed, ready, c);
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
        State = choice.Goal switch { Goal.Heal => "going for a herb", Goal.Capsule => "going for a virus capsule", _ => "going for ammunition" };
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
        if (perception.Hunch(now, motor.Position) is { } hunch) (patrol, patrolling) = (hunch, true);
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
