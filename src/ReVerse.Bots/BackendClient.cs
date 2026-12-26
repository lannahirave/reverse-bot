using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReVerse.Bots;

internal sealed class BackendClient(Uri server, string apiKey, Action<string> log) : IDisposable
{
    private const string ApiKeyHeader = "x-api-key";
    private readonly HttpClient http = new() { BaseAddress = server, Timeout = TimeSpan.FromSeconds(20) };
    private ClientWebSocket? socket;
    private readonly Queue<JsonObject> notifications = new();
    private readonly SemaphoreSlim arrived = new(0);
    private CancellationTokenSource? pump;
    private bool ignoring;
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(4);

    public string AccountId { get; private set; } = "";
    public string Nickname { get; private set; } = "";
    public string SessionToken { get; private set; } = "";
    public string GameKey { get; private set; } = "";
    public string SessionId { get; private set; } = "";
    public bool ImmediateRejoin { get; private set; }
    public bool PublicBots { get; private set; }
    public bool Online => pump is not null && !pumping.IsCompleted;
    private Task pumping = Task.CompletedTask;

    private async Task<JsonNode?> Send(HttpMethod method, string path, object? body = null,
        IDictionary<string, string>? headers = null, int expected = 200, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(method, path);
        if (apiKey.Length != 0) request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey);
        if (SessionToken.Length != 0) request.Headers.TryAddWithoutValidation("X-Relay-Session-Token", SessionToken);
        foreach (var (key, value) in headers ?? new Dictionary<string, string>())
            if (key == "Authorization") request.Headers.Authorization = AuthenticationHeaderValue.Parse(value);
            else request.Headers.TryAddWithoutValidation(key, value);
        if (body is not null)
            request.Content = new StringContent(body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body),
                Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        if ((int)response.StatusCode != expected)
            throw new HttpRequestException($"{method} {path} returned {(int)response.StatusCode}: {text}", null, response.StatusCode);
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    private static bool Plain(string text) => text.All(c => c is >= ' ' and <= '~');

    public async Task SignIn(string username, string secret, CancellationToken cancel = default)
    {
        if (!Plain(apiKey)) throw new BotException(BotProblem.WrongApiKey, "The API key has a character no key has.");
        var login = (await Send(HttpMethod.Post, "/relay/account/login", new { username, secretKey = secret }, cancel: cancel))!.AsObject();
        SessionToken = login["sessionToken"]!.GetValue<string>();
        AccountId = login["accountId"]!.GetValue<string>();
        ImmediateRejoin = login["immediateRejoin"]?.GetValue<bool>() is true;
        PublicBots = login["publicBots"]?.GetValue<bool>() is true;
        Nickname = login["nickname"]?.GetValue<string>() ?? username;
        var token = (await Send(HttpMethod.Post, "/v1/steam-steam/sign/RVS-B-WW", cancel: cancel))!["rebe_token"]!.GetValue<string>();
        GameKey = (await Send(HttpMethod.Post, "/v1/open/reverse", headers: new Dictionary<string, string>
            { ["Authorization"] = "Bearer " + token }, cancel: cancel))!["session_key"]!.GetValue<string>();
    }

    public async Task Connect(CancellationToken cancel = default)
    {
        socket?.Dispose();
        socket = new ClientWebSocket();
        if (apiKey.Length != 0) socket.Options.SetRequestHeader(ApiKeyHeader, apiKey);
        socket.Options.SetRequestHeader("X-Relay-Session-Token", SessionToken);
        var ws = new UriBuilder(server) { Scheme = server.Scheme == "https" ? "wss" : "ws", Path = "/" }.Uri;
        await socket.ConnectAsync(ws, cancel);
        var command = JsonSerializer.Serialize(new { command = "session_assign", args = new { sessionKey = GameKey } });
        await socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, cancel);
        pump = new CancellationTokenSource();
        pumping = Task.Run(() => Pump(pump.Token));
    }

    private async Task Pump(CancellationToken cancel)
    {
        var buffer = new byte[1 << 16];
        try
        {
            while (!cancel.IsCancellationRequested && socket!.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, cancel);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);
                var node = JsonNode.Parse(message.ToArray())?.AsObject();
                if (node is null) continue;
                lock (notifications)
                {
                    if (ignoring) continue;
                    notifications.Enqueue(node);
                }
                arrived.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException error) { log("notification socket closed: " + error.Message); }
    }

    public void IgnoreNotifications()
    {
        lock (notifications) { ignoring = true; notifications.Clear(); }
    }

    public async Task<JsonObject?> WaitNotification(string suffix, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            lock (notifications)
                foreach (var item in notifications)
                    if (item["dataType"]?.GetValue<string>()?.EndsWith(suffix, StringComparison.Ordinal) == true)
                    {
                        var rest = notifications.Where(n => !ReferenceEquals(n, item)).ToList();
                        notifications.Clear();
                        foreach (var r in rest) notifications.Enqueue(r);
                        return item;
                    }
            await arrived.WaitAsync(TimeSpan.FromMilliseconds(250));
        }
        return null;
    }

    private Dictionary<string, string> SessionHeaders(params (string Key, string Value)[] extra)
    {
        var headers = new Dictionary<string, string> { ["X-Auth-Session-Key"] = GameKey };
        if (SessionId.Length != 0) headers["X-Be-Session-Id"] = SessionId;
        foreach (var (key, value) in extra) headers[key] = value;
        return headers;
    }

    public async Task<JsonObject> JoinByKeyword(string keyword, uint nonce, CancellationToken cancel = default)
    {
        if (!Plain(keyword)) throw new BotException(BotProblem.WrongPasscode, $"\"{keyword}\" has a character no passcode has.");
        JsonObject reply;
        try { reply = await Join("X-Be-Session-Keyword", keyword, nonce, cancel); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            throw new BotException(BotProblem.WrongPasscode, $"No lobby has the passcode \"{keyword}\". Type the code the game shows now.");
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new BotException(BotProblem.ConnectionLost, "The server does not know the bot any more.");
        }
        catch (HttpRequestException error) when (error.StatusCode is not null)
        {
            throw new BotException(error.StatusCode == HttpStatusCode.Conflict && error.Message.Contains("full") ? BotProblem.LobbyFull
                    : (int)error.StatusCode >= 500 ? BotProblem.ServerUnreachable : BotProblem.Refused,
                $"The backend refused to let the bot into lobby {keyword}: {error.Message}");
        }
        SessionId = reply["sessionId"]!.GetValue<string>();
        return reply;
    }

    private async Task<JsonObject> Join(string header, string value, uint nonce, CancellationToken cancel)
    {
        async Task<JsonObject> Try(bool crossPlay) => (await Send(HttpMethod.Post, "/v1/gameSession/member/players", new
            {
                players = new[] { new { accountId = AccountId, joinState = "JOINED",
                    customData1 = JsonSerializer.Serialize(new { version = 1, nonce }) } },
                useCrossPlay = crossPlay
            },
            new Dictionary<string, string> { ["X-Auth-Session-Key"] = GameKey, [header] = value }, cancel: cancel))!.AsObject();

        try { return await Try(true); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict && error.Message.Contains("cross-play")) { return await Try(false); }
    }

    public async Task<string> Search(int rating, bool bot, CancellationToken cancel = default)
    {
        var region = new[] { new { name = "RVS-B-WW", latency = 0 } };
        var headers = SessionHeaders();
        if (bot) headers["X-Relay-Bot"] = "1";
        var reply = await Send(HttpMethod.Post, "/v1/matchmaking/ticket", new
        {
            rulesetName = "match_master", groupName = "grp00_p2pver260", playarea = new { name = "RVS-B-WW", regions = region },
            playerAttributes = new { players = new[] { Array.Empty<object>() } },
            players = new[] { new { accountId = AccountId, playerAttributes = new[] { new { name = "MR", type = "NUMBER", value = rating.ToString() } } } },
            ticketAttributes = new[] { new { name = "CPVer", type = "STRING", value = "" } }, useCrossPlay = true
        }, headers, cancel: cancel);
        return reply!["ticketId"]!.GetValue<string>();
    }

    public async Task CancelSearch(string ticket)
    {
        using var limit = new CancellationTokenSource(LeaveLimit);
        try { await Send(HttpMethod.Delete, "/v1/matchmaking/ticket", headers: SessionHeaders(("X-Be-Ticket-Id", ticket)), cancel: limit.Token); }
        catch (Exception error) { log("the search was not canceled: " + error.Message); }
    }

    public async Task JoinOffered(string session, uint nonce, CancellationToken cancel = default)
    {
        await Join("X-Be-Session-Id", session, nonce, cancel);
        SessionId = session;
    }

    public async Task<string> CreatePrivate(uint nonce, int capacity, bool crossPlay = true)
    {
        var body = new JsonObject
        {
            ["gameSession"] = new JsonObject
            {
                ["maxPlayers"] = capacity, ["maxSpectators"] = 0,
                ["member"] = new JsonObject
                {
                    ["players"] = new JsonArray(new JsonObject { ["accountId"] = AccountId, ["joinState"] = "JOINED",
                        ["customData1"] = JsonSerializer.Serialize(new { version = 1, nonce }) }),
                    ["spectators"] = new JsonArray()
                },
                ["joinDisabled"] = false, ["supportedService"] = new JsonArray("steam"),
                ["customData1"] = "", ["customData2"] = "", ["useCrossPlay"] = crossPlay, ["usePlayerSession"] = false,
                ["keywordType"] = new JsonObject { ["length"] = new JsonObject(), ["charType"] = "x", ["charOmitType"] = "y", ["valid"] = "z" },
                ["regions"] = new JsonArray(new JsonObject { ["name"] = "local" })
            }
        };
        var reply = (await Send(HttpMethod.Post, "/v1/gameSession", body, SessionHeaders()))!["gameSessions"]![0]!.AsObject();
        SessionId = reply["sessionId"]!.GetValue<string>();
        return reply["keyword"]!.GetValue<string>();
    }

    public async Task RequestSignaling(int timeoutSeconds) =>
        await Send(HttpMethod.Patch, "/v1/gameSession/signaling", new { signalingTimeoutSeconds = timeoutSeconds }, SessionHeaders());

    public async Task<JsonObject> ReadSession(CancellationToken cancel = default) =>
        (await Send(HttpMethod.Get, "/v1/gameSession", headers: SessionHeaders(("X-Be-Session-Ids", SessionId)), cancel: cancel))!
            ["gameSessions"]![0]!.AsObject();

    public async Task<JsonObject?> Signaling(CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/gameSession/signaling");
        if (apiKey.Length != 0) request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey);
        request.Headers.TryAddWithoutValidation("X-Relay-Session-Token", SessionToken);
        foreach (var (key, value) in SessionHeaders()) request.Headers.TryAddWithoutValidation(key, value);
        using var response = await http.SendAsync(request, cancel);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new BotException(BotProblem.ConnectionLost, "The server does not know the bot any more.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            throw socket?.State == WebSocketState.Open ? new BotException(BotProblem.HostLeft, "The lobby is closed.")
                : new BotException(BotProblem.ConnectionLost, "The connection for notifications broke, and the server took the bot out of the lobby.");
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable) return null;
        if ((int)response.StatusCode >= 500) throw new HttpRequestException($"the backend answered {(int)response.StatusCode}", null, response.StatusCode);
        if (!response.IsSuccessStatusCode) return null;
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel))?.AsObject();
    }

    public async Task Leave()
    {
        if (SessionId.Length == 0) return;
        try
        {
            using var limit = new CancellationTokenSource(LeaveLimit);
            await Send(HttpMethod.Delete, "/v1/gameSession/members?reason=LEAVE", headers: SessionHeaders(), cancel: limit.Token);
            log("left session");
        }
        catch (Exception error) { log("leave failed: " + error.Message); }
    }

    public void Dispose()
    {
        pump?.Cancel();
        try { socket?.Abort(); } catch (WebSocketException) { }
        socket?.Dispose();
        http.Dispose();
    }
}
