using System.Buffers.Binary;

namespace ReVerse.Bots;

internal static class ConnectionCheck
{
    private const uint Bot = 0x955b9ac3, Host = 0xd893c39f, Guest = 0xc7654da2;

    public static int Run()
    {
        var membership = new Membership();
        var sent = new List<(string To, byte[] Body)>();
        var toGuest = new List<byte[]>();
        var host = new PeerLink(2, Bot, Host, PeerLink.DefaultProtocolByte, false, _ => { }, membership, p => sent.Add(("host", PeerCodec.Decode(p)!)))
            { IsRepresentative = true };
        var guest = new PeerLink(1, Bot, Guest, PeerLink.DefaultProtocolByte, false, _ => { }, membership, p =>
        {
            var body = PeerCodec.Decode(p)!;
            sent.Add(("guest", body));
            toGuest.Add(body);
        });
        var channel = GameChannel.ForGuest(data => guest.SendPeerData(data));
        guest.PeerData += (_, data) => channel.Receive(data);
        var failures = new List<string>();
        void Expect(bool ok, string what) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures.Add(what); }

        ushort guestSequence = 0;
        void FromGuest(byte kind, byte[] record) =>
            guest.Receive(PeerCodec.Encode(PeerCodec.Stream(kind, Guest, Bot, LastSequence(toGuest, kind), [(++guestSequence, record)])));
        guest.Receive(PeerCodec.Encode(PeerCodec.Control(1, 1, 2, 3, 4, 5, 6, 7, 8)));
        guest.Receive(PeerCodec.Encode(PeerCodec.Control(3, 0, 1)));
        guest.Tick();
        FromGuest(2, [1]);
        guestSequence = 0;
        FromGuest(3, [1, 3]);
        Expect(!Records(sent, "guest", 3).Any(r => r is [1, 4, ..]), "no index announced before the host gave one");
        Expect(Records(sent, "guest", 3).Any(r => r is [1, 3]), "the bot asks the other guest for its index");

        host.Receive(PeerCodec.Encode(PeerCodec.Control(1, 1, 2, 3, 4, 5, 6, 7, 8)));
        host.Receive(PeerCodec.Encode(PeerCodec.Control(3, 0, 1)));
        host.Tick();
        host.Receive(PeerCodec.Encode(PeerCodec.Stream(3, Host, Bot, 0, [(1, [1, 2, 3])])));
        Expect(guest.LocalIndex == 3, "the index from the host is known on the guest's link too");

        sent.Clear();
        FromGuest(3, [1, 3]);
        Expect(Records(sent, "guest", 3).Any(r => r is [1, 4, 3]), "the guest's repeated question is answered with 01 04 03");

        FromGuest(3, [1, 4, 5]);
        Expect(guest.RemoteIndex == 5, "the guest's own announcement is kept");
        Thread.Sleep(600);
        sent.Clear();
        guest.Tick();
        Expect(!Records(sent, "guest", 3).Any(r => r is [1, 3]), "no more questions once the guest has answered");

        sent.Clear();
        guest.Receive(PeerCodec.Encode(PeerCodec.PeerData(Guest, Bot, [0x20, 0, 0, 0, 1, 1, 0, 0xff, 0, 0x01, 3, (byte)'a', (byte)'b', (byte)'c'])));
        channel.Flush(0);
        var data = sent.Where(s => s.To == "guest" && s.Body is [4, 2, ..]).Select(s => s.Body[12..]).ToList();
        Expect(data.Count == 1 && data[0][6] == 1, "a reliable game record from the guest is acknowledged");

        byte[] KeepAlive(byte n) => PeerCodec.Encode(PeerCodec.PeerData(Guest, Bot, [0x20, 0, 0, 0, n, 0, 0, 0xff, 0]));
        int Answers() => sent.Count(s => s.To == "guest" && s.Body is [4, 2, ..]);
        Thread.Sleep(600);
        sent.Clear();
        guest.Receive(KeepAlive(0x10));
        channel.Flush(0);
        var first = sent.Where(s => s.To == "guest" && s.Body is [4, 2, ..]).Select(s => s.Body[12..]).ToList();
        Expect(first.Count == 1 && first[0][5] == 0 && first[0][7] == 0, "an empty keep-alive is answered with an empty packet acknowledging it");
        guest.Receive(KeepAlive(0x11));
        channel.Flush(0);
        Expect(Answers() == 1, "a second empty packet within 0.5 s gets no answer (no acknowledgement ping-pong)");
        Thread.Sleep(600);
        guest.Receive(KeepAlive(0x12));
        channel.Flush(0);
        Expect(Answers() == 2, "the next keep-alive 1.1 s apart is answered again");

        List<object?[]> answers = [];
        var reader = new GameChannel(_ => { });
        reader.Message += (op, body) => { var p = 0; if (op == 0x11 && Pack.Read(body, ref p) is object?[] { Length: 7 } v) answers.Add(v); };
        var game = new GameSession(Bot, Host, 12, "check", "check", reader.Receive, _ => { });
        var asking = new GameChannel(frame => game.Receive(frame, 0));
        asking.Queue(0x01, Pack.Array(new object?[] { 1, 9, Guest }, 0x72419eb0, 0, 10, 255, -1, 0));
        asking.Flush(0);
        game.Tick(10);
        Expect(answers.Count == 1 && answers[0] is [object?[] and [0L, byte[] and [0, 2], 772L, _, _, Dictionary<object, object?> named], 0x72419eb0L, 1L, ..]
            && named is { Count: 1 } && named.ContainsKey(9L), "a question from member 9 is answered to member 9");

        List<GameFrame> fromBot = [];
        var joining = new GameChannel(frame => fromBot.Add(GameFrame.Parse(frame)));
        for (var i = 0; i < 180; i++) joining.Queue(0x51, [(byte)i]);
        joining.Flush(0);
        byte[] Acknowledging(uint frame, byte number, byte count) => [0x20, .. PeerCodec.U32(frame), 0, number, count, 0];
        joining.Receive(Acknowledging(1, 90, 0));
        joining.Flush(10);
        joining.Receive(Acknowledging(2, 180, 0xff));
        fromBot.Clear();
        joining.Queue(0x31, [1]);
        joining.Flush(20);
        Expect(joining.Unacknowledged == 1 && fromBot.SelectMany(f => f.Records).Any(r => r.Op == 0x31),
            "an acknowledgement counts with the count byte 0xff, so the next message goes out");

        Robustness(Expect);
        Console.WriteLine(failures.Count == 0 ? "CONNECTION CHECK PASS" : $"CONNECTION CHECK FAIL ({failures.Count})");
        return failures.Count == 0 ? 0 : 1;
    }

    private static void Robustness(Action<bool, string> expect)
    {
        var deep = Enumerable.Repeat((byte)0x91, 100_000).Append((byte)0).ToArray();
        var at = 0;
        var refused = false;
        try { Pack.Read(deep, ref at); }
        catch (FormatException) { refused = true; }
        expect(refused, "a message nested 100000 deep is refused");

        Hands Fresh(string who) { var hands = new Hands(Skill.Level(1), new Random(1)); hands.Reset(who); return hands; }
        void Shot(Hands hands, long from) { hands.Tick(from); hands.Shoot(from); hands.Tick(from + 600); }
        var ada = Fresh("Ada");
        Shot(ada, 10_000);
        var before = (ada.Rounds, ada.Reserve);
        ada.Reload(12_000);
        ada.Magazine(false, false, -1, 12_500);
        ada.Tick(16_000);
        expect(before == (0, 12) && (ada.Rounds, ada.Reserve) == before, $"the crossbow's broken-off reload loads nothing ({ada.Rounds}+{ada.Reserve})");
        ada.Reload(17_000);
        ada.Tick(20_000);
        ada.Magazine(false, false, -1, 20_100);
        expect((ada.Rounds, ada.Reserve) == before, $"nor does one that had just ended here ({ada.Rounds}+{ada.Reserve})");
        var jill = Fresh("Jill");
        for (var i = 0; i < 5; i++) Shot(jill, 10_000 + i * 2000);
        var rounds = jill.Rounds;
        jill.Reload(30_000);
        jill.Magazine(false, false, -1, 30_100);
        jill.Tick(34_000);
        expect(rounds < 29 && jill.Rounds > rounds, $"a shot taken back does not break off the rifle's reload ({rounds}, then {jill.Rounds})");
        foreach (var (since, left) in new[] { (1200, 0), (300, 1) })
        {
            var last = Fresh("Jill");
            for (var i = 0; i < 5; i++) Shot(last, 10_000 + i * 2000);
            last.Tick(20_000);
            last.Shoot(20_000);
            last.Tick(20_200);
            last.Carried(1);
            last.Reload(20_250);
            last.Magazine(false, true, last.Rounds + 1, 20_000 + since);
            expect(last.Reserve == left, $"one round more {since} ms after a shot: {last.Reserve} left to carry");
        }
        Hands Emptied(string who, bool sidearm, int shots)
        {
            var hands = Fresh(who);
            if (sidearm) hands.Draw(true, 5_000);
            for (var i = 0; i < shots; i++) Shot(hands, 10_000 + i * 2000);
            return hands;
        }
        foreach (var (who, sidearm, thrown, full) in new[] { ("Claire", true, false, true), ("Claire", true, true, false), ("Claire", false, false, false), ("Jill", true, false, false) })
        {
            var hands = Emptied(who, sidearm, 4);
            var (left, magazine) = (hands.Rounds, hands.Rounds + 4);
            hands.Dodge(40_000, 0);
            hands.Tick(40_300);
            if (thrown) hands.Drop(40_300);
            hands.Tick(40_700);
            var during = hands.Rounds;
            hands.Tick(40_760);
            expect(during == left && hands.Rounds == (full ? magazine : left), $"{who}{(sidearm ? ", pistol" : "")}{(thrown ? ", thrown" : "")}: {left} rounds before a dodge, {during} in it, {hands.Rounds} after it");
        }
        var claire = Emptied("Claire", true, 9);
        claire.Dodge(40_000, 0);
        claire.Tick(40_300);
        claire.Magazine(true, false, 9, 40_500);
        claire.Tick(40_760);
        expect(claire.Rounds == 9, $"the host says first that it is loaded ({claire.Rounds})");
        claire.Magazine(true, false, -9, 41_500);
        claire.Tick(41_520);
        expect(claire.Rounds == 0, $"the host does not know about it ({claire.Rounds})");
    }

    private static ushort LastSequence(List<byte[]> bodies, byte kind)
    {
        ushort last = 0;
        foreach (var body in bodies)
        {
            if (body.Length < 12 || body[0] != kind || body[1] != 1) continue;
            for (var position = 12; position + 4 <= body.Length; position += 4 + BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position + 2)))
                last = Math.Max(last, BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position)));
        }
        return last;
    }

    private static IEnumerable<byte[]> Records(List<(string To, byte[] Body)> sent, string to, byte kind)
    {
        foreach (var (target, body) in sent)
        {
            if (target != to || body.Length < 12 || body[0] != kind || body[1] != 1) continue;
            var position = 12;
            while (position + 4 <= body.Length)
            {
                var length = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position + 2));
                yield return body.AsSpan(position + 4, length).ToArray();
                position += 4 + length;
            }
        }
    }
}
