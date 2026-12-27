using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace ReVerse.Bots;

internal sealed class BotMember(BotLobby lobby, Bot bot, Action<string> log, CancellationToken cancel, bool spare, bool patient = false) : IDisposable
{
    private static readonly TimeSpan HostWait = TimeSpan.FromMinutes(15);

    private readonly BackendClient backend = new(lobby.Options.Server, lobby.Options.ApiKey, log);
    private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
    private readonly TaskCompletionSource listed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile TaskCompletionSource outdated = new(TaskCreationOptions.RunContinuationsAsynchronously),
        playing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile Survivor? shown, settled;
    private volatile bool leading;
    private readonly uint selfNonce = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4)) | 1;
    private readonly Stopwatch joined = new();
    private bool signedIn;

    public bool Spare => spare;
    public Task Listed => listed.Task;
    public Task Playing => playing.Task;
    public Task Outdated => outdated.Task;
    public Task<BotProblem> Gone { get; private set; } = Task.FromResult(BotProblem.None);
    public bool Leading { get => leading; set => leading = value; }

    public void Leave() => stop.Cancel();

    public void Watch(Survivor? settleFor = null)
    {
        settled = settleFor;
        playing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        outdated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static string LobbyCode(string shown) => shown.Trim().Normalize(NormalizationForm.FormKC) is var code && code.Length == 5 && char.IsLetter(code[4]) ? code[..4] : code;

    public async Task Enter()
    {
        await SignIn();
        if (!backend.ImmediateRejoin) await lobby.SeatFree(stop.Token);
        await backend.JoinByKeyword(LobbyCode(lobby.Options.Passcode!), selfNonce, stop.Token);
        joined.Restart();
        log($"joined lobby {backend.SessionId[..8]}... as {backend.Nickname}");
    }

    public async Task Search(Action waiting)
    {
        await SignIn();
        if (!backend.PublicBots) throw new BotException(BotProblem.NoPublicBots, "This server cannot put bots into public matches. It needs a newer version.");
        var ticket = await backend.Search(GameSession.Rating, bot: true, stop.Token);
        waiting();
        while (true)
        {
            var note = await backend.WaitNotification("matchmaking:offers:created", TimeSpan.FromSeconds(1));
            if (stop.IsCancellationRequested && note is null) await backend.CancelSearch(ticket);
            stop.Token.ThrowIfCancellationRequested();
            if (Find(note, "gameSessionId") is { } location)
            {
                await backend.JoinOffered(location["gameSessionId"]!.GetValue<string>(), selfNonce, stop.Token);
                joined.Restart();
                log($"joined public match {backend.SessionId[..8]}... as {backend.Nickname}");
                return;
            }
            if (!backend.Online) throw new BotException(BotProblem.ServerUnreachable, "The connection for notifications broke.");
        }
    }

    private async Task SignIn()
    {
        var (name, secret) = lobby.Account(bot.Number, spare);
        if (!signedIn)
        {
            try
            {
                await backend.SignIn(name, secret, stop.Token);
                await backend.Connect(stop.Token);
                signedIn = true;
            }
            catch (HttpRequestException error)
            {
                throw new BotException(error.StatusCode switch
                {
                    null => BotProblem.ServerUnreachable, HttpStatusCode.Unauthorized => BotProblem.WrongApiKey,
                    >= HttpStatusCode.InternalServerError => BotProblem.ServerUnreachable, _ => BotProblem.Refused
                }, error.Message);
            }
            catch (Exception error) when (error is OperationCanceledException or System.Net.WebSockets.WebSocketException)
            {
                throw new BotException(BotProblem.ServerUnreachable, error.Message);
            }
        }
    }

    public async Task<bool> LobbyOpen()
    {
        try { return (await backend.ReadSession(stop.Token))["joinDisabled"]?.GetValue<bool>() is false; }
        catch (Exception error) { log("the state of the lobby is not known: " + error.Message); return false; }
    }

    public Task<BotProblem> Stay() => Gone = Task.Run(Run);

    private async Task<BotProblem> Run()
    {
        try
        {
            var descriptor = await WaitSignaling();
            if (descriptor is null) return stop.IsCancellationRequested ? BotProblem.None : BotProblem.HostNotReady;
            var wait = patient ? 1500 : lobby.HostDelay is { } delay ? Math.Clamp(200 + 2 * delay.TotalMilliseconds, 250, 1500) : 700;
            return await Task.Factory.StartNew(() => Play(descriptor, backend.AccountId, wait), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        finally
        {
            await backend.Leave();
            lobby.SeatLeft();
        }
    }

    public void Dispose()
    {
        backend.Dispose();
        stop.Dispose();
    }

    private async Task<JsonObject?> WaitSignaling()
    {
        log("waiting for the host...");
        var deadline = DateTime.UtcNow + HostWait;
        Stopwatch? outage = null;
        while (DateTime.UtcNow < deadline && !stop.IsCancellationRequested)
        {
            JsonObject? descriptor;
            try
            {
                var note = await backend.WaitNotification("signaling:created", TimeSpan.FromSeconds(2));
                descriptor = Find(note, "endpoints") ?? await backend.Signaling(stop.Token);
                outage = null;
            }
            catch (Exception error) when (!stop.IsCancellationRequested && Outage(error) && (outage ??= Stopwatch.StartNew()).Elapsed < OutageLimit)
            {
                log("asking again: " + error.Message);
                await Task.Delay(1000);
                continue;
            }
            catch (Exception) when (stop.IsCancellationRequested) { break; }
            if (descriptor?["endpoints"] is JsonArray { Count: > 0 })
            {
                backend.IgnoreNotifications();
                return descriptor;
            }
        }
        return null;
    }

    public static readonly TimeSpan OutageLimit = TimeSpan.FromSeconds(30);

    public static bool Outage(Exception error) => error is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError }
        or OperationCanceledException or BotException { Problem: BotProblem.ServerUnreachable };

    private static JsonObject? Find(JsonNode? node, string key) => node switch
    {
        JsonObject o when o.ContainsKey(key) => o,
        JsonObject o => o.Select(p => Find(p.Value, key)).FirstOrDefault(r => r is not null),
        JsonArray a => a.Select(i => Find(i, key)).FirstOrDefault(r => r is not null),
        _ => null
    };

    private BotProblem Play(JsonObject descriptor, string accountId, double registerAfter)
    {
        using var signaling = new SignalingClient(descriptor, log);
        var registration = signaling.Establish(descriptor["secret"]!.GetValue<string>(), stop.Token, () => joined.ElapsedMilliseconds < registerAfter);
        log($"all {registration.Roster.Count} members registered; waiting for the host...");

        var links = new Dictionary<ushort, PeerLink>();
        var membership = new Membership();
        var guests = new Dictionary<ushort, GameChannel>();
        var departed = new HashSet<uint>();
        PeerLink Link(ushort number, uint remoteNonce)
        {
            if (links.TryGetValue(number, out var link)) return link;
            link = new PeerLink(number, selfNonce, remoteNonce, PeerLink.DefaultProtocolByte, true, log, membership,
                primary => signaling.Forward(number, selfNonce, remoteNonce, primary))
            { IsRepresentative = number == registration.Representative };
            links[number] = link;
            if (!link.IsRepresentative)
            {
                var guest = GameChannel.ForGuest(data => link.SendPeerData(data));
                link.PeerData += (_, data) =>
                {
                    try { guest.Receive(data); }
                    catch (Exception error) { Mistake($"a message from member {number}", error); }
                };
                guests[number] = guest;
            }
            log($"peer {number}: link opened ({(link.IsRepresentative ? "the host" : "a guest")})");
            return link;
        }

        var maps = NavMap.LoadAll(Path.Combine(AppContext.BaseDirectory, "maps"));
        log($"maps known: {string.Join(", ", maps.Select(m => m.Name))}");
        var mistakes = 0;
        GameSession? game = null;
        Brain? brain = null;
        var clock = Stopwatch.StartNew();
        void Turn(PeerLink link)
        {
            if (game is null && link is { IsRepresentative: true, LocalIndex: { } own, RemoteReady: true })
            {
                var who = bot.Wanted;
                shown = who;
                var title = $"{who.Name} bot {bot.Number}";
                log($"entering the match as member {own}, playing {who.Name} as \"{title}\"");
                game = new GameSession(selfNonce, link.RemoteNonce, (byte)own, title, accountId, data => link.SendPeerData(data), log, who, lobby.Public);
                if (bot.Skill == BotSkill.Expert) FineTimer.Start();
                brain = new Brain(game, maps, (int)bot.Skill, Environment.TickCount ^ own, log);
                link.PeerData += (_, data) =>
                {
                    try { game.Receive(data, clock.ElapsedMilliseconds); }
                    catch (Exception error) { Mistake("a message from the host", error); }
                };
                game.Start(clock.ElapsedMilliseconds);
            }
            if (game is null || !link.IsRepresentative) return;
            game.Next = bot.Wanted;
            UserCommand? command = null;
            try { command = brain!.Think(clock.ElapsedMilliseconds); }
            catch (Exception error) { Mistake("deciding what to do", error); }
            try { game.Tick(clock.ElapsedMilliseconds, command); }
            catch (Exception error) { Mistake("answering the host", error); }
        }

        void Mistake(string what, Exception error)
        {
            if (++mistakes <= 5) log($"mistake while {what}: {error.GetType().Name}: {error.Message}");
        }

        var slow = patient || lobby.Public;
        Stopwatch? ended = null;
        long enteredAt = 0, metAt = 0;
        bool hostGone = false, hostMet = false;
        signaling.MemberLeft += number =>
        {
            hostGone |= number == registration.Representative;
            if (links.Remove(number, out var link)) departed.Add(link.RemoteNonce);
            guests.Remove(number);
            lobby.SeatLeft();
        };
        while (!stop.IsCancellationRequested)
        {
            if (!signaling.Poll(brain is not null && bot.Skill == BotSkill.Expert ? brain.Rest(clock.ElapsedMilliseconds) : 8))
            {
                log(game is { Ended: true } ? "match over, connection closed" : "the server closed the connection");
                return game is { Ended: true } ? BotProblem.HostLeft : BotProblem.ConnectionLost;
            }
            signaling.Dispatch((sender, nested) =>
            {
                if (!departed.Contains(nested.SenderNonce)) Link(sender, nested.SenderNonce).Receive(nested.Primary.Span);
            });
            if (hostGone)
            {
                log("the host left; match over");
                return BotProblem.HostLeft;
            }
            if (!hostMet && links.ContainsKey(registration.Representative)) (hostMet, metAt) = (true, clock.ElapsedMilliseconds);
            if (!hostMet && clock.ElapsedMilliseconds > (slow ? 10000 : 4000)) return BotProblem.NotAccepted;
            if (hostMet && game is null && clock.ElapsedMilliseconds - metAt > (slow ? 25000 : 15000)) return BotProblem.NotAccepted;
            foreach (var link in links.Values) { link.Tick(); Turn(link); }
            foreach (var guest in guests.Values) guest.Flush(clock.ElapsedMilliseconds);
            if (game is { Registered: true })
            {
                if (!listed.Task.IsCompleted && links.GetValueOrDefault(registration.Representative)?.RoundTrip is { } roundTrip) lobby.HostDelay = roundTrip;
                listed.TrySetResult();
                if (game.Started)
                {
                    playing.TrySetResult();
                    if (leading) bot.Report(game.Fighting || game.Results ? BotState.Match : BotState.Loading, game.Who);
                }
                else if (leading) bot.Report(lobby.Public ? BotState.Loading : BotState.Lobby);
                if (game.InLobby && bot.Wanted is var wanted && wanted != shown && wanted != settled) outdated.TrySetResult();
            }
            if (game is not null && enteredAt == 0) enteredAt = clock.ElapsedMilliseconds;
            if (game is { Registered: false, Started: false } && clock.ElapsedMilliseconds - enteredAt > (lobby.Public ? 20000 : 8000)) return BotProblem.NotAccepted;
            if (game is { Ended: true }) ended ??= Stopwatch.StartNew();
            if (game is { Ended: true } && (game.Channel.Unacknowledged == 0 || ended!.Elapsed > TimeSpan.FromSeconds(3)))
            {
                log("match over, leaving");
                return BotProblem.HostLeft;
            }
        }
        return BotProblem.None;
    }
}
