namespace ReVerse.Bots;

internal enum Goal { Patrol, Hunt, Fight, Reload, Heal, Capsule, Ammo, Escape, Weapon }

internal enum Temper { Aggressive, Careful, Collector, Hunter }

internal readonly record struct Choice(Goal Goal, float Score, Contact? Contact = null, int Spot = -1)
{
    public bool Same(Choice other) => Goal == other.Goal && Spot == other.Spot && Contact?.Actor.Slot == other.Contact?.Actor.Slot;
}

internal readonly record struct Condition(bool Creature, float Health, int Rounds, int Reserve, int Capsules, bool Sidearm, int Magazine = 30, bool Fresh = false, bool Armed = false, float Keen = 0, int Most = 120);

internal sealed class Decision(IWorld world, Perception perception, Skill skill, Temper temper)
{
    private const int Commitment = 600, Margin = 12, GuessReach = 25, Handful = 200;
    private readonly List<Choice> choices = [];
    private Choice challenger;
    private long since;

    public Choice Current { get; private set; } = new(Goal.Patrol, 0);
    public IReadOnlyList<int> Decoys { get; set; } = [];

    public void Reset() => (Current, challenger, since) = (new(Goal.Patrol, 0), default, 0);

    public bool Update(long now, Vec3 position, Condition self, Motor motor, bool alarm)
    {
        choices.Clear();
        choices.Add(new(Goal.Patrol, 12));
        var threat = 0f;
        foreach (var c in perception.Contacts)
        {
            var distance = (c.Place - position).Flat;
            threat += c.Sure(now) * Math.Clamp(1.2f - distance / 20, 0, 1) * (c.Creature ? 1.3f : 1);
        }
        threat = Math.Min(threat, 1);
        foreach (var c in perception.Contacts)
            choices.Add(self.Creature ? ForCreature(now, position, c) : ForHuman(now, position, c, self, threat));
        if (!self.Creature) Supplies(now, position, self, motor, threat);

        var (best, still) = (choices[0], -1);
        for (var i = 0; i < choices.Count; i++)
        {
            if (choices[i].Score > best.Score) best = choices[i];
            if (still < 0 && choices[i].Same(Current)) still = i;
        }
        if (still < 0) return Take(best, now);
        Current = Current with { Score = choices[still].Score, Contact = choices[still].Contact };
        if (best.Same(Current)) { challenger = default; return false; }
        if (alarm && best.Score > Current.Score) return Take(best, now);
        if (skill.Sharp && best is { Goal: Goal.Fight, Contact.Visible: true } && best.Score > Current.Score && Current is not { Goal: Goal.Fight, Contact.Visible: true })
            return Take(best, now);
        if (now - since < Commitment || best.Score < Current.Score + Margin) { challenger = default; return false; }
        if (!best.Same(challenger) || challenger.Score == 0) { challenger = best; return false; }
        return Take(best, now);
    }

    private bool Take(Choice choice, long now)
    {
        var changed = !choice.Same(Current);
        (Current, since, challenger) = (choice, now, default);
        return changed;
    }

    private Choice ForHuman(long now, Vec3 position, Contact c, Condition self, float threat)
    {
        var distance = (c.Place - position).Flat;
        var hurt = 1 - self.Health;
        var shielded = Shielded(c, now) * (c.Creature ? 30 * Math.Clamp((distance - 4) / 4, 0, 1) : 30);
        var dry = self.Rounds + self.Reserve == 0 && !self.Sidearm;
        if (c.Visible || now - c.SeenAt < 900 && c.Blur == 0)
        {
            if (dry) return new(Goal.Escape, 30 + 45 * threat, c);
            var score = 72 - distance * 0.6f - 18 * hurt + (now - c.HurtAt < 2500 ? 12 : 0)
                + (temper == Temper.Aggressive ? 12 : 0) + (temper == Temper.Careful ? -6 * hurt : 0)
                + (skill.Points > 0 ? skill.Points * Quick(c) : Weak(c) + (c.Creature && distance < 8 ? 12 : 0)) - shielded;
            return new(Goal.Fight, score, c);
        }
        if (dry) return new(Goal.Escape, 5, c);
        return new(Goal.Hunt, 15 + 40 * c.Sure(now) - 25 * hurt - distance * 0.3f + (now - c.HurtAt < 4000 ? 8 : 0)
            + (temper == Temper.Hunter ? 12 : temper == Temper.Aggressive ? 6 : 0) - shielded, c);
    }

    private static float Shielded(Contact c, long now) => Math.Clamp((c.Actor.ProtectedUntil - now) / 1500f, 0, 1);

    private static float Weak(Contact c) => c.Left == 0 ? 0 : 12 * (1 - c.Left / (float)c.Actor.MaxHealth);

    private float Quick(Contact c)
    {
        var worth = world.Board.Worth(world.OwnSlot, 0, c.Actor.Slot);
        return Math.Min(3, worth.Total / (float)worth.Base) * Handful / (c.Rest + Handful);
    }

    private Choice ForCreature(long now, Vec3 position, Contact c)
    {
        var distance = (c.Place - position).Flat;
        var shielded = 20 * Shielded(c, now);
        return c.Visible || now - c.SeenAt < 900 && c.Blur == 0
            ? new(Goal.Fight, 75 - distance * 1.2f + (c.Creature ? -10 : 0) + Weak(c) - shielded, c)
            : new(Goal.Hunt, 20 + 35 * c.Sure(now) - distance * 0.4f - shielded, c);
    }

    private void Supplies(long now, Vec3 position, Condition self, Motor motor, float threat)
    {
        var careful = temper == Temper.Careful ? 12 : 0;
        if (self.Reserve > 0 && self.Rounds < self.Magazine)
            choices.Add(new(Goal.Reload, self.Rounds == 0 ? 92 : 14 + 45 * (1 - self.Rounds / (float)self.Magazine) - 45 * threat + careful / 2));
        if (motor.Map is not { Items.Length: > 0 } map) return;
        Choice heal = default, capsule = default, ammo = default;
        foreach (var (spot, what) in world.Items)
        {
            if (what == 0 || what > 21 || spot >= map.Items.Length) continue;
            var (kind, place) = map.Items[spot];
            if (what == IWorld.FakeVirus) kind = Decoys.Contains(spot) ? Item.None : Item.Virus;
            if (!(kind switch { Item.Herb => self.Health < 0.8f, Item.Virus => self.Capsules < 2, Item.Ammo => self.Reserve < self.Most * 3 / 4, _ => false })) continue;
            var distance = (place - position).Flat + MathF.Abs(place.Y - position.Y) * 2;
            if (spot == Current.Spot) distance -= Margin;
            if (distance > skill.Items || motor.GaveUp(place, now)) continue;
            var eager = (temper == Temper.Collector ? 15 : 0) + (skill.Ruthless ? 15 : 0);
            switch (kind)
            {
                case Item.Herb:
                    Better(ref heal, new(Goal.Heal, 18 + 75 * (1 - self.Health) - distance * 0.7f - 15 * threat + careful, null, spot));
                    break;
                case Item.Virus:
                    Better(ref capsule, new(Goal.Capsule, (self.Capsules == 0 ? 56 : 46) + (skill.Ruthless ? 20 : 0) - distance * 0.7f - 30 * threat + eager, null, spot));
                    break;
                case Item.Ammo:
                    var need = Math.Clamp(1 - (self.Rounds + self.Reserve) / ((self.Magazine + self.Most) * 0.46f), 0, 1);
                    Better(ref ammo, new(Goal.Ammo, 20 + 60 * need - distance * 0.6f - 20 * threat * (1 - need) + eager / 2 + 15 * Math.Max(0, 1 - distance / 6)
                        + (self.Fresh && threat < 0.3f ? 12 : 0), null, spot));
                    break;
            }
        }
        if (heal.Score > 0) choices.Add(heal);
        if (capsule.Score > 0) choices.Add(capsule);
        if (ammo.Score > 0) choices.Add(ammo);
        if (skill.Ruthless && !self.Armed && Weapon(now, position, self, motor, map, threat) is { Score: > 0 } weapon) choices.Add(weapon);
    }

    private Choice Weapon(long now, Vec3 position, Condition self, Motor motor, NavMap map, float threat)
    {
        Choice best = default;
        var underFire = perception.Contacts.Any(c => c.Visible && now - c.HurtAt < 2500);
        foreach (var spot in map.Shelves)
        {
            var place = map.Items[spot].Position;
            var seen = perception.Shelf(spot, now);
            if (seen is { } what && Heavy.OfItem(what) is null) continue;
            var way = (place - position).Flat;
            var distance = way + MathF.Abs(place.Y - position.Y) * 2 - (spot == Current.Spot ? Margin : 0);
            if (distance > (seen is null ? GuessReach : skill.Items) || motor.GaveUp(place, now)) continue;
            if (perception.Contacts.Any(c => !c.Creature && c.Sure(now) > 0.5f && (c.Place - place).Flat < way - 3)) continue;
            Better(ref best, new(Goal.Weapon, 60 + self.Keen - distance * (seen is null ? 1 : 0.5f) - 20 * threat - (underFire ? 20 : 0), null, spot));
        }
        return best;
    }

    private static void Better(ref Choice best, Choice other) { if (other.Score > best.Score) best = other; }
}
