namespace ReVerse.Bots;

internal sealed class Gait
{
    public const ushort Start = 0x8201, Loop = 0x8401, End = 0x8800, Pressed = 0x8200;
    private const int EndTime = 450, PressTime = 60, LongTap = 100;
    private enum Phase { Stand, Start, Loop, End, Act }
    private Phase phase;
    private long since, until, tapUntil;
    private ushort key;
    private int second;

    public ushort Word { get; private set; }
    public bool Acting => phase == Phase.Act;
    public bool Walking => phase is Phase.Start or Phase.Loop;
    public void Finish(long at) => until = at;
    public bool Over(long now) => now >= until;

    public void Reset() => (phase, Word, key, since, tapUntil) = (Phase.Stand, 0, 0, 0, 0);

    private void To(Phase next, long now) => (phase, since) = (next, now);

    public float Walk(bool moving, long now, int startTime)
    {
        if (phase == Phase.Act)
        {
            var pressed = now - since < (second > 0 ? LongTap : PressTime) || second > 0 && now - since >= second && now - since < second + LongTap;
            Word = pressed ? key : (ushort)0;
            if (now >= until && !pressed) To(Phase.Stand, now);
            return 0;
        }
        if (phase == Phase.Stand && moving) To(Phase.Start, now);
        else if (phase == Phase.Start && now - since >= startTime) To(moving ? Phase.Loop : Phase.End, now);
        else if (phase == Phase.Loop && !moving) To(Phase.End, now);
        else if (phase == Phase.End && now - since >= EndTime) To(Phase.Stand, now);
        var t = now - since;
        (Word, var share) = phase switch
        {
            Phase.Start => (Start, !moving ? 0 : 0.25f + 0.6f * Math.Min(1, t / (float)startTime)),
            Phase.Loop => (Loop, 1f),
            Phase.End => (End, 0f),
            _ => ((ushort)0, 0f)
        };
        if (now < tapUntil) Word |= (ushort)(key | 0x8000);
        return share;
    }

    public void Tap(ushort bit, long now) => (key, tapUntil) = (bit, now + PressTime);

    public void Press(ushort bit, int again, int time, long now)
    {
        To(Phase.Act, now);
        tapUntil = 0;
        (key, second, until) = ((ushort)(bit | (again > 0 ? 0x8000 : Pressed)), again, now + time);
        Word = key;
    }
}
