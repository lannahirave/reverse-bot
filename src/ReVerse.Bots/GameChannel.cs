using System.Buffers.Binary;

namespace ReVerse.Bots;

internal sealed class GameChannel(Action<byte[]> send, bool everyFrame = false)
{
    private const int MaxRecords = 30, MaxBytes = 450, MaxInFlight = 90;

    public const int MaxFrame = 476;
    private static readonly long ResendAfter = 250;

    private readonly GamePacking.Window incoming = new();
    private readonly SortedDictionary<int, (byte Op, byte[] Payload)> waiting = [];
    private readonly List<byte[]> pieces = [];
    private const int MaxMessage = 1 << 20;
    private int pieceBytes;
    private readonly LinkedList<Outgoing> outgoing = [];
    private uint sequence;
    private int nextIn = 1, nextOut = 1, unacknowledgedFrames;
    private const long EmptyAnswerGap = 500;
    private long emptyAnswered = -EmptyAnswerGap;
    private const long KeepAliveGap = 1000;
    private long sentAt;

    private sealed class Outgoing(int number, byte op, byte[] payload)
    {
        public readonly int Number = number;
        public readonly byte Op = op;
        public readonly byte[] Payload = payload;
        public long SentAt = -1;
    }

    public static GameChannel ForGuest(Action<byte[]> send) => new(send, everyFrame: true);

    public bool KeepAlive { get; init; }
    public int Unacknowledged => outgoing.Count;

    public event Action<byte, byte[]>? Message;

    public void Receive(byte[] data)
    {
        var frame = GameFrame.Parse(data);
        while (outgoing.First is { } node && node.Value.SentAt >= 0 && (sbyte)(frame.Acknowledged - (byte)node.Value.Number) >= 0)
            outgoing.RemoveFirst();
        var offset = 0;
        foreach (var (op, payload) in frame.Records)
        {
            if ((op & 3) == 0)
            {
                Drain();
                Message?.Invoke(op, (op & 0x10) != 0 ? GamePacking.Unpack(payload, incoming, false) : payload);
                continue;
            }
            var number = nextIn + (sbyte)(byte)(frame.FirstReliable + offset++ - nextIn);
            if (number >= nextIn) waiting.TryAdd(number, (op, payload));
        }
        if (offset > 0) unacknowledgedFrames++;
        else if (everyFrame && Environment.TickCount64 - emptyAnswered >= EmptyAnswerGap)
        {
            emptyAnswered = Environment.TickCount64;
            unacknowledgedFrames++;
        }
        Drain();
    }

    private void Drain()
    {
        while (waiting.TryGetValue(nextIn, out var record))
        {
            var (op, payload) = record;
            var piece = (op & 8) != 0;
            if (!piece)
            {
                if (pieces.Count > 0) payload = [.. pieces.SelectMany(p => p), .. (op & 3) == 3 ? [] : payload];
                if ((op & 0x10) != 0)
                {
                    try { payload = GamePacking.Unpack(payload, incoming, true); }
                    catch { waiting.Remove(nextIn); throw; }
                }
            }
            waiting.Remove(nextIn++);
            if (piece)
            {
                pieces.Add(payload);
                if ((pieceBytes += payload.Length) <= MaxMessage) continue;
                pieces.Clear();
                pieceBytes = 0;
                throw new FormatException("a message without an end");
            }
            pieces.Clear();
            pieceBytes = 0;
            Message?.Invoke(op, payload);
        }
    }

    public void Queue(byte op, byte[] payload) => outgoing.AddLast(new Outgoing(nextOut++, op, payload));

    public void Flush(long now, (byte Op, byte[] Payload)? unreliable = null)
    {
        while (true)
        {
            var batch = new List<Outgoing>();
            var size = 0;
            foreach (var item in outgoing)
            {
                if (outgoing.First!.Value.Number + MaxInFlight <= item.Number) break;
                var due = item.SentAt < 0 || now - item.SentAt > ResendAfter;
                if (!due) { if (batch.Count > 0) break; continue; }
                if (batch.Count == MaxRecords || batch.Count > 0 && size + item.Payload.Length + 2 > MaxBytes) break;
                batch.Add(item);
                size += item.Payload.Length + 2;
            }
            if (batch.Count == 0 && unreliable is null && unacknowledgedFrames == 0 && !(KeepAlive && now - sentAt >= KeepAliveGap)) return;
            sentAt = now;

            var first = batch.Count > 0 ? batch[0].Number : unreliable is null ? 0 : nextOut;
            var body = new List<byte> { 0x20 };
            body.AddRange(PeerCodec.U32(++sequence));
            body.Add((byte)first);
            body.Add((byte)(nextIn - 1));
            body.Add((byte)(Math.Min(unacknowledgedFrames, 255) - 1));
            body.Add(0);
            unacknowledgedFrames = 0;
            foreach (var item in batch)
            {
                var repeat = item.SentAt >= 0 && (item.Op & 3) == 1;
                Record(body, (byte)(repeat ? item.Op & ~3 | 2 : item.Op), item.Payload);
                item.SentAt = now;
            }
            if (batch.Count == 0 && unreliable is { } extra) { Record(body, extra.Op, extra.Payload); unreliable = null; }
            send([.. body]);
        }
    }

    private static void Record(List<byte> body, byte op, byte[] payload)
    {
        if (payload.Length + 2 > MaxFrame - 9) throw new InvalidOperationException($"record of {payload.Length} bytes does not fit a frame");
        body.Add((byte)(payload.Length > 255 ? op | 4 : op));
        body.Add((byte)payload.Length);
        body.AddRange(payload);
    }
}
