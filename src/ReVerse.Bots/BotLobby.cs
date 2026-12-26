using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ReVerse.Bots;

public sealed record BotLobbyOptions
{
    public required Uri Server { get; init; }
    public string ApiKey { get; init; } = "";

    public required string? Passcode { get; init; }

    public string? Identity { get; init; }

    public Action<int, string>? Log { get; init; }

}

public sealed class BotLobby(BotLobbyOptions options) : IAsyncDisposable
{
    private static readonly TimeSpan JoinTurn = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SeatRest = TimeSpan.FromSeconds(1);
    private long hostDelay = -1;
    private long seatLeft = -(long)SeatRest.TotalMilliseconds;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly LinkedList<TaskCompletionSource<Action>> queue = [];
    private bool joining;
    private readonly List<Bot> bots = [];
    private readonly string identity = options.Identity ?? OwnIdentity();

    internal BotLobbyOptions Options => options;
    internal bool Public => options.Passcode is null;

    public IReadOnlyList<Bot> Bots { get { lock (bots) return [.. bots]; } }

    public event Action<Bot>? Changed;

    public IReadOnlyList<Bot> Add(int count = 1, string? character = null, BotSkill skill = BotSkill.Normal)
    {
        if (character is not null) Survivor.ById(character);
        var added = new List<Bot>();
        lock (bots)
            while (added.Count < count && bots.Count < BotCatalog.MaxBots)
            {
                var number = Enumerable.Range(1, BotCatalog.MaxBots).First(n => bots.All(b => b.Number != n));
                var bot = new Bot(this, number, skill, Survivor.Pick(character));
                bots.Add(bot);
                added.Add(bot);
            }
        foreach (var bot in added) bot.Start();
        return added;
    }

    public async ValueTask DisposeAsync() => await Task.WhenAll(Bots.Select(b => b.LeaveAsync()));

    internal void Remove(Bot bot) { lock (bots) bots.Remove(bot); }

    internal void Raise(Bot bot)
    {
        try { Changed?.Invoke(bot); }
        catch (Exception error) { options.Log?.Invoke(bot.Number, "the app failed on a status change: " + error); }
    }

    internal TimeSpan? HostDelay
    {
        get => Interlocked.Read(ref hostDelay) is >= 0 and var ticks ? new(ticks) : null;
        set => Interlocked.Exchange(ref hostDelay, value?.Ticks ?? -1);
    }

    internal void SeatLeft() => Interlocked.Exchange(ref seatLeft, clock.ElapsedMilliseconds);

    internal async Task SeatFree(CancellationToken stop)
    {
        while (Interlocked.Read(ref seatLeft) + (long)SeatRest.TotalMilliseconds - clock.ElapsedMilliseconds is > 0 and var rest) await Task.Delay((int)rest, stop);
    }

    internal (string Name, string Secret) Account(int number, bool spare)
    {
        var account = spare ? $"{number}b" : $"{number}";
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..8].ToLowerInvariant();
        return ($"bot-{name}-{account}", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{identity}/{account}")))[..32]);
    }

    internal Task<Action> JoinTurnAsync(CancellationToken stop, bool first = false)
    {
        var turn = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (queue) if (first) queue.AddFirst(turn); else queue.AddLast(turn);
        var canceling = stop.Register(() => turn.TrySetCanceled(stop));
        turn.Task.ContinueWith(_ => canceling.Dispose(), TaskScheduler.Default);
        NextTurn(free: false);
        return turn.Task;
    }

    private void NextTurn(bool free)
    {
        lock (queue)
        {
            if (free) joining = false;
            while (!joining && queue.First is { } next)
            {
                queue.RemoveFirst();
                var given = 0;
                void Give() { if (Interlocked.Exchange(ref given, 1) == 0) NextTurn(free: true); }
                if (!next.Value.TrySetResult(Give)) continue;
                joining = true;
                _ = Task.Delay(JoinTurn, CancellationToken.None).ContinueWith(_ => Give(), TaskScheduler.Default);
            }
        }
    }

    private static string OwnIdentity()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReVerse", "bots", "identity.txt");
        try
        {
            if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } saved) return saved;
            var made = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, made);
            return made;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)); }
    }
}

public sealed class Bot
{
    private readonly BotLobby lobby;
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private volatile Survivor wanted;
    private Task run = Task.CompletedTask;
    private BotStatus status;

    internal Bot(BotLobby lobby, int number, BotSkill skill, Survivor who)
    {
        (this.lobby, Number, Skill, wanted) = (lobby, number, skill, who);
        status = new(BotState.Queued, who.Public, who.Public);
    }

    public int Number { get; }
    public BotSkill Skill { get; }
    public BotStatus Status { get { lock (gate) return status; } }

    public Task Finished => run;

    internal Survivor Wanted => wanted;

    public void SetCharacter(string? character)
    {
        var who = Survivor.Pick(character);
        lock (gate)
        {
            wanted = who;
            var next = status with { NextCharacter = who.Public, Character = status.InMatch ? status.Character : who.Public };
            if (next == status) return;
            status = next;
        }
        lobby.Raise(this);
    }

    public async Task LeaveAsync()
    {
        stop.Cancel();
        await run;
        lobby.Remove(this);
    }

    internal void Start()
    {
        var turn = lobby.JoinTurnAsync(stop.Token);
        run = Task.Run(() => Run(turn));
    }

    internal void Report(BotState state, Survivor? playing = null, BotProblem problem = BotProblem.None, string? detail = null)
    {
        lock (gate)
        {
            var next = new BotStatus(state, (playing ?? wanted).Public, wanted.Public, problem, detail);
            if (next == status) return;
            status = next;
        }
        lobby.Raise(this);
    }

    private async Task Run(Task<Action> turn)
    {
        void Log(string text) => lobby.Options.Log?.Invoke(Number, text);
        var (problem, detail) = (BotProblem.None, (string?)null);
        try
        {
            problem = lobby.Public ? await PlayPublic(turn, Log) : await Play(turn, Log);
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception error) { (problem, detail) = Explain(error); }
        finally { _ = turn.ContinueWith(t => t.Result(), TaskContinuationOptions.OnlyOnRanToCompletion); }
        if (detail is not null) Log($"{problem}: {detail}");
        Report(problem is BotProblem.None or BotProblem.HostLeft ? BotState.Left : BotState.Failed, null, problem, detail);
    }

    private static (BotProblem, string) Explain(Exception error) => error switch
    {
        BotException known => (known.Problem, known.Message),
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => (BotProblem.WrongApiKey, error.Message),
        HttpRequestException { StatusCode: not null and < HttpStatusCode.InternalServerError } => (BotProblem.Refused, error.Message),
        HttpRequestException or OperationCanceledException or System.Net.WebSockets.WebSocketException => (BotProblem.ServerUnreachable, error.Message),
        IOException or TimeoutException or Org.BouncyCastle.Tls.TlsException => (BotProblem.ConnectionLost, error.Message),
        _ => (BotProblem.Unexpected, error.ToString())
    };

    private BotMember Member(Action<string> log, bool spare, bool patient = false) => new(lobby, this, log, stop.Token, spare, patient);

    private async Task<BotProblem> PlayPublic(Task<Action> turn, Action<string> log)
    {
        (await turn)();
        Report(BotState.Joining);
        Stopwatch? outage = null;
        for (var missed = 0; ;)
        {
            using var member = Member(log, spare: false);
            member.Leading = true;
            try { await member.Search(() => Report(BotState.Searching)); }
            catch (Exception error) when (!stop.IsCancellationRequested && (BotMember.Outage(error) && (outage ??= Stopwatch.StartNew()).Elapsed < PublicOutageLimit
                || error is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Conflict }))
            {
                log("searching again: " + error.Message);
                await Task.Delay(3000, stop.Token);
                continue;
            }
            outage = null;
            Report(BotState.Loading);
            var (ended, detail) = (BotProblem.None, (string?)null);
            try { ended = await member.Stay(); }
            catch (Exception error) when (!stop.IsCancellationRequested) { (ended, detail) = Explain(error); }
            stop.Token.ThrowIfCancellationRequested();
            log($"out of the match ({ended}{(detail is null ? "" : ": " + detail)}), waiting for the next one");
            if (member.Playing.IsCompleted) missed = 0;
            else if (ended != BotProblem.HostLeft && ++missed == 5) throw new BotException(BotProblem.NotAccepted, $"Five matches did not take this bot: {ended} {detail}");
            await Task.Delay(1000, stop.Token);
        }
    }

    private static readonly TimeSpan PublicOutageLimit = TimeSpan.FromMinutes(5);

    private async Task<BotProblem> Play(Task<Action> turn, Action<string> log)
    {
        BotMember member;
        var done = await turn;
        try { member = await Join(Member(log, spare: false), log, waitForSeat: false); }
        finally { done(); }
        while (true)
        {
            await Task.WhenAny(member.Gone, member.Outdated);
            if (member.Gone.IsCompleted) { using (member) return await member.Gone; }
            try { member = await Rename(member, log); }
            catch (Exception)
            {
                if (!member.Gone.IsCompleted) member.Leave();
                await Task.WhenAny(member.Gone);
                if (stop.IsCancellationRequested) continue;
                _ = member.Gone.Exception;
                member.Dispose();
                throw;
            }
        }
    }

    private async Task<BotMember> Join(BotMember member, Action<string> log, bool waitForSeat)
    {
        Report(BotState.Joining);
        BotException? before = null;
        for (var attempt = 1; ; attempt++)
        {
            member.Leading = true;
            try
            {
                var waiting = Stopwatch.StartNew();
                Stopwatch? outage = null;
                while (true)
                {
                    try { await member.Enter(); break; }
                    catch (Exception error) when (waitForSeat && !stop.IsCancellationRequested && BotMember.Outage(error)
                        && (outage ??= Stopwatch.StartNew()).Elapsed < BotMember.OutageLimit)
                    {
                        log("asking for the seat again: " + error.Message);
                        await Task.Delay(1500, stop.Token);
                    }
                    catch (BotException error) when (waitForSeat && error.Problem == BotProblem.LobbyFull && waiting.Elapsed < TimeSpan.FromMinutes(20))
                    {
                        outage = null;
                        await Task.Delay(1500, stop.Token);
                    }
                }
            }
            catch (BotException error) when (before is not null && error.Problem == BotProblem.WrongPasscode)
            {
                member.Dispose();
                throw before;
            }
            catch { member.Dispose(); throw; }
            await Task.WhenAny(member.Stay(), member.Listed);
            if (attempt == 3 || stop.IsCancellationRequested || !NeverIn(member)) return member;
            log("not registered by the host, joining again");
            before = member.Gone.IsFaulted && Explain(member.Gone.Exception!.InnerException!) is var (problem, detail) && problem == BotProblem.ConnectionLost
                || member.Gone is { IsCompletedSuccessfully: true, Result: BotProblem.ConnectionLost }
                ? new(BotProblem.ConnectionLost, "The connection failed, and now the lobby is gone.") : new(BotProblem.HostLeft, "The host closed the lobby.");
            member.Dispose();
            member = Member(log, member.Spare, patient: true);
        }
    }

    private static bool NeverIn(BotMember member) => member.Gone.IsCompleted && !member.Listed.IsCompleted
        && (member.Gone.IsCompletedSuccessfully ? member.Gone.Result : member.Gone.Exception?.InnerException is { } error ? Explain(error).Item1 : BotProblem.None)
            is BotProblem.NotAccepted or BotProblem.ConnectionLost;

    private async Task<BotMember> Rename(BotMember old, Action<string> log)
    {
        var since = Stopwatch.StartNew();
        var turn = lobby.JoinTurnAsync(stop.Token, first: true);
        await Task.WhenAny(turn, old.Gone);
        if (!turn.IsCompleted)
        {
            _ = turn.ContinueWith(t => t.Result(), TaskContinuationOptions.OnlyOnRanToCompletion);
            return old;
        }
        var done = await turn;
        try
        {
            old.Watch();
            var who = wanted;
            foreach (var patient in (bool[])[false, true])
            {
                var next = Member(log, !old.Spare, patient);
                try
                {
                    await next.Enter();
                }
                catch (BotException error) when (error.Problem == BotProblem.LobbyFull)
                {
                    return await Swap(old, next, log);
                }
                catch (Exception error)
                {
                    next.Dispose();
                    if (stop.IsCancellationRequested) throw;
                    log("the new name has to wait: " + error.Message);
                    break;
                }
                await Task.WhenAny(next.Stay(), next.Listed, old.Gone, old.Playing);
                if (next.Listed.IsCompleted && !next.Gone.IsCompleted && !old.Gone.IsCompleted && !old.Playing.IsCompleted)
                {
                    (old.Leading, next.Leading) = (false, true);
                    await End(old);
                    log($"changed the name in {since.Elapsed.TotalSeconds:0.0} s without leaving");
                    return next;
                }
                var failed = next.Gone.IsCompleted && !old.Gone.IsCompleted && !old.Playing.IsCompleted;
                await End(next);
                if (!failed) { old.Watch(); return old; }
                log("the host did not list the new name");
            }
            old.Watch(settleFor: who);
            return old;
        }
        finally { done(); }
    }

    private async Task<BotMember> Swap(BotMember old, BotMember next, Action<string> log)
    {
        if (!await old.LobbyOpen() || old.Playing.IsCompleted || old.Gone.IsCompleted)
        {
            next.Dispose();
            await Task.WhenAny(old.Gone, Task.Delay(1500, stop.Token));
            old.Watch();
            return old;
        }
        log("the lobby is full: leaving to come back under the new name");
        old.Leading = false;
        old.Leave();
        try { if (await old.Gone != BotProblem.None) { next.Dispose(); return old; } }
        catch { next.Dispose(); return old; }
        old.Dispose();
        var away = Stopwatch.StartNew();
        try
        {
            next = await Join(next, log, waitForSeat: true);
            if (next.Listed.IsCompleted) log($"changed the name, {away.Elapsed.TotalSeconds:0.0} s away");
            return next;
        }
        catch (BotException error) when (error.Problem == BotProblem.WrongPasscode) { throw new BotException(BotProblem.HostLeft, "The host closed the lobby."); }
    }

    private static async Task End(BotMember member)
    {
        member.Leave();
        await Task.WhenAny(member.Gone);
        _ = member.Gone.Exception;
        member.Dispose();
    }
}

internal sealed class BotException(BotProblem problem, string message) : Exception(message)
{
    public BotProblem Problem { get; } = problem;
}
