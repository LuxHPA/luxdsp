using Microsoft.AspNetCore.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The Cometd interface of a fake LMS, answering with the fixtures: handshakes give a new client id, a
/// <c>streaming</c> connect keeps its answer open, and each subscription to the server status or to a player status
/// is followed on the stream by the matching fixture, as LMS runs the query at once, for the clients that subscribed
/// to their channels first; a status without tracks (<c>status - 0</c>) is answered with the mode of the player alone.
/// The server status lists as connected the connected players and those of <see cref="ListedAsConnected"/>; a
/// subscription to the status of a player that is not connected is refused with the advice to retry. Both players of
/// the fixtures start connected, Studio playing and Cucina stopped.
/// </summary>
internal sealed partial class FakeCometd
{
    #region Constants

    /// <summary>
    /// The client id of the fixtures, replaced by the one of the session
    /// </summary>
    private const string FixtureClientId = "1a2b3c4d";

    /// <summary>
    /// The player of the player status fixture
    /// </summary>
    private const string FixturePlayer = "02:00:00:00:00:01";

    #endregion

    #region Fields

    /// <summary>
    /// Guards the state shared by the concurrent requests
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The client ids given by the handshakes
    /// </summary>
    private readonly HashSet<string> _clients = new HashSet<string>();

    /// <summary>
    /// The client ids subscribed to their own channels
    /// </summary>
    private readonly HashSet<string> _listening = new HashSet<string>();

    /// <summary>
    /// The subscription messages received, as JSON
    /// </summary>
    private readonly List<string> _subscriptions = new List<string>();

    /// <summary>
    /// The players connected to the server
    /// </summary>
    private readonly HashSet<string> _connected = new HashSet<string> { "02:00:00:00:00:01", "02:00:00:00:00:02" };

    /// <summary>
    /// The mode of each player, as the status without tracks tells it
    /// </summary>
    private readonly Dictionary<string, string> _modes = new Dictionary<string, string> { ["02:00:00:00:00:01"] = "play", ["02:00:00:00:00:02"] = "stop" };

    /// <summary>
    /// The batches waiting to be written to the open stream
    /// </summary>
    private Channel<byte[]>? _stream;

    /// <summary>
    /// The request that holds the open stream
    /// </summary>
    private HttpContext? _streamContext;

    /// <summary>
    /// The number of handshakes, which numbers the client ids
    /// </summary>
    private int _handshakes;

    /// <summary>
    /// The number of connects
    /// </summary>
    private int _connects;

    #endregion

    #region Public methods

    /// <summary>
    /// Writes fixtures to the open stream in one write, with the client id of the session
    /// </summary>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="names">The fixtures, written one after the other</param>
    public void Push(string clientId, params string[] names)
    {
        this._stream!.Writer.TryWrite(Encoding.UTF8.GetBytes(string.Concat(names.Select(name => Session(name, clientId)))));
    }

    /// <summary>
    /// Connects <paramref name="playerId"/> to the server, or disconnects it
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="connected">Whether the player is connected</param>
    public void SetConnected(string playerId, bool connected)
    {
        lock (this._gate)
        {
            if (connected)
                this._connected.Add(playerId);
            else
                this._connected.Remove(playerId);
        }
    }

    /// <summary>
    /// Sets the mode of <paramref name="playerId"/> and writes it to the open stream, as LMS sends it to the status
    /// without tracks of the session <paramref name="clientId"/>
    /// </summary>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="playerId">The player</param>
    /// <param name="mode">The mode, such as <c>play</c></param>
    public void PushMode(string clientId, string playerId, string mode)
    {
        lock (this._gate)
        {
            this._modes[playerId] = mode;
        }
        this._stream!.Writer.TryWrite(Encoding.UTF8.GetBytes(this.ModeEvent(clientId, playerId)));
    }

    /// <summary>
    /// Writes the server status to the open stream, with the players connected at this time
    /// </summary>
    /// <param name="clientId">The client id of the session</param>
    public void PushServerStatus(string clientId)
    {
        this._stream!.Writer.TryWrite(Encoding.UTF8.GetBytes(this.ServerStatus(clientId)));
    }

    /// <summary>
    /// Breaks the open stream as a network failure would
    /// </summary>
    public void AbortStream()
    {
        this._streamContext!.Abort();
    }

    /// <summary>
    /// Answers a request to <c>/cometd</c>
    /// </summary>
    /// <param name="context">The request, a batch of Cometd messages</param>
    public async Task HandleAsync(HttpContext context)
    {
        this.Authorization = context.Request.Headers.Authorization;
        using JsonDocument request = await JsonDocument.ParseAsync(context.Request.Body);
        List<string> answer = new List<string>();
        Channel<byte[]>? stream = null;
        foreach (JsonElement message in request.RootElement.EnumerateArray())
        {
            string? channel = message.GetProperty("channel").GetString();
            switch (channel)
            {
                case "/meta/handshake":
                    string clientId;
                    lock (this._gate)
                    {
                        clientId = $"{++this._handshakes:x8}";
                        this._clients.Add(clientId);
                    }
                    answer.AddRange(SplitBatches(Session("Cometd/handshake.json", clientId)));
                    break;
                case "/meta/connect":
                    string connecting = message.GetProperty("clientId").GetString()!;
                    Assert.Equal("streaming", message.GetProperty("connectionType").GetString());
                    bool first;
                    lock (this._gate)
                    {
                        Assert.Contains(connecting, this._clients);
                        first = this._connects++ == 0;
                    }
                    if (first && this.FirstConnectAnswer is not null)
                    {
                        answer.AddRange(SplitBatches(this.FirstConnectAnswer));
                        break;
                    }
                    stream = Channel.CreateUnbounded<byte[]>();
                    lock (this._gate)
                    {
                        this._stream = stream;
                        this._streamContext = context;
                    }
                    stream.Writer.TryWrite(Encoding.UTF8.GetBytes(Session("Cometd/connect.json", connecting)));
                    break;
                case "/meta/subscribe":
                    string listener = message.GetProperty("clientId").GetString()!;
                    Assert.Equal($"/{listener}/**", message.GetProperty("subscription").GetString());
                    lock (this._gate)
                    {
                        this._listening.Add(listener);
                        this._subscriptions.Add(message.GetRawText());
                    }
                    answer.Add(SplitBatches(Session("Cometd/subscribe.json", listener))[0]);
                    break;
                case "/slim/subscribe":
                    answer.Add(this.Subscribe(message));
                    break;
                default:
                    throw new InvalidOperationException($"unexpected channel {channel}");
            }
        }

        context.Response.ContentType = "application/json";
        if (stream is null)
        {
            await context.Response.WriteAsync($"[{string.Join(',', answer)}]");
            return;
        }

        await foreach (byte[] bytes in stream.Reader.ReadAllAsync(context.RequestAborted))
        {
            int step = this.WriteSize > 0 ? this.WriteSize : bytes.Length;
            for (int offset = 0; offset < bytes.Length; offset += step)
            {
                await context.Response.Body.WriteAsync(bytes.AsMemory(offset, Math.Min(step, bytes.Length - offset)), context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Takes a subscription of <c>/slim/subscribe</c>: a player status of a player not connected is refused; once the
    /// client listens, the result of the query is sent on the stream as LMS does
    /// </summary>
    /// <param name="message">The message of the subscription</param>
    /// <returns>The answer to the message</returns>
    private string Subscribe(JsonElement message)
    {
        string subscriber = message.GetProperty("clientId").GetString()!;
        JsonElement data = message.GetProperty("data");
        string response = data.GetProperty("response").GetString()!;
        Assert.Matches(ResponseChannel(), response);
        Assert.StartsWith($"/{subscriber}/", response);
        string player = data.GetProperty("request")[0].GetString()!;
        string[] terms = data.GetProperty("request")[1].EnumerateArray().Select(term => term.GetString()!).ToArray();
        bool isStatus = terms.Length > 0 && terms[0] == "status";
        bool listening;
        bool connected;
        lock (this._gate)
        {
            this._subscriptions.Add(message.GetRawText());
            listening = this._listening.Contains(subscriber);
            connected = this._connected.Contains(player);
        }
        if (isStatus && !connected)
        {
            JsonNode refusal = JsonNode.Parse(Fixture.Text("Cometd/missing_client.json"))!.AsArray()[0]!;
            refusal["id"] = message.GetProperty("id").GetString();
            return refusal.ToJsonString();
        }
        string accepted = SplitBatches(Session("Cometd/subscribe.json", subscriber))[1];
        if (!listening)
            return accepted;

        // LMS runs the subscribed query at once and sends its result on the stream
        if (terms.Length > 0 && terms[0] == "serverstatus")
        {
            this._stream?.Writer.TryWrite(Encoding.UTF8.GetBytes(this.ServerStatus(subscriber)));
        }
        else if (terms.SequenceEqual(new string[] { "status", "-", "0", "subscribe:0" }))
        {
            this._stream?.Writer.TryWrite(Encoding.UTF8.GetBytes(this.ModeEvent(subscriber, player)));
        }
        else if (isStatus && terms.Length >= 2 && terms[terms.Length - 1] == "subscribe:30")
        {
            JsonNode status = JsonNode.Parse(Session("Cometd/playerstatus_event.json", subscriber).Replace(FixturePlayer, player))!;
            this.EditStatus(status[0]!["data"]!.AsObject());
            this._stream?.Writer.TryWrite(Encoding.UTF8.GetBytes(status.ToJsonString()));
        }

        return accepted;
    }

    /// <summary>
    /// The server status fixture for a session, with the players connected at this time
    /// </summary>
    /// <param name="clientId">The client id of the session</param>
    /// <returns>The batch of the event</returns>
    private string ServerStatus(string clientId)
    {
        JsonNode batch = JsonNode.Parse(Session("Cometd/serverstatus_event.json", clientId))!;
        lock (this._gate)
        {
            foreach (JsonNode? player in batch[0]!["data"]!["players_loop"]!.AsArray())
            {
                string id = player!["playerid"]!.GetValue<string>();
                player["connected"] = this._connected.Contains(id) || this.ListedAsConnected.Contains(id) ? 1 : 0;
            }
        }

        return batch.ToJsonString();
    }

    /// <summary>
    /// The status without tracks of a player for a session: its mode
    /// </summary>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="playerId">The player</param>
    /// <returns>The batch of the event</returns>
    private string ModeEvent(string clientId, string playerId)
    {
        lock (this._gate)
        {
            return new JsonArray(new JsonObject
            {
                ["channel"] = $"/{clientId}/slim/playermode/{playerId}",
                ["data"] = new JsonObject { ["mode"] = this._modes.GetValueOrDefault(playerId, "stop") },
            }).ToJsonString();
        }
    }

    /// <summary>
    /// A fixture with the client id of a session in place of the one it holds
    /// </summary>
    /// <param name="name">The fixture</param>
    /// <param name="clientId">The client id of the session</param>
    /// <returns>The text of the fixture</returns>
    private static string Session(string name, string clientId)
    {
        return Fixture.Text(name).Replace(FixtureClientId, clientId);
    }

    /// <summary>
    /// The messages of JSON arrays written one after the other
    /// </summary>
    /// <param name="batches">The arrays</param>
    /// <returns>Each message as JSON</returns>
    private static List<string> SplitBatches(string batches)
    {
        List<string> messages = new List<string>();
        Utf8JsonReader reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(batches), new JsonReaderOptions { AllowMultipleValues = true });
        while (JsonDocument.TryParseValue(ref reader, out JsonDocument? batch))
        {
            using (batch)
            {
                messages.AddRange(batch.RootElement.EnumerateArray().Select(message => message.GetRawText()));
            }
        }

        return messages;
    }

    /// <summary>
    /// The response channels LMS takes the client id from
    /// </summary>
    [GeneratedRegex("^/[0-9a-f]{8}/slim/")]
    private static partial Regex ResponseChannel();

    #endregion

    #region Properties

    /// <summary>
    /// The batch that answers the first connect in place of the stream, such as the refusal of an unknown client id
    /// </summary>
    public string? FirstConnectAnswer { get; init; }

    /// <summary>
    /// Players the server status lists as connected while they are not, as when a player just went away
    /// </summary>
    public IReadOnlySet<string> ListedAsConnected { get; init; } = new HashSet<string>();

    /// <summary>
    /// Changes the fields of the player status fixture before it is sent
    /// </summary>
    public Action<JsonObject> EditStatus { get; set; } = _ => { };

    /// <summary>
    /// Bytes of each write of the stream, each one flushed on its own; 0 writes each batch whole
    /// </summary>
    public int WriteSize { get; init; }

    /// <summary>
    /// The number of handshakes
    /// </summary>
    public int Handshakes
    {
        get
        {
            lock (this._gate)
            {
                return this._handshakes;
            }
        }
    }

    /// <summary>
    /// The authorization of the last request
    /// </summary>
    public string? Authorization { get; private set; }

    /// <summary>
    /// The <c>/meta/subscribe</c> and <c>/slim/subscribe</c> messages received, as JSON
    /// </summary>
    public IReadOnlyList<string> Subscriptions
    {
        get
        {
            lock (this._gate)
            {
                return this._subscriptions.ToList();
            }
        }
    }

    #endregion
}
