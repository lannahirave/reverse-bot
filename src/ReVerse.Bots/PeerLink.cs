using System.Buffers.Binary;

namespace ReVerse.Bots;

internal sealed class Membership
{
    public sbyte? Index;
}

internal sealed class PeerLink
{
    private readonly Action<string> log;
    private readonly Action<byte[]> sendPrimary;
    private readonly bool autoProto;
    private readonly byte firstByte;
    private readonly OutStream[] outStreams = [new(2), new(3)];
    private readonly ushort?[] lastIn = new ushort?[2];
    private DateTime lastPing = DateTime.MinValue;
    private DateTime lastHello = DateTime.MinValue;
    private DateTime lastAsk = DateTime.MinValue;
    private readonly Membership membership;
    private byte pingToken;
    private int answers;
    private byte candidate;
    private const int FirstAnswers = 3;
    private bool readySent, indexRequested;

    public const byte DefaultProtocolByte = 0x60;

    public ushort Number { get; }
    public uint SelfNonce { get; }
    public uint RemoteNonce { get; }
    public bool IsRepresentative { get; set; }
    public byte ProtocolByte { get; private set; }
    public bool Connected { get; private set; }
    public bool RemoteReady { get; private set; }
    public sbyte? LocalIndex => membership.Index;
    public sbyte? RemoteIndex { get; private set; }
    public int PeerDataPackets { get; private set; }
    public TimeSpan? RoundTrip { get; private set; }

    public event Action<PeerLink, byte[]>? PeerData;

    private sealed class OutStream(byte kind)
    {
        public readonly byte Kind = kind;
        public ushort NextSequence = 1;
        public bool SequenceLearned;
        public bool AnyDelivered;
        public readonly List<(ushort Sequence, byte[] Record)> Pending = [];
        public DateTime LastSend = DateTime.MinValue;
        public DateTime? FirstSend;
    }

    public PeerLink(ushort number, uint selfNonce, uint remoteNonce, byte protocolByte, bool autoProto,
        Action<string> log, Membership membership, Action<byte[]> sendPrimary)
    {
        this.membership = membership;
        Number = number;
        SelfNonce = selfNonce;
        RemoteNonce = remoteNonce;
        ProtocolByte = firstByte = candidate = protocolByte;
        this.autoProto = autoProto;
        this.log = log;
        this.sendPrimary = sendPrimary;
    }

    private void Send(byte[] body) => sendPrimary(PeerCodec.Encode(body));

    public void Receive(ReadOnlySpan<byte> primary)
    {
        var body = PeerCodec.Decode(primary);
        if (body is not { Length: >= 2 }) return;
        switch ((body[0], body[1]))
        {
            case (1, 2) when body.Length >= 3:
                Control(body);
                break;
            case (2, 1) or (3, 1):
                Stream(body);
                break;
            case (4, 2):
                Data(body);
                break;
        }
    }

    private void Control(byte[] body)
    {
        var subtype = body[2];
        var fields = body.AsSpan(3);
        switch (subtype)
        {
            case 0x01 when fields.Length >= 8:
                if (autoProto && !Connected && DateTime.UtcNow - lastHello > TimeSpan.FromMilliseconds(150) && ++answers > FirstAnswers)
                    ProtocolByte = (answers - FirstAnswers) % 2 == 1 ? ++candidate : firstByte;
                lastHello = DateTime.UtcNow;
                Send(PeerCodec.Control(0x02, [ProtocolByte, .. PeerCodec.U32(SelfNonce)]));
                break;
            case 0x03 when fields.Length >= 2:
                MarkConnected();
                Send(PeerCodec.Control(0x04, fields[0]));
                break;
        }
    }

    private void MarkConnected()
    {
        if (Connected) return;
        Connected = true;
        log($"peer {Number}: connected");
    }

    private void Stream(byte[] body)
    {
        if (body.Length < 12) return;
        var kind = body[0];
        var slot = kind - 2;
        var ack = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(10));
        MarkConnected();
        Acknowledged(outStreams[slot], ack);
        var position = 12;
        var delivered = false;
        while (position + 4 <= body.Length)
        {
            var sequence = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position));
            var length = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(position + 2));
            position += 4;
            if (position + length > body.Length) break;
            var record = body.AsSpan(position, length).ToArray();
            position += length;
            if (lastIn[slot] is null)
            {
                lastIn[slot] = (ushort)(sequence - 1);
                foreach (var stream in outStreams)
                    if (!stream.SequenceLearned && stream.Pending.Count == 0) stream.NextSequence = sequence;
            }
            delivered = true;
            if (sequence != (ushort)(lastIn[slot]!.Value + 1)) continue;
            lastIn[slot] = sequence;
            Record(kind, sequence, record);
        }
        if (delivered) SendStream(outStreams[slot], ackOnly: true);
    }

    private void Acknowledged(OutStream stream, ushort ack)
    {
        if (!stream.AnyDelivered && stream.Pending.Count > 0 && stream.Pending[0].Sequence != (ushort)(ack + 1)
            && !stream.Pending.Any(p => p.Sequence == ack))
        {
            var next = (ushort)(ack + 1);
            for (var i = 0; i < stream.Pending.Count; i++) stream.Pending[i] = ((ushort)(next + i), stream.Pending[i].Record);
            stream.NextSequence = (ushort)(next + stream.Pending.Count);
            stream.SequenceLearned = true;
            return;
        }
        var removed = stream.Pending.RemoveAll(p => (short)(ack - p.Sequence) >= 0);
        if (removed == 0) return;
        stream.AnyDelivered = stream.SequenceLearned = true;
        RoundTrip ??= DateTime.UtcNow - stream.FirstSend;
    }

    private void Record(byte kind, ushort sequence, byte[] record)
    {
        if (kind == 2 && record is [1])
        {
            RemoteReady = true;
            log($"peer {Number}: ready");
            return;
        }
        if (kind != 3 || record.Length < 2 || record[0] != 1) return;
        switch (record[1])
        {
            case 0x02 when record.Length >= 3:
                membership.Index = (sbyte)record[2];
                log($"peer {Number}: the bot is member {LocalIndex}");
                Queue(3, [1, 3]);
                break;
            case 0x03 when LocalIndex is { } index:
                Queue(3, [1, 4, (byte)index]);
                break;
            case 0x04 when record.Length >= 3:
                RemoteIndex = (sbyte)record[2];
                if (!IsRepresentative) log($"peer {Number}: a guest, member {RemoteIndex}");
                break;
        }
    }

    private void Data(byte[] body)
    {
        PeerDataPackets++;
        var data = body.Length >= 12 ? body.AsSpan(12, Math.Min(BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(10)), body.Length - 12)).ToArray() : [];
        if (PeerDataPackets == 1) log($"peer {Number}: the game connection is open");
        PeerData?.Invoke(this, data);
    }

    public void Queue(byte kind, byte[] record)
    {
        var stream = outStreams[kind - 2];
        stream.Pending.Add((stream.NextSequence++, record));
        SendStream(stream, ackOnly: false);
    }

    private void SendStream(OutStream stream, bool ackOnly)
    {
        var ack = lastIn[stream.Kind - 2] ?? (ushort)(stream.NextSequence - 1 - stream.Pending.Count);
        var records = ackOnly && stream.Pending.Count == 0 ? [] : stream.Pending.ToArray();
        stream.LastSend = DateTime.UtcNow;
        if (records.Length > 0) stream.FirstSend ??= stream.LastSend;
        Send(PeerCodec.Stream(stream.Kind, SelfNonce, RemoteNonce, ack, records));
    }

    public void SendPeerData(ReadOnlySpan<byte> data) => Send(PeerCodec.PeerData(SelfNonce, RemoteNonce, data));

    public void Tick()
    {
        if (!Connected) return;
        var now = DateTime.UtcNow;
        if (!readySent) { readySent = true; Queue(2, [1]); }
        if (!indexRequested && IsRepresentative) { indexRequested = true; Queue(3, [1, 1]); }
        if (!IsRepresentative && RemoteIndex is null && now - lastAsk > TimeSpan.FromMilliseconds(500))
        {
            lastAsk = now;
            Queue(3, [1, 3]);
        }
        if (now - lastPing > TimeSpan.FromMilliseconds(500))
        {
            lastPing = now;
            Send(PeerCodec.Control(0x03, pingToken++, 1));
        }
        foreach (var stream in outStreams)
            if (stream.Pending.Count > 0 && now - stream.LastSend > TimeSpan.FromMilliseconds(300))
                SendStream(stream, ackOnly: false);
    }
}
