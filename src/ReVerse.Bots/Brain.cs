namespace ReVerse.Bots;

internal sealed class Brain
{
    private const int HerbHealth = 200;

    private readonly IWorld world;
    private readonly NavMap[] maps;
    private readonly Action<string> log;
    private readonly Perception perception;
    private readonly Decision decision;
    private readonly Motor motor;
    private readonly Hands hands;
    private readonly Aim aim;
    private readonly Gait gait = new();
    private readonly HumanTactics human;
    private readonly CreatureTactics creature;

    private long time, spawnedAt = -1, lastCommand, stunnedUntil, risesAt, coughsUntil;
    private float facing, health, maxHealth = 500, keen;
    private int capsules;
    private readonly int interval;
    private readonly Random random;
    private readonly bool ruthless;
    private bool alarm, waiting, mapKnown;

    public Brain(IWorld world, NavMap[] maps, int skillLevel, int seed, Action<string> log, Skill? tried = null)
    {
        (this.world, this.maps, this.log) = (world, maps, log);
        var skill = tried ?? Skill.Level(skillLevel);
        interval = skill.Step;
        random = new Random(seed);
        ruthless = skill.Ruthless;
        Temper = (Temper)random.Next(4);
        perception = new(world, skill, random);
        decision = new(world, perception, skill, Temper);
        motor = new(log);
        hands = new(skill, random);
        aim = new(skill, random);
        human = new(perception, motor, hands, aim, skill, Temper, random, log);
        decision.Decoys = human.Decoys;
        creature = new(perception, motor, aim, gait, skill, random, log);
        world.Spawned += Spawn;
        world.Hit += Hit;
        world.Health += left => health = left;
        world.Magazine += (sidearm, exact, rounds) => hands.Magazine(sidearm, exact, rounds, time);
        world.Reserve += hands.Carried;
        world.Received += Received;
        world.Refused += Refused;
        world.Armed += Armed;
        world.Staggered += Staggered;
        world.Struck += Struck;
        world.Executing += () => creature.Execute(time);
        world.MatchOver += MatchOver;
    }

    public Temper Temper { get; }
    public Vec3 Position => motor.Position;
    public string State { get; private set; } = "waiting";
    public Motor Motor => motor;
    public Choice Goal => decision.Current;
    public int Capsules => capsules;
    public int Rest(long now) => (int)Math.Clamp(lastCommand + interval - now, 1, 8);
    public Hands Hands => hands;

    private void Spawn(Actor self)
    {
        var map = motor.Map;
        var best = maps.Select(m => (Map: m, Distance: m.Spawns.Min(s => (s - self.Position).Length))).OrderBy(m => m.Distance).FirstOrDefault();
        if (!mapKnown && best.Map is not null && best.Distance < 2)
        {
            map = best.Map;
            mapKnown = !self.Creature;
            log($"map: {map.Name} ({map.CellCount} floor cells, {map.Items.Length} item spots); temper: {Temper}");
        }
        else if (map is null) log("unknown map: the bot can aim and shoot but not walk");
        motor.Place(map, self.Position);
        facing = Angle.Wrap(self.Heading);
        aim.Reset(facing);
        hands.Reset(self.Prefab, time);
        human.Reset();
        decision.Reset();
        maxHealth = self.Creature ? 500 : Survivor.Of(self.Prefab).FullHealth;
        (spawnedAt, lastCommand, health, alarm, stunnedUntil, risesAt, coughsUntil) = (-1, 0, maxHealth, false, 0, 0, 0);
        if (ruthless) keen = random.Next(13);
        if (!self.Creature) capsules = 0;
    }

    private void MatchOver()
    {
        (mapKnown, capsules) = (false, 0);
        motor.Place(null, motor.Position);
        herbs.Clear();
        perception.Forget();
    }

    private void Hit(int attacker, int victim, int damage)
    {
        perception.Hit(time, attacker, victim, motor.Position);
        if (attacker == world.OwnSlot && victim != attacker) { hands.Landed(); creature.Landed(victim, damage, time); }
        if (victim != world.OwnSlot) return;
        if (world.Own is { } self && self.Protected(time)) damage = 0;
        health -= damage;
        creature.Hurt(damage);
        if (attacker == victim) return;
        human.Hurt();
        alarm |= decision.Current.Contact?.Actor.Slot != attacker;
    }

    private readonly Dictionary<int, int> herbs = [];
    private void WatchHerbs()
    {
        if (motor.Map is not { } map) return;
        foreach (var (spot, what) in world.Items)
        {
            if (spot >= map.Items.Length || map.Items[spot].Kind != Item.Herb) continue;
            if (what == 0 && herbs.GetValueOrDefault(spot) != 0) perception.Herb(map.Items[spot].Position, HerbHealth);
            herbs[spot] = what == IWorld.FakeVirus ? 0 : what;
        }
    }

    private void Received(Item item)
    {
        log($"picked up: {item}");
        switch (item)
        {
            case Item.Virus: capsules = Math.Min(capsules + 1, 2); break;
            case Item.Herb: health = Math.Min(maxHealth, health + HerbHealth); break;
            case Item.Ammo: hands.Found(); break;
        }
    }

    private void Armed(int type)
    {
        var heavy = Heavy.OfType(type);
        log(heavy is null ? $"picked up a super weapon the bots cannot use: {type:x4}" : $"picked up: {heavy.Name}");
        hands.Arm(heavy);
    }

    private void Refused(Item item)
    {
        if (item == Item.Virus) capsules = 2;
        if (item == Item.Herb) health = maxHealth;
        if (motor.Map is { } map && map.Items.Length > 0)
            motor.GiveUp(map.Items.Where(i => i.Kind == item).MinBy(i => (i.Position - motor.Position).Length).Position, time + 15000);
    }

    private void Struck(Stun stun)
    {
        if (world.Own is not { Creature: false }) return;
        if (stun.Walks) coughsUntil = Math.Max(coughsUntil, time + stun.Time);
        else
        {
            hands.Drop(time);
            motor.Halt();
            (stunnedUntil, risesAt) = (Math.Max(stunnedUntil, time + stun.Time), Math.Max(risesAt, time + stun.Roll));
        }
        hands.Hold(Math.Max(stunnedUntil, coughsUntil));
    }

    private void Staggered(Vec3 place, int milliseconds)
    {
        if ((place - motor.Position).Flat is > 0.3f and < 6) motor.Correct(place);
        if (world.Own is { Creature: true }) motor.Halt();
        creature.Interrupt();
        hands.Drop(time);
        stunnedUntil = Math.Max(stunnedUntil, time + milliseconds);
    }

    public UserCommand? Think(long now)
    {
        time = now;
        WatchHerbs();
        if (world.Own is not { } self || world.Ended) { State = "waiting"; return null; }
        if (lastCommand != 0 && now - lastCommand < interval) return null;
        var seconds = lastCommand == 0 ? 0 : Math.Clamp((now - lastCommand) / 1000f, 0, 0.1f);
        lastCommand = now;
        var first = spawnedAt < 0;
        if (first)
        {
            spawnedAt = now;
            perception.Reset(now);
            waiting = !world.Fighting;
            creature.Reset(self, now);
        }
        else motor.Settle(seconds);

        hands.Tick(now);
        hands.Body = facing;
        if (human.HealsAt >= 0) self.ProtectedUntil = Math.Max(self.ProtectedUntil, human.HealsAt - HumanTactics.HealTime + Survivor.Of(self.Prefab).HealGuard);
        if (human.HealsAt >= 0 && now >= human.HealsAt)
        {
            health = Math.Min(maxHealth, health + maxHealth / 5);
            human.HealsAt = -1;
        }
        var order = default(Order);
        if (world.Fighting && self.Alive && !first)
        {
            if (waiting) { waiting = false; perception.Reset(now); }
            if (perception.Update(now, seconds, motor.Position, aim.Look, motor.Map))
            {
                var share = self.Creature ? creature.Health : Math.Clamp(health / maxHealth, 0, 1);
                human.Health = share;
                if (decision.Update(now, motor.Position, new(self.Creature, share,
                    hands.Dual || hands.Stance || hands.HeavyOut || human.Pistol ? hands.Full : hands.RifleRounds,
                    hands.Reserve, capsules, !hands.SidearmFails, hands.Full, now - spawnedAt < 15000, hands.Heavy is not null,
                    keen * Math.Clamp(1 - (now - spawnedAt) / 15000f, 0, 1), hands.Who.Primary.Most), motor, alarm))
                    if (self.Creature) creature.Switch(); else human.Switch();
                alarm = false;
            }
            if (now < stunnedUntil && self.Creature) gait.Walk(false, now, 1);
            else if (now < stunnedUntil)
            {
                if (now >= risesAt && human.Rise(now, seconds) is { } roll) { order = roll; stunnedUntil = now; hands.Hold(coughsUntil); }
            }
            else order = self.Creature ? creature.Run(decision.Current, now, seconds, ref facing) : human.Run(decision.Current, now, seconds);
            State = now < stunnedUntil ? "stunned" : self.Creature ? creature.State : human.State;
        }
        else
        {
            hands.Drop(now);
            creature.Stop();
            motor.Halt();
            State = !self.Alive ? "dead" : world.Fighting ? "spawned" : "waiting for the fight";
        }

        var step = motor.Walk(order.Wish, order.Speed, order.Gain == 0 ? 15 : order.Gain, seconds);
        return self.Creature ? Creature(now, step, first) : Human(now, step, order, first, seconds);
    }

    private UserCommand Human(long now, Vec3 step, Order order, bool first, float seconds)
    {
        var moving = step.Flat > 0.0005f;
        var dodging = hands.Dodging(now);
        var hold = !dodging && (hands.Busy(now) ? hands.Placing(now) : order.Aiming || hands.Trigger is Trigger.Attack);
        if (hold) facing = aim.Look;
        else if (moving && !dodging)
            facing = Angle.Turn(facing, step.Heading, 12 * seconds);
        var eye = motor.Position + new Vec3(0, Perception.EyeHeight, 0);
        var kind = hands.Placing(now) ? hands.Doing(now)!.Kind : (SkillKind?)null;
        var place = kind == SkillKind.Decoy ? human.DecoyPlace : null;
        var spot = kind == SkillKind.Trap ? order.Target is { } trapped ? trapped.Place : motor.Position + Vec3.Along(facing) * 4 : order.Point;
        var heavy = hands.HeavyOut && order.Target is not null;
        var far = order.Target is { } aimed ? (aimed.Place - motor.Position).Flat : 0;
        var point = place ?? (hold ? aim.Point(eye, order.Target, hands.Burst, now, hands.Lead(far), spot, heavy ? hands.Lift(far) : null) : default);
        if (hands.Dart && hands.Trigger == Trigger.Attack) hands.DartHits = perception.Strikes(motor.Map, eye, point, now);
        var body = hands.Doing(now) is { Motion: 1 } || kind is not null;
        var intent = hands.StanceStarts(now) ? Intent.Stance : body ? hands.SkillStarts(now) && hands.Doing(now)!.Motion == 1 ? Intent.None : Intent.Idle
            : dodging ? hands.DodgeStarts(now) ? Intent.Jog : Intent.Idle
            : hold ? moving ? Intent.HoldWalk | Intent.Focus : Intent.Hold | Intent.Focus : moving ? Intent.Jog : Intent.Idle;
        hands.Jogging = intent == Intent.Jog;
        return new UserCommand
        {
            Time = now - spawnedAt + 4,
            Position = motor.Position,
            Facing = facing,
            MovePower = moving && kind is not SkillKind.Hook ? 1 : 0,
            MoveHeading = dodging ? hands.DodgeHeading : moving ? step.Heading : facing,
            Look = aim.Look,
            Hold = hold,
            Eye = eye,
            Aim = point,
            Intent = intent,
            Trigger = hands.Trigger,
            TriggerId = hands.TriggerId,
            Skills = hands.Skills,
            WeaponSync = now - spawnedAt < 20 ? 0 : hands.WeaponSync,
            Shell = hands.Shell,
            SkillVersion = hands.SkillVersion(now),
            Spread = first ? 0 : hands.Spread
        };
    }

    private UserCommand Creature(long now, Vec3 step, bool first)
    {
        var walking = (gait.Word & 1) != 0;
        var eye = motor.Position + new Vec3(0, CreatureTactics.Eye, 0);
        return new UserCommand
        {
            Time = now - spawnedAt + 4,
            Creature = true,
            Position = motor.Position,
            Facing = facing,
            MovePower = walking ? 1 : 0,
            MoveHeading = walking && step.Flat > 0.0005f ? step.Heading : facing,
            Look = aim.Look,
            Hold = creature.Aiming,
            Eye = eye,
            Aim = creature.Aiming ? aim.Point(eye, creature.Victim, 0, now, creature.Lead, creature.Mark) : default,
            WeaponSync = now - spawnedAt < 20 ? 0 : hands.WeaponSync,
            SpeedRate = creature.SpeedRate,
            CreatureActions = first ? (ushort)0 : gait.Word
        };
    }
}
