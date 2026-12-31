namespace ReVerse.Bots;

internal readonly record struct Stun(int Time, int Roll, bool Walks = false)
{
    public static Stun? Of(long word, double seconds) => ((int)(word >> 8 & 0xff), (int)(word >> 16 & 0xff), (int)(word & 0xff)) switch
    {
        (0x01, <= 1, _) => new(1000, 250),
        (0x01, _, _) => new(2200, 1500),
        (0x02, _, _) => new(2500, 1500),
        (0x03, <= 1, _) => new(2500, 1500),
        (0x03, _, _) => new(3980, 2200),
        (0x04, _, _) => new(1200, 600),
        (0x05, _, _) => new(1820, 1000),
        (0x07, _, _) => Whole(seconds > 0 ? (int)(seconds * 1000) : 2000),
        (0x0c, _, _) => new(1500, 0, true),
        (0x0e, _, 2) => Whole(4000),
        (0x0e, _, 3) => Whole(2400),
        (0x0e, _, _) => Whole(1950),
        _ => null
    };

    private static Stun Whole(int time) => new(time, time);

    public static int OfCreature(long action, string form) => action switch
    {
        >= 4000 => 2000,
        >= 3002 => 1800,
        _ => form switch { "FatMolded" => 1100, "Lycan" => 1250, _ => 620 }
    };
}
