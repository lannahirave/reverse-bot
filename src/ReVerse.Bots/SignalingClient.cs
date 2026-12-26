using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace ReVerse.Bots;

internal sealed class SignalingClient : IDisposable
{
    private const byte ReliableDescriptor = 0x1c;
    private const byte PeerDescriptor = 0x32;

    private readonly UdpTransport udp;
    private readonly DtlsTransport transport;
    private readonly Action<string> log;
    private readonly string clientId = Guid.NewGuid().ToString("N")[..8];
    private readonly string serverId = Guid.NewGuid().ToString("N")[..8];
    private readonly HashSet<ulong> seen = [];
    private ulong newest;
    private const int SeenWindow = 4096;
    private const int AskAfter = 5000, GiveUpAfter = 15000;
    private long heardAt = Environment.TickCount64, askedAt;
    private bool started;
    private readonly Dictionary<int, ulong> sendOffsets = [];
    private readonly Dictionary<int, Reassembly> receive = [];
    private readonly Dictionary<ulong, (byte[] Packet, DateTime Sent)> unacked = [];
    private ulong sequence = 1;
    private readonly byte[] buffer;

    public event Action<WireContent>? ControlReceived;
    public event Action<WireApplication>? ApplicationReceived;

    private sealed class Reassembly
    {
        public ulong Consumed;
        public readonly SortedDictionary<ulong, (byte[] Data, bool Final)> Parts = [];
    }

    public SignalingClient(JsonObject descriptor, Action<string> log)
    {
        this.log = log;
        var endpoint = descriptor["endpoints"]![0]!.AsObject();
        var server = endpoint["server"]!.AsObject();
        var host = server["host"]!.GetValue<string>();
        var port = server["port"]!.GetValue<int>();
        var address = IPAddress.TryParse(host, out var parsed) ? parsed
            : Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);
        var identity = Encoding.ASCII.GetBytes(endpoint["identityHint"]!.GetValue<string>());
        var psk = Convert.FromHexString(endpoint["psk"]!.GetValue<string>());
        udp = new UdpTransport(new IPEndPoint(address, port));
        try { transport = new DtlsClientProtocol().Connect(new PskClient(identity, psk), udp); }
        catch { udp.Dispose(); throw; }
        buffer = new byte[transport.GetReceiveLimit()];
    }

    private byte[] SendPacket(IReadOnlyList<WireContent> contents)
    {
        var packet = new WirePacket(0x80, clientId, serverId, sequence++, contents).Encode();
        transport.Send(packet, 0, packet.Length);
        return packet;
    }

    public void SendControl(WireContent content)
    {
        var seq = sequence;
        var packet = SendPacket([content]);
        unacked[seq] = (packet, DateTime.UtcNow);
    }

    public void SendApplication(byte family, byte operation, byte qualifier, byte[] body, bool reliable)
    {
        var descriptor = reliable ? ReliableDescriptor : PeerDescriptor;
        var bytes = new WireApplication(family, operation, qualifier, 0, 0, body).Encode();
        var channel = descriptor >> 4;
        var offset = sendOffsets.GetValueOrDefault(channel);
        const int chunk = 1000;
        for (var position = 0; position < bytes.Length; position += chunk)
        {
            var length = Math.Min(chunk, bytes.Length - position);
            var seq = sequence;
            var packet = SendPacket([new WireFragment(position + length == bytes.Length ? (byte)0x0f : (byte)0x0d,
                descriptor, offset + (ulong)position, bytes.AsMemory(position, length))]);
            if (reliable) unacked[seq] = (packet, DateTime.UtcNow);
        }
        sendOffsets[channel] = offset + (ulong)bytes.Length;
    }

    public bool Poll(int waitMillis)
    {
        int length;
        try { length = transport.Receive(buffer, 0, buffer.Length, waitMillis); }
        catch (TlsFatalAlert alert) { log("the server closed the connection: " + alert.Message); return false; }
        catch (IOException error) { log("the connection to the server failed: " + error.Message); return false; }
        Retransmit();
        if (length < 0) return !Silent();
        (heardAt, askedAt) = (Environment.TickCount64, 0);
        WirePacket packet;
        try { packet = WirePacket.Parse(buffer.AsMemory(0, length)); }
        catch (WireFormatException) { return true; }
        foreach (var ack in packet.Contents.OfType<WireAcknowledgment>())
            foreach (var range in ack.Ranges)
                foreach (var key in unacked.Keys.Where(k => k >= range.Low && k <= range.High).ToArray())
                    unacked.Remove(key);
        if (packet.Contents.Any(c => c is WireControl or WireSettings or WireFragment { IsReliable: true }))
            SendPacket([new WireAcknowledgment([new(packet.Sequence, packet.Sequence)])]);
        if (!IsNew(packet.Sequence)) return true;
        foreach (var item in packet.Contents)
        {
            switch (item)
            {
                case WireControl or WireSettings:
                    ControlReceived?.Invoke(item);
                    break;
                case WireFragment fragment:
                    Accept(fragment);
                    break;
            }
        }
        return true;
    }

    private bool Silent()
    {
        var now = Environment.TickCount64;
        if (!started || now - heardAt < AskAfter) return false;
        if (askedAt == 0) { askedAt = now; SendControl(new WireControl(3, [])); return false; }
        if (now - askedAt < GiveUpAfter) return false;
        log($"the server has not answered for {(now - heardAt) / 1000} s");
        return true;
    }

    private bool IsNew(ulong number)
    {
        if (number + SeenWindow <= newest || !seen.Add(number)) return false;
        newest = Math.Max(newest, number);
        if (seen.Count > 2 * SeenWindow) seen.RemoveWhere(n => n + SeenWindow <= newest);
        return true;
    }

    private void Accept(WireFragment fragment)
    {
        if (!fragment.HasOffset)
        {
            if (fragment.IsFinal) Emit(fragment.Data, fragment.Descriptor);
            return;
        }
        var state = receive.TryGetValue(fragment.Channel, out var existing) ? existing : receive[fragment.Channel] = new();
        if (!fragment.IsReliable)
        {
            if (fragment.IsFinal && fragment.Offset >= state.Consumed)
            {
                state.Consumed = fragment.Offset + (ulong)fragment.Data.Length;
                Emit(fragment.Data, fragment.Descriptor);
            }
            return;
        }
        if (fragment.Offset < state.Consumed) return;
        state.Parts[fragment.Offset] = (fragment.Data.ToArray(), fragment.IsFinal);
        while (true)
        {
            var assembled = new List<byte>();
            var cursor = state.Consumed;
            var complete = false;
            while (state.Parts.TryGetValue(cursor, out var part))
            {
                assembled.AddRange(part.Data);
                cursor += (ulong)part.Data.Length;
                if (part.Final) { complete = true; break; }
            }
            if (!complete) return;
            for (var key = state.Consumed; key < cursor;)
            {
                var part = state.Parts[key];
                state.Parts.Remove(key);
                key += (ulong)part.Data.Length;
            }
            state.Consumed = cursor;
            Emit(assembled.ToArray(), fragment.Descriptor);
        }
    }

    private void Emit(ReadOnlyMemory<byte> data, byte descriptor)
    {
        IReadOnlyList<WireApplication> applications;
        try { applications = WireApplication.ParseMany(data); }
        catch (WireFormatException) { return; }
        foreach (var application in applications) ApplicationReceived?.Invoke(application with { Descriptor = descriptor });
    }

    private void Retransmit()
    {
        var now = DateTime.UtcNow;
        foreach (var (key, value) in unacked.ToArray())
            if (now - value.Sent > TimeSpan.FromMilliseconds(400))
            {
                transport.Send(value.Packet, 0, value.Packet.Length);
                unacked[key] = (value.Packet, now);
            }
    }

    public readonly Queue<WireContent> Controls = new();
    public readonly Queue<WireApplication> Applications = new();

    public sealed record Registration(string Session, ushort SelfNumber, ushort Representative,
        IReadOnlyList<(string Account, ushort Number)> Roster);

    private WireContent NextControl()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (Controls.Count == 0)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("connection startup reply missing");
            if (!Poll(100)) throw new IOException("the server closed the connection during startup");
        }
        return Controls.Dequeue();
    }

    public WireApplication NextApplication(byte family, byte operation, byte qualifier, TimeSpan timeout, CancellationToken stop)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            while (Applications.Count > 0)
            {
                var next = Applications.Dequeue();
                if (next.Family == family && next.Operation == operation && next.Qualifier == qualifier) return next;
            }
            if (timer.Elapsed > timeout || stop.IsCancellationRequested)
                throw new TimeoutException($"no {family:x2}/{operation:x2}/{qualifier:x2} from the server");
            if (!Poll(100)) throw new IOException("the server closed the connection");
        }
    }

    private static void Expect(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("unexpected connection startup reply: " + what);
    }

    public Registration Establish(string secret, CancellationToken stop, Func<bool>? hold = null)
    {
        ControlReceived += Controls.Enqueue;
        ApplicationReceived += Applications.Enqueue;
        SendControl(new WireControl(3, []));
        Expect(NextControl() is WireControl { Type: 4 }, "probe reply");
        SendControl(new WireSettings([new(0, 5000), new(1, 3), new(2, 25)]));
        Expect(NextControl() is WireSettings, "settings reply");
        SendControl(new WireControl(0x12, [1, 1]));
        Expect(NextControl() is WireControl { Type: 0x13 } r19 && r19.Values[0] == 1, "reply 19");
        SendControl(new WireControl(0x14, [1]));
        Expect(NextControl() is WireControl { Type: 0x15 } r21 && r21.Values[0] == 1, "reply 21");
        Expect(NextControl() is WireControl { Type: 5 }, "startup gate");
        ControlReceived -= Controls.Enqueue;
        started = true;
        log("connected to the server");
        while (hold?.Invoke() is true && !stop.IsCancellationRequested && Poll(8)) { }

        var register = new WireWriter();
        register.WriteBytes16(Encoding.ASCII.GetBytes(secret));
        SendApplication(1, 1, 1, register.ToArray(), reliable: true);
        var reply = new WireReader(NextApplication(1, 1, 2, TimeSpan.FromSeconds(10), stop).Body);
        reply.ReadUInt16();
        var session = Encoding.ASCII.GetString(reply.ReadBytes16().Span);
        var selfNumber = reply.ReadUInt16();
        var representative = reply.ReadUInt16();
        log($"registered as member {selfNumber}, the host is member {representative}");

        log("waiting for every member to register...");
        var roster = Roster(NextApplication(3, 7, 0x10, TimeSpan.FromMinutes(5), stop));
        return new(session, selfNumber, representative, roster);
    }

    private static List<(string Account, ushort Number)> Roster(WireApplication message)
    {
        var readiness = new WireReader(message.Body);
        readiness.ReadBytes16();
        readiness.ReadByte();
        var count = readiness.ReadUInt16();
        var roster = new List<(string Account, ushort Number)>();
        for (var i = 0; i < count; i++)
        {
            var account = Encoding.ASCII.GetString(readiness.ReadBytes16().Span);
            var number = readiness.ReadUInt16();
            readiness.ReadByte();
            roster.Add((account, number));
        }
        return roster;
    }

    public void Forward(ushort destination, uint senderNonce, uint destinationNonce, byte[] primary)
    {
        var nested = new WireNestedPayload(senderNonce, destinationNonce, primary, null, ReadOnlyMemory<byte>.Empty).Encode();
        SendApplication(4, 1, 0x10, new WireOutboundPayload([destination], 2, nested).Encode(), reliable: false);
    }

    public event Action<ushort>? MemberLeft;

    public event Action<IReadOnlyList<(string Account, ushort Number)>>? MembersChanged;

    public void Dispatch(Action<ushort, WireNestedPayload> peer)
    {
        while (Applications.Count > 0)
        {
            var application = Applications.Dequeue();
            if (application is not { Family: 4, Operation: 1, Qualifier: 0x10 })
            {
                if (application is { Family: 3, Operation: 2, Qualifier: 0x10 })
                {
                    var notice = new WireReader(application.Body);
                    notice.ReadBytes16();
                    MemberLeft?.Invoke(notice.ReadUInt16());
                }
                if (application is { Family: 3, Operation: 7, Qualifier: 0x10 }) MembersChanged?.Invoke(Roster(application));
                continue;
            }
            try
            {
                var inbound = WireInboundPayload.Parse(application.Body);
                if (inbound.BlockTag != 2) continue;
                peer(inbound.Sender, WireNestedPayload.Parse(inbound.Payload));
            }
            catch (WireFormatException) { }
        }
    }

    public void Dispose()
    {
        try { transport.Close(); }
        catch (IOException) { }
        finally { udp.Dispose(); }
    }
}

internal sealed class PskClient(byte[] identity, byte[] key) : PskTlsClient(new BcTlsCrypto(), identity, key)
{
    protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();
    protected override int[] GetSupportedCipherSuites() => [CipherSuite.TLS_PSK_WITH_AES_128_GCM_SHA256];
    public override int GetHandshakeTimeoutMillis() => 5000;
}

internal sealed class UdpTransport : DatagramTransport, IDisposable
{
    private readonly Socket socket;

    public UdpTransport(IPEndPoint endpoint)
    {
        socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        socket.Connect(endpoint);
    }

    public int GetReceiveLimit() => 2048;
    public int GetSendLimit() => 2048;

    public int Receive(byte[] buf, int off, int len, int waitMillis)
    {
        try
        {
            if (!socket.Poll(Math.Max(1, waitMillis) * 1000, SelectMode.SelectRead)) return -1;
            return socket.Receive(buf, off, len, SocketFlags.None);
        }
        catch (SocketException error) when (Passing(error)) { return -1; }
        catch (SocketException error) { throw new IOException("UDP receive failed: " + error.SocketErrorCode); }
    }

    private static bool Passing(SocketException error) => error.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset
        or SocketError.IOPending or SocketError.WouldBlock or SocketError.Interrupted or SocketError.MessageSize or SocketError.NoBufferSpaceAvailable;

    public int Receive(Span<byte> buf, int waitMillis)
    {
        var temp = new byte[buf.Length];
        var length = Receive(temp, 0, temp.Length, waitMillis);
        if (length > 0) temp.AsSpan(0, length).CopyTo(buf);
        return length;
    }

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buf)
    {
        try { socket.Send(buf, SocketFlags.None); }
        catch (SocketException error) when (Passing(error)) { }
        catch (SocketException error) { throw new IOException("UDP send failed: " + error.SocketErrorCode); }
    }
    public void Close() => socket.Dispose();
    public void Dispose() => socket.Dispose();
}
