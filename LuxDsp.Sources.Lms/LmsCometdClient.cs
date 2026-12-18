// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Sources.Lms.Cometd;
using LuxDsp.Sources.Lms.Json;
using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// Follows LMS over the Cometd interface of its web server, <c>/cometd</c>: a Bayeux handshake, a <c>streaming</c>
/// connection whose answer is read as it arrives, a subscription to the channels of the client
/// (<c>/&lt;clientId&gt;/**</c>) and, in the same batch, subscriptions on <c>/slim/subscribe</c> to
/// <c>serverstatus 0 &lt;players&gt; subscribe:60</c> and to <c>favorites changed</c>. Each player a server status of
/// the session lists as connected gets a subscription to its status, as LMS sends it at each change of the player: a
/// followed player <c>status - 1 tags:&lt;tags&gt; subscribe:30</c> on <c>playerstatus/&lt;player&gt;</c>, any other
/// player <c>status - 0 subscribe:0</c> on <c>playermode/&lt;player&gt;</c>, without tracks and without the periodic
/// repetition. LMS keeps one status subscription per player and client, so following a player or no longer following
/// it subscribes again with the other form, which replaces the previous one. When LMS refuses a subscription because
/// the player went away, the subscription waits for the next server status that lists the player as connected. After
/// a 401, an unknown client id (<c>402</c>, or the advice to handshake again), any other request refused with the
/// advice to retry or a network error it handshakes again and subscribes again, after 1 second the first time and 1
/// second more at each failure that follows, up to 10 seconds.
/// </summary>
public sealed partial class LmsCometdClient
{
    #region Constants

    /// <summary>
    /// The players the server status lists at most
    /// </summary>
    private const int ServerStatusPlayers = 100;

    #endregion

    #region Static fields

    /// <summary>
    /// What the wait before a new handshake grows by at each failure
    /// </summary>
    private static readonly TimeSpan s_backoffStep = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Longest wait before a new handshake
    /// </summary>
    private static readonly TimeSpan s_maxBackoff = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Longest silence of the stream before the connection counts as broken: the server status comes at least once
    /// a minute
    /// </summary>
    private static readonly TimeSpan s_idleTimeout = TimeSpan.FromSeconds(90);

    #endregion

    #region Fields

    /// <summary>
    /// The client the requests go through
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// The log of the connection
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The address of <c>/cometd</c>
    /// </summary>
    private readonly Uri _endpoint;

    /// <summary>
    /// The basic authentication, when the server has credentials
    /// </summary>
    private readonly AuthenticationHeaderValue? _authorization;

    /// <summary>
    /// What the client learns, for <see cref="Notifications"/>
    /// </summary>
    private readonly Channel<LmsNotification> _notifications = Channel.CreateUnbounded<LmsNotification>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Wakes the session when the followed players or the connected players change
    /// </summary>
    private readonly Channel<bool> _changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    /// <summary>
    /// The player status requests of the session waiting for their answer, as the player of each message id
    /// </summary>
    private readonly Dictionary<string, string> _statusRequests = new Dictionary<string, string>();

    /// <summary>
    /// Serializes the access to <see cref="_followed"/>, <see cref="_connectedPlayers"/>,
    /// <see cref="_statusRequests"/>, <see cref="_state"/> and <see cref="_connected"/>
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The tags of the players to follow, by player
    /// </summary>
    private readonly Dictionary<string, string> _followed = new Dictionary<string, string>();

    /// <summary>
    /// The players the last server status of the session lists as connected; null before the first one
    /// </summary>
    private HashSet<string>? _connectedPlayers;

    /// <summary>
    /// The last state published
    /// </summary>
    private LmsConnectionState? _state;

    /// <summary>
    /// Whether the current session connected
    /// </summary>
    private bool _connected;

    /// <summary>
    /// The id of the last message sent
    /// </summary>
    private int _lastId;

    #endregion

    #region Constructor

    /// <summary>
    /// Follows <paramref name="server"/> through <paramref name="http"/>
    /// </summary>
    /// <param name="server">The web server of LMS</param>
    /// <param name="http">The client the requests go through; it stays the caller's</param>
    /// <param name="logger">The log of the connection</param>
    public LmsCometdClient(WebServer server, HttpClient http, ILogger logger)
    {
        this._http = http;
        this._logger = logger;
        this._endpoint = server.Endpoint("/cometd");
        this._authorization = server.Authorization();
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Follows <paramref name="playerId"/> besides the players followed so far: its status comes with the fields of
    /// <paramref name="tags"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="tags">The tags of the fields of the current track, such as <c>acdlKNtuxy</c></param>
    public void Follow(string playerId, string tags)
    {
        lock (this._gate)
        {
            this._followed[playerId] = tags;
        }

        this._changed.Writer.TryWrite(true);
    }

    /// <summary>
    /// Stops following <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    public void Unfollow(string playerId)
    {
        lock (this._gate)
        {
            this._followed.Remove(playerId);
        }

        this._changed.Writer.TryWrite(true);
    }

    /// <summary>
    /// Connects, subscribes and publishes what LMS sends to <see cref="Notifications"/>, connecting again after each
    /// failure, until <paramref name="cancellationToken"/> is cancelled. Call it once.
    /// </summary>
    /// <param name="cancellationToken">Ends the connection</param>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        TimeSpan backoff = TimeSpan.Zero;
        try
        {
            while (true)
            {
                try
                {
                    await this.SessionAsync(cancellationToken);
                }
                catch (Exception error)
                {
                    if (error is HttpRequestException refused && refused.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        this.Publish(LmsConnectionState.CredentialsRejected, error.Message);
                    }
                    else if (!cancellationToken.IsCancellationRequested
                        && (error is HttpRequestException || error is IOException || error is InvalidDataException || error is JsonException
                            || error is TimeoutException || error is OperationCanceledException))
                    {
                        this.Publish(LmsConnectionState.Unreachable, error.Message);
                    }
                    else
                    {
                        throw;
                    }
                }

                lock (this._gate)
                {
                    if (this._connected)
                    {
                        backoff = TimeSpan.Zero;
                        this._connected = false;
                    }
                }
                backoff = backoff + s_backoffStep < s_maxBackoff ? backoff + s_backoffStep : s_maxBackoff;
                await Task.Delay(backoff, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation ends the connection
            if (!cancellationToken.IsCancellationRequested)
                throw;
        }
        finally
        {
            this._notifications.Writer.TryComplete();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// One session: handshake, streaming connection and, once LMS accepted the connection, subscriptions, until LMS
    /// asks for a new handshake or the connection fails
    /// </summary>
    /// <param name="cancellationToken">Ends the session</param>
    private async Task SessionAsync(CancellationToken cancellationToken)
    {
        lock (this._gate)
        {
            this._connectedPlayers = null;
            this._statusRequests.Clear();
        }

        string clientId = await this.HandshakeAsync(cancellationToken);

        using HttpResponseMessage connect = await this.SendAsync(
            json =>
            {
                json.WriteStartObject();
                json.WriteString("channel", "/meta/connect");
                json.WriteString("clientId", clientId);
                json.WriteString("connectionType", "streaming");
                json.WriteString("id", this.NextId());
                json.WriteEndObject();
            },
            cancellationToken);
        await using CometdMessageReader stream = new CometdMessageReader(PipeReader.Create(await connect.Content.ReadAsStreamAsync(cancellationToken)));
        using CancellationTokenSource session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        if (this.Dispatch(await ReadBatchAsync(stream, idle, session.Token), clientId))
            return;

        // Publishes the batches of the streaming connection until LMS asks for a new handshake
        Task reading = Task.Run(async () =>
        {
            while (!this.Dispatch(await ReadBatchAsync(stream, idle, session.Token), clientId))
            {
            }
        });
        Task subscribing = this.SubscribeAsync(clientId, session.Token);
        Task first = await Task.WhenAny(reading, subscribing);
        await session.CancelAsync();
        try
        {
            await (first == reading ? subscribing : reading);
        }
        catch (OperationCanceledException)
        {
            // The session is over: the task that ended first tells why
            if (!session.IsCancellationRequested)
                throw;
        }
        await first;
    }

    /// <summary>
    /// The handshake of a session
    /// </summary>
    /// <param name="cancellationToken">Stops the handshake</param>
    /// <returns>The id LMS gives the client for the session</returns>
    /// <exception cref="InvalidDataException">LMS refused the handshake</exception>
    private async Task<string> HandshakeAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage handshake = await this.SendAsync(
            json =>
            {
                json.WriteStartObject();
                json.WriteString("channel", "/meta/handshake");
                json.WriteString("version", "1.0");
                json.WriteStartArray("supportedConnectionTypes");
                json.WriteStringValue("streaming");
                json.WriteEndArray();
                json.WriteString("id", this.NextId());
                json.WriteEndObject();
            },
            cancellationToken);
        await using CometdMessageReader answer = new CometdMessageReader(PipeReader.Create(await handshake.Content.ReadAsStreamAsync(cancellationToken)));
        CometdMessage? reply = null;
        while (reply is null && await answer.ReadAsync(cancellationToken) is IReadOnlyList<CometdMessage> messages)
        {
            reply = messages.FirstOrDefault(message => message.Channel == "/meta/handshake");
        }
        if (reply is null || reply.Successful != true || string.IsNullOrEmpty(reply.ClientId))
            throw new InvalidDataException($"LMS refused the Cometd handshake: {reply?.Error ?? "no answer"}");
        return reply.ClientId;
    }

    /// <summary>
    /// The next batch of the streaming connection; a stream that ends or stays silent longer than the idle timeout is a
    /// broken connection
    /// </summary>
    /// <param name="stream">The answer of the streaming connection</param>
    /// <param name="idle">Cancels the read after the idle timeout; linked to <paramref name="session"/></param>
    /// <param name="session">Ends the session</param>
    /// <returns>The messages of the batch</returns>
    /// <exception cref="IOException">LMS closed the stream</exception>
    /// <exception cref="TimeoutException">LMS sent nothing for the idle timeout</exception>
    private static async Task<IReadOnlyList<CometdMessage>> ReadBatchAsync(CometdMessageReader stream, CancellationTokenSource idle, CancellationToken session)
    {
        idle.CancelAfter(s_idleTimeout);
        try
        {
            return await stream.ReadAsync(idle.Token) ?? throw new IOException("LMS closed the Cometd stream");
        }
        catch (OperationCanceledException)
        {
            if (session.IsCancellationRequested)
                throw;
            throw new TimeoutException($"LMS sent nothing on the Cometd stream for {s_idleTimeout.TotalSeconds} s");
        }
    }

    /// <summary>
    /// Subscribes to the server status and the favorites, then keeps the subscription to the status of each player a
    /// server status lists as connected, in the form of a followed player or of another one, until LMS asks for a new
    /// handshake
    /// </summary>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="cancellationToken">Ends the session</param>
    private async Task SubscribeAsync(string clientId, CancellationToken cancellationToken)
    {
        bool handshake = await this.PostAsync(
            json =>
            {
                json.WriteStartObject();
                json.WriteString("channel", "/meta/subscribe");
                json.WriteString("clientId", clientId);
                json.WriteString("subscription", $"/{clientId}/**");
                json.WriteString("id", this.NextId());
                json.WriteEndObject();
                this.WriteSubscription(json, clientId, "serverstatus", "", new string[] { "serverstatus", "0", ServerStatusPlayers.ToString(CultureInfo.InvariantCulture), "subscribe:60" });
                this.WriteSubscription(json, clientId, "favorites", "favorites", new string[] { "changed" });
            },
            clientId,
            cancellationToken);
        if (handshake)
            return;

        HashSet<StatusSubscription> subscribed = new HashSet<StatusSubscription>();
        while (true)
        {
            HashSet<StatusSubscription> wanted = new HashSet<StatusSubscription>();
            lock (this._gate)
            {
                if (this._connectedPlayers is not null)
                {
                    foreach (string playerId in this._connectedPlayers)
                    {
                        wanted.Add(new StatusSubscription(playerId, this._followed.GetValueOrDefault(playerId)));
                    }
                }
            }
            List<StatusSubscription> added = wanted.Where(player => !subscribed.Contains(player)).ToList();
            subscribed = wanted;
            if (added.Count == 0)
            {
                await this._changed.Reader.ReadAsync(cancellationToken);
                continue;
            }

            handshake = await this.PostAsync(
                json =>
                {
                    foreach (StatusSubscription player in added)
                    {
                        string id = player.Tags is not null
                            ? this.WriteSubscription(json, clientId, $"playerstatus/{player.PlayerId}", player.PlayerId, new string[] { "status", "-", "1", $"tags:{player.Tags}", "subscribe:30" })
                            : this.WriteSubscription(json, clientId, $"playermode/{player.PlayerId}", player.PlayerId, new string[] { "status", "-", "0", "subscribe:0" });
                        lock (this._gate)
                        {
                            this._statusRequests[id] = player.PlayerId;
                        }
                    }
                },
                clientId,
                cancellationToken);
            if (handshake)
                return;
        }
    }

    /// <summary>
    /// Writes a message to <c>/slim/subscribe</c> whose answers come on <c>/&lt;clientId&gt;/slim/&lt;channel&gt;</c>
    /// </summary>
    /// <param name="json">The batch the message goes in</param>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="channel">The channel of the answers, below <c>/&lt;clientId&gt;/slim/</c></param>
    /// <param name="playerId">The player of the request, or the empty string for the server</param>
    /// <param name="terms">The request and its parameters</param>
    /// <returns>The id of the message</returns>
    private string WriteSubscription(Utf8JsonWriter json, string clientId, string channel, string playerId, string[] terms)
    {
        string id = this.NextId();
        json.WriteStartObject();
        json.WriteString("channel", "/slim/subscribe");
        json.WriteString("clientId", clientId);
        json.WriteString("id", id);
        json.WriteStartObject("data");
        json.WriteString("response", $"/{clientId}/slim/{channel}");
        json.WriteStartArray("request");
        json.WriteStringValue(playerId);
        json.WriteStartArray();
        foreach (string term in terms)
        {
            json.WriteStringValue(term);
        }
        json.WriteEndArray();
        json.WriteEndArray();
        json.WriteEndObject();
        json.WriteEndObject();
        return id;
    }

    /// <summary>
    /// Sends the messages <paramref name="write"/> writes and publishes those of the answer
    /// </summary>
    /// <param name="write">Writes the messages of the batch</param>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>Whether LMS asks for a new handshake</returns>
    private async Task<bool> PostAsync(Action<Utf8JsonWriter> write, string clientId, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await this.SendAsync(write, cancellationToken);
        await using CometdMessageReader answer = new CometdMessageReader(PipeReader.Create(await response.Content.ReadAsStreamAsync(cancellationToken)));
        while (await answer.ReadAsync(cancellationToken) is IReadOnlyList<CometdMessage> messages)
        {
            if (this.Dispatch(messages, clientId))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Posts the batch of messages <paramref name="write"/> writes to <c>/cometd</c>; the answer is returned as soon as
    /// its headers arrive
    /// </summary>
    /// <param name="write">Writes the messages of the batch</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The answer, whose body the caller reads and disposes</returns>
    /// <exception cref="HttpRequestException">LMS answered with an error status, 401 for refused credentials</exception>
    private async Task<HttpResponseMessage> SendAsync(Action<Utf8JsonWriter> write, CancellationToken cancellationToken)
    {
        ArrayBufferWriter<byte> body = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter json = new Utf8JsonWriter(body))
        {
            json.WriteStartArray();
            write(json);
            json.WriteEndArray();
        }

        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, this._endpoint);
        request.Headers.Authorization = this._authorization;
        request.Content = new ReadOnlyMemoryContent(body.WrittenMemory);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        HttpResponseMessage response = await this._http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
        }
        catch
        {
            response.Dispose();
            throw;
        }

        return response;
    }

    /// <summary>
    /// Publishes what <paramref name="messages"/> tell
    /// </summary>
    /// <param name="messages">A batch of the answer</param>
    /// <param name="clientId">The client id of the session</param>
    /// <returns>
    /// Whether the session ends for a new handshake: LMS does not know the client id, or a request other than a
    /// player status subscription failed with the advice to retry
    /// </returns>
    private bool Dispatch(IReadOnlyList<CometdMessage> messages, string clientId)
    {
        string prefix = $"/{clientId}/slim/";
        foreach (CometdMessage message in messages)
        {
            if (message.Channel == "/slim/subscribe" && message.Id is not null)
            {
                lock (this._gate)
                {
                    // A refused player status subscription waits for the next server status, without a new handshake
                    if (this._statusRequests.Remove(message.Id, out string? refusedPlayerId) && message.Successful == false)
                    {
                        this._connectedPlayers?.Remove(refusedPlayerId);
                        continue;
                    }
                }
            }

            string? reconnect = message.Advice?.Reconnect;
            if (message.Successful == false
                && (reconnect == "handshake" || reconnect == "retry" || message.Error?.StartsWith("402", StringComparison.Ordinal) == true))
                return true;

            if (message.Channel == "/meta/connect" && message.Successful == true)
            {
                lock (this._gate)
                {
                    this._connected = true;
                }
                this.Publish(LmsConnectionState.Connected, string.Empty);
                continue;
            }

            string? channel = message.Channel;
            if (channel is null || !message.Data.HasValue || !channel.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            this.Notify(channel.Substring(prefix.Length), message.Data.Value);
        }

        return false;
    }

    /// <summary>
    /// Publishes the data of a channel of the client: the server status and the players it connects, the status or
    /// the mode of a player, or that the favorites changed
    /// </summary>
    /// <param name="name">The channel after the prefix of the client</param>
    /// <param name="data">The data of the message</param>
    /// <exception cref="InvalidDataException">LMS sent an empty status</exception>
    private void Notify(string name, JsonElement data)
    {
        if (name == "serverstatus")
        {
            LmsServerStatus status = data.Deserialize(LmsJsonContext.Default.LmsServerStatus) ?? throw new InvalidDataException("LMS sent an empty server status");
            HashSet<string> connectedPlayers = new HashSet<string>();
            if (status.Players is not null)
            {
                foreach (LmsPlayer player in status.Players)
                {
                    if (player.Connected == true && player.PlayerId is not null)
                        connectedPlayers.Add(player.PlayerId);
                }
            }
            lock (this._gate)
            {
                this._connectedPlayers = connectedPlayers;
            }
            this._changed.Writer.TryWrite(true);
            this._notifications.Writer.TryWrite(new LmsServerStatusChanged(status));
        }
        else if (name.StartsWith("playerstatus/", StringComparison.Ordinal))
        {
            string playerId = name.Substring("playerstatus/".Length);
            lock (this._gate)
            {
                // A status sent before the player stopped being followed
                if (!this._followed.ContainsKey(playerId))
                    return;
            }
            LmsPlayerStatus status = data.Deserialize(LmsJsonContext.Default.LmsPlayerStatus) ?? throw new InvalidDataException("LMS sent an empty player status");
            this._notifications.Writer.TryWrite(new LmsPlayerStatusChanged(playerId, status));
        }
        else if (name.StartsWith("playermode/", StringComparison.Ordinal))
        {
            LmsPlayerStatus status = data.Deserialize(LmsJsonContext.Default.LmsPlayerStatus) ?? throw new InvalidDataException("LMS sent an empty player status");
            this._notifications.Writer.TryWrite(new LmsPlayerModeChanged(name.Substring("playermode/".Length), status.Mode));
        }
        else if (name == "favorites"
            && data.ValueKind == JsonValueKind.Array
            && data.GetArrayLength() > 1
            && data[0].ValueKind == JsonValueKind.String
            && data[0].ValueEquals("favorites")
            && data[1].ValueKind == JsonValueKind.String
            && data[1].ValueEquals("changed"))
        {
            this._notifications.Writer.TryWrite(new LmsFavoritesChanged());
        }
    }

    /// <summary>
    /// Logs a change of the state of the connection to LMS
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="state">The new state</param>
    /// <param name="reason">Why the connection is not up; empty when it is</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "LMS connection state={State} reason={Reason}")]
    private static partial void LogConnectionChanged(ILogger logger, LmsConnectionState state, string reason);

    /// <summary>
    /// Publishes and logs <paramref name="state"/> when it differs from the last state published
    /// </summary>
    /// <param name="state">The state of the connection</param>
    /// <param name="reason">Why the connection is not up; empty when it is</param>
    private void Publish(LmsConnectionState state, string reason)
    {
        lock (this._gate)
        {
            if (this._state == state)
                return;
            this._state = state;
        }

        LogConnectionChanged(this._logger, state, reason);
        this._notifications.Writer.TryWrite(new LmsConnectionChanged(state));
    }

    /// <summary>
    /// The id of the next message
    /// </summary>
    /// <returns>The id</returns>
    private string NextId()
    {
        return Interlocked.Increment(ref this._lastId).ToString(CultureInfo.InvariantCulture);
    }

    #endregion

    #region Properties

    /// <summary>
    /// What the client learns, in order; it completes when <see cref="RunAsync"/> ends
    /// </summary>
    public ChannelReader<LmsNotification> Notifications => this._notifications.Reader;

    #endregion
}
