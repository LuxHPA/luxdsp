// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.SignalPath;
using LuxDsp.Sources;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Identity;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;

namespace LuxDsp.Engine.Players;

/// <summary>
/// What a player declares in its <c>Hello</c>, and where it connects from
/// </summary>
/// <param name="PlayerId">The player id</param>
/// <param name="ConfigSource">Who configures the output of the player</param>
/// <param name="Name">The player name; <see langword="null"/> for a player LuxDSP configures</param>
/// <param name="Info">The player information</param>
/// <param name="Capabilities">The formats it accepts; <see langword="null"/> until a player LuxDSP configures declares them</param>
/// <param name="PlayerJiffies">Its clock when it sent <c>Hello</c></param>
/// <param name="ControlAddress">The address of the control connection, as text</param>
/// <param name="Client">Who connects: the home network, or a device logged in through the proxy</param>
/// <param name="Resume">The session the player resumes, if any</param>
internal sealed record HelloData(
    string PlayerId,
    ConfigSource ConfigSource,
    string? Name,
    PlayerInfo Info,
    Capabilities? Capabilities,
    uint PlayerJiffies,
    string ControlAddress,
    string Client,
    SessionResume? Resume);

/// <summary>
/// What the control connection of a registered or resumed player needs
/// </summary>
/// <param name="PlayerId">The player id</param>
/// <param name="Generation">Distinguishes this session from earlier ones of the same player</param>
/// <param name="Connection">Distinguishes the connections of the session, which change when the player resumes</param>
/// <param name="Session">The session of the connection</param>
/// <param name="AudioToken">The token the audio connection presents</param>
/// <param name="ResumeToken">The token a later resume presents</param>
/// <param name="Resumed">The session is the one the player resumed</param>
/// <param name="Cancel">Fires when the connections end</param>
/// <param name="Ready">Completes once the audio connection is attached</param>
/// <param name="Control">The queue towards the player</param>
/// <param name="Outbound">The same queue, as the control writer reads it</param>
internal sealed record ControlLease(
    string PlayerId,
    ulong Generation,
    ulong Connection,
    SessionId Session,
    AudioToken AudioToken,
    ResumeToken ResumeToken,
    bool Resumed,
    CancellationToken Cancel,
    Task Ready,
    ChannelWriter<ControlMessage> Control,
    ChannelReader<ControlMessage> Outbound);

/// <summary>
/// What the audio connection of a player needs once attached
/// </summary>
/// <param name="PlayerId">The player id</param>
/// <param name="Generation">Distinguishes this session from earlier ones of the same player</param>
/// <param name="Connection">Distinguishes the connections of the session</param>
/// <param name="Cancel">Fires when the connections end</param>
/// <param name="Flow">The outbound flow, which decides whether queued audio is still current</param>
internal sealed record AudioLease(string PlayerId, ulong Generation, ulong Connection, CancellationToken Cancel, SendFlow Flow);

/// <summary>
/// Why a player could not register
/// </summary>
internal sealed class RegistrationException : Exception
{
    #region Constants

    /// <summary>
    /// The reason sent to the player when the registry cannot serve it for a while
    /// </summary>
    private const string Unavailable = "player registration is temporarily unavailable";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the exception
    /// </summary>
    /// <param name="code">The code sent to the player in <c>Reject</c></param>
    /// <param name="clientMessage">The reason sent to the player in <c>Reject</c></param>
    /// <param name="message">The message for the log</param>
    /// <param name="inner">The failure that caused it</param>
    private RegistrationException(RejectCode code, string clientMessage, string message, Exception? inner = null)
        : base(message, inner)
    {
        this.Code = code;
        this.ClientMessage = clientMessage;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The player id has a session opened by another client
    /// </summary>
    /// <returns>The exception</returns>
    public static RegistrationException Duplicate() => new RegistrationException(
        RejectCode.DuplicatePlayerId,
        "player id already has a session of another client",
        "player id already has a session of another client");

    /// <summary>
    /// The MAC derived from the player id belongs to another id
    /// </summary>
    /// <returns>The exception</returns>
    public static RegistrationException Collision() => new RegistrationException(
        RejectCode.IdentityCollision,
        "player id collides with a registered identity",
        "player id maps to an identity owned by another id");

    /// <summary>
    /// The registry holds as many players as it takes
    /// </summary>
    /// <returns>The exception</returns>
    public static RegistrationException Full() =>
        new RegistrationException(RejectCode.ServerBusy, "player registry capacity is exhausted", "player registry is full");

    /// <summary>
    /// No connection generation is left
    /// </summary>
    /// <returns>The exception</returns>
    public static RegistrationException GenerationExhausted() =>
        new RegistrationException(RejectCode.ServerBusy, Unavailable, "connection generation is exhausted");

    /// <summary>
    /// The database failed
    /// </summary>
    /// <param name="error">The failure of the database</param>
    /// <returns>The exception</returns>
    public static RegistrationException Storage(Exception error) =>
        new RegistrationException(RejectCode.ServerBusy, Unavailable, $"player registry storage failed: {error.Message}", error);

    /// <summary>
    /// The operating system gave no random bytes
    /// </summary>
    /// <returns>The exception</returns>
    public static RegistrationException Random() =>
        new RegistrationException(RejectCode.ServerBusy, Unavailable, "operating-system randomness is unavailable");

    #endregion

    #region Properties

    /// <summary>
    /// The code sent to the player in <c>Reject</c>
    /// </summary>
    public RejectCode Code { get; }

    /// <summary>
    /// The reason sent to the player in <c>Reject</c>
    /// </summary>
    public string ClientMessage { get; }

    #endregion
}

/// <summary>
/// Why an audio connection could not be attached
/// </summary>
internal enum AttachError
{
    /// <summary>
    /// The token belongs to no pending session
    /// </summary>
    InvalidToken,

    /// <summary>
    /// A queue towards the player is full
    /// </summary>
    QueueFull,
}

/// <summary>
/// What the control connection does after a player message
/// </summary>
internal enum InboundDisposition
{
    /// <summary>
    /// The message was applied
    /// </summary>
    Keep,

    /// <summary>
    /// The message refers to an epoch or command that is no longer current
    /// </summary>
    IgnoredStale,

    /// <summary>
    /// The player is gone, or reported a fatal error
    /// </summary>
    Disconnect,

    /// <summary>
    /// The message breaks the state of the session
    /// </summary>
    ProtocolViolation,
}

/// <summary>
/// The underruns a player reported for an epoch
/// </summary>
/// <param name="Epoch">The epoch</param>
/// <param name="Count">The underruns the player counted in it</param>
internal sealed record ReportedUnderruns(ulong Epoch, ulong Count);

/// <summary>
/// The name and the output configuration a request to a player carries, which the player takes once it applies them
/// </summary>
/// <param name="Name">The name of the player</param>
/// <param name="Output">The output configuration</param>
internal sealed record OutputDraft(string Name, SavedOutput Output);

/// <summary>
/// The output configuration of a registered player with what its session knows of it
/// </summary>
/// <param name="Name">The name of the player; <see langword="null"/> for a player LuxDSP has not named yet</param>
/// <param name="State">Who configures the player and where its configuration stands</param>
/// <param name="Reason">Why the player is <see cref="PlayerState.ToConfigure"/></param>
/// <param name="Output">The saved output configuration; <see langword="null"/> until LuxDSP configures the player</param>
/// <param name="Connected">The player is connected and its session is not suspended</param>
/// <param name="Os">The operating system the connected player runs on</param>
/// <param name="Devices">The last device list of the session</param>
/// <param name="Read">The last device read of the session</param>
public sealed record OutputContext(
    string? Name,
    PlayerState State,
    StateReason? Reason,
    SavedOutput? Output,
    bool Connected,
    string? Os,
    ControlMessage.Devices? Devices,
    ControlMessage.DeviceQueried? Read);

/// <summary>
/// The registry of the connected players: their registration, the state the API shows, and the outbound flow of each
/// session. Their identity and settings live in <see cref="PlayerStore"/>.
/// </summary>
public sealed partial class PlayerRegistry
{
    #region Constants

    /// <summary>
    /// Players registered on control and still waiting for their audio connection
    /// </summary>
    private const int MaxPending = 64;

    /// <summary>
    /// Players connected at the same time, pending ones included
    /// </summary>
    private const int MaxActive = 128;

    /// <summary>
    /// Random session ids drawn before a registration gives up on a free one
    /// </summary>
    private const int SessionIdAttempts = 8;

    /// <summary>
    /// Players refused for their protocol version that the registry keeps, the most recent ones
    /// </summary>
    private const int MaxRejected = 32;

    /// <summary>
    /// The code of a request to a player that is not connected, or that left before it answered
    /// </summary>
    private const string PlayerDisconnected = "player_disconnected";

    #endregion

    #region Static fields

    /// <summary>
    /// How long a request waits for the answer of the player, as long as the player waits for its handshake
    /// </summary>
    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The formats of the flow of a player that declared none yet
    /// </summary>
    private static readonly Capabilities s_noFormats = new Capabilities { Formats = ValueList.Create<AudioFormat>([]), MaxAudioPayload = 0 };

    #endregion

    #region Fields

    /// <summary>
    /// The identity and the settings of the registered players
    /// </summary>
    private readonly PlayerStore _store;

    /// <summary>
    /// The volume curve of the source in force, <see langword="null"/> without one
    /// </summary>
    private readonly Func<VolumeCurve?> _volumeCurve;

    /// <summary>
    /// The log of the registry and of the players' handles
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Keeps the log lines the players send
    /// </summary>
    private readonly Action<PlayerLogBatch> _playerLog;

    /// <summary>
    /// Keeps registrations, and removals of registered players, one at a time
    /// </summary>
    private readonly SemaphoreSlim _registration = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The gate of each player that a registration or a change of its output holds, by player id: a registration of
    /// the player reads its configuration once a change of it is saved, while the other players register meanwhile
    /// </summary>
    private readonly Dictionary<string, PlayerGate> _gates = new Dictionary<string, PlayerGate>(StringComparer.Ordinal);

    /// <summary>
    /// The lock of the state below; a flow lock is taken only inside it
    /// </summary>
    private readonly Lock _state = new Lock();

    /// <summary>
    /// The registered connections, by player id
    /// </summary>
    private readonly Dictionary<string, Entry> _byPlayer = new Dictionary<string, Entry>(StringComparer.Ordinal);

    /// <summary>
    /// The player id of each session
    /// </summary>
    private readonly Dictionary<SessionId, string> _bySession = [];

    /// <summary>
    /// The players refused for their protocol version, the most recent first, until each connects
    /// </summary>
    private readonly List<RejectedPlayer> _rejected = new List<RejectedPlayer>();

    /// <summary>
    /// Marked when the signal path or the playback state of a player changes, and when a player is refused for its
    /// protocol version
    /// </summary>
    private readonly Watch<ulong> _changes = new Watch<ulong>(0);

    /// <summary>
    /// The generation of the next registered connection
    /// </summary>
    private ulong _nextGeneration = 1;

    /// <summary>
    /// The request id of the last request sent to a player
    /// </summary>
    private ulong _lastRequest;

    /// <summary>
    /// The revision of the set of active players
    /// </summary>
    private ulong _lifecycleRevision;

    /// <summary>
    /// Changes with every profile change and every lifecycle change, since the profile list shows the players each
    /// profile is assigned to
    /// </summary>
    private ulong _profilesRevision;

    /// <summary>
    /// The streams measure the envelope of their tracks
    /// </summary>
    private bool _waveforms;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the registry
    /// </summary>
    /// <param name="database">The database of the registered players</param>
    /// <param name="volumeCurve">
    /// The volume curve of the source in force, which a player registered takes until its actor gives it the curve of the
    /// source it joins; <see langword="null"/> while no music server is configured
    /// </param>
    /// <param name="logger">The log of the registry and of the players' handles</param>
    /// <param name="playerLog">Keeps the log lines the players send, outside the lock of the registry</param>
    public PlayerRegistry(SqliteDatabase database, Func<VolumeCurve?> volumeCurve, ILogger logger, Action<PlayerLogBatch> playerLog)
    {
        this._store = new PlayerStore(database);
        this._volumeCurve = volumeCurve;
        this._logger = logger;
        this._playerLog = playerLog;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Waits until <see cref="PresenceVersion"/> moves past <paramref name="seen"/>
    /// </summary>
    /// <param name="seen">The presence version the caller holds</param>
    /// <param name="cancellation">Cancels the wait</param>
    public async Task WaitForPresenceChangeAsync(ulong seen, CancellationToken cancellation)
    {
        while (true)
        {
            ulong lifecycle = this.Lifecycle.Current.Version;
            ulong changes = this._changes.Current.Version;
            if (lifecycle + changes != seen)
                return;
            await Task.WhenAny(this.Lifecycle.ChangedSince(lifecycle), this._changes.ChangedSince(changes)).WaitAsync(cancellation);
        }
    }

    /// <summary>
    /// Records a profile creation or a new revision of a profile, or its removal with <see langword="null"/>, for the
    /// players it is assigned to
    /// </summary>
    /// <param name="profileId">The profile</param>
    /// <param name="revision">Its new revision; <see langword="null"/> when it is removed</param>
    public void NotifyProfileChanged(string profileId, long? revision)
    {
        lock (this._state)
        {
            if (this._profilesRevision != ulong.MaxValue)
                this._profilesRevision++;
            bool changed = false;
            foreach (Entry entry in this._byPlayer.Values)
            {
                ProfileAssignment? assigned = entry.Profile;
                if (assigned is null || assigned.Id != profileId)
                    continue;
                if (!revision.HasValue)
                {
                    changed = true;
                }
                else if (revision.Value > assigned.Revision)
                {
                    entry.Profile = assigned with { Revision = revision.Value };
                    entry.ProfileApplied = false;
                    changed = true;
                }
            }
            if (changed)
            {
                LogProfileRevisionChanged(this._logger, profileId, revision);
                this.PublishLifecycle();
            }
        }
    }

    /// <summary>
    /// Assigns a profile, or removes it with <see langword="null"/>. Returns the assigned revision and whether the
    /// player is connected, or why the assignment failed.
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="profileId">The profile; <see langword="null"/> removes the assigned one</param>
    /// <param name="cancellation">Cancels the assignment</param>
    /// <returns>The assigned revision and whether the player is connected, or why the assignment failed</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<AssignmentResult> AssignProfileAsync(
        string playerId,
        string? profileId,
        CancellationToken cancellation)
    {
        StoredAssignment stored = await this._store.AssignProfileAsync(playerId, profileId, cancellation);
        if (stored.Error is not null)
            return new AssignmentResult(null, false, stored.Error);
        ProfileAssignment? profile = stored.Profile;
        LogProfileAssigned(this._logger, playerId, profileId ?? "none", profile?.Revision ?? 0);
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry))
                return new AssignmentResult(profile?.Revision, false, null);
            entry.Profile = profile;
            entry.ProfileApplied = false;
            this.PublishLifecycle();
            return new AssignmentResult(profile?.Revision, true, null);
        }
    }

    /// <summary>
    /// The saved conversion and profile of a registered player, with the capabilities it declares when connected;
    /// <see langword="null"/> when the player is not registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved conversion and profile, with the capabilities; <see langword="null"/> when the player is not registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<ConversionContext?> ConversionContextAsync(string playerId, CancellationToken cancellation)
    {
        StoredSettings? settings = await this._store.SettingsAsync(playerId, cancellation);
        if (settings is null)
            return null;
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry) || !entry.Active)
                return new ConversionContext(settings.Conversion, settings.ProfileId, null, null);
            return new ConversionContext(settings.Conversion, settings.ProfileId, entry.Capabilities, Conversions.DsdCauseOf(entry.Info, entry.Capabilities));
        }
    }

    /// <summary>
    /// Saves the conversion; a connected player uses it from the next track
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="conversion">The conversion to save</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <exception cref="SqliteException">The database failed</exception>
    /// <exception cref="InvalidOperationException">The player is not registered</exception>
    public async Task SetConversionAsync(string playerId, PlayerConversion conversion, CancellationToken cancellation)
    {
        if (!await this._store.SetConversionAsync(playerId, conversion, cancellation))
            throw new InvalidOperationException("player not found");
        lock (this._state)
        {
            if (this._byPlayer.TryGetValue(playerId, out Entry? entry))
            {
                entry.Conversion = conversion;
                entry.ProfileApplied = false;
                this.PublishLifecycle();
            }
        }
    }

    /// <summary>
    /// Every registered player, connected or not, by name
    /// </summary>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The registered players, by name</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<List<RegisteredPlayer>> RegisteredAsync(CancellationToken cancellation)
    {
        List<RegisteredPlayer> players = await this._store.ListAsync(cancellation);
        lock (this._state)
        {
            for (int index = 0; index < players.Count; index++)
            {
                if (this._byPlayer.TryGetValue(players[index].Id, out Entry? entry) && entry.Active)
                    players[index] = players[index] with { State = entry.State };
            }
        }
        return players;
    }

    /// <summary>
    /// The name and the output configuration of a registered player, with the state of its session when it is
    /// connected; <see langword="null"/> when the player is not registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The output configuration and the state; <see langword="null"/> when the player is not registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<OutputContext?> OutputContextAsync(string playerId, CancellationToken cancellation)
    {
        StoredOutput? stored = await this._store.OutputConfigAsync(playerId, cancellation);
        if (stored is null)
            return null;
        lock (this._state)
        {
            if (this._byPlayer.TryGetValue(playerId, out Entry? entry) && entry.Active)
                return new OutputContext(stored.Name, entry.State, entry.Reason, stored.Output, entry.Expiry is null, entry.Info.Platform.Os, entry.Devices, entry.Read);
        }
        PlayerState state = PlayerState.SelfConfigured;
        if (!stored.SelfConfigured)
            state = stored.Output is null ? PlayerState.ToActivate : PlayerState.Active;
        return new OutputContext(stored.Name, state, null, stored.Output, false, null, null, null);
    }

    /// <summary>
    /// Sends a request to a connected player and waits for its answer, for at most 10 s
    /// </summary>
    /// <typeparam name="TAnswer">The message that answers the request</typeparam>
    /// <param name="playerId">The player</param>
    /// <param name="request">The request, from the session and the request id</param>
    /// <param name="cancellation">Cancels the wait</param>
    /// <returns>The answer</returns>
    /// <exception cref="EngineError">
    /// <c>player_disconnected</c> when the player is not connected or leaves first, <c>player_not_answering</c> when the
    /// answer does not come in time, <c>invalid_request</c> when the request breaks the protocol
    /// </exception>
    public Task<TAnswer> RequestAsync<TAnswer>(string playerId, Func<SessionId, WireU64, ControlMessage> request, CancellationToken cancellation)
        where TAnswer : ControlMessage =>
        this.RequestAsync<TAnswer>(playerId, request, null, cancellation);

    /// <summary>
    /// Sends an output configuration to a connected player and waits for its answer. A configuration the player applies,
    /// or keeps while its device is missing, is saved with the name; a reconnection of the player reads it only once it
    /// is saved
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name of the player</param>
    /// <param name="output">The output configuration</param>
    /// <param name="cancellation">Cancels the wait for the answer</param>
    /// <returns>The answer of the player</returns>
    /// <exception cref="EngineError">As <see cref="RequestAsync{TAnswer}(string, Func{SessionId, WireU64, ControlMessage}, CancellationToken)"/></exception>
    /// <exception cref="SqliteException">The database failed</exception>
    /// <exception cref="InvalidOperationException">The player is not registered</exception>
    public async Task<ControlMessage.OutputConfigApplied> ApplyOutputAsync(string playerId, string name, SavedOutput output, CancellationToken cancellation)
    {
        PlayerGate gate = await this.EnterAsync(playerId, cancellation);
        try
        {
            ControlMessage.OutputConfigApplied answer = await this.RequestAsync<ControlMessage.OutputConfigApplied>(
                playerId,
                (session, request) => new ControlMessage.SetOutputConfig { Session = session, RequestId = request, Config = output.Config },
                new OutputDraft(name, output),
                cancellation);
            if (answer.Result != ConfigResult.Rejected && !await this._store.SaveOutputConfigAsync(playerId, name, output, CancellationToken.None))
                throw new InvalidOperationException("player not found");
            return answer;
        }
        finally
        {
            this.Leave(playerId, gate);
        }
    }

    /// <summary>
    /// Saves the name of a player LuxDSP configures, with its saved configuration; the music servers take it at the
    /// next session of the player
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name</param>
    /// <param name="output">The saved output configuration</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <exception cref="SqliteException">The database failed</exception>
    /// <exception cref="InvalidOperationException">The player is not registered</exception>
    public async Task RenameAsync(string playerId, string name, SavedOutput output, CancellationToken cancellation)
    {
        PlayerGate gate = await this.EnterAsync(playerId, cancellation);
        try
        {
            if (!await this._store.SaveOutputConfigAsync(playerId, name, output, cancellation))
                throw new InvalidOperationException("player not found");
            lock (this._state)
            {
                if (this._byPlayer.TryGetValue(playerId, out Entry? entry))
                    entry.Name = name;
            }
        }
        finally
        {
            this.Leave(playerId, gate);
        }
    }

    /// <summary>
    /// Removes a player that is not connected, with its identity and its settings: it registers again as new when it
    /// connects. Returns why it could not.
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the removal</param>
    /// <returns>Why the player could not be removed; <see langword="null"/> when it was</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<ForgetError?> ForgetAsync(string playerId, CancellationToken cancellation)
    {
        // No registration persists the row between the check and the removal
        await this._registration.WaitAsync(cancellation);
        try
        {
            lock (this._state)
            {
                if (this._byPlayer.ContainsKey(playerId))
                    return ForgetError.Connected;
            }
            if (!await this._store.DeleteAsync(playerId, cancellation))
                return ForgetError.NotFound;
            return null;
        }
        finally
        {
            this._registration.Release();
        }
    }

    /// <summary>
    /// The active players as the API shows them, sorted by id, with the conversion checked for the chains on
    /// <paramref name="backend"/>
    /// </summary>
    /// <param name="backend">The SoX build the chains run on</param>
    /// <param name="vulkan">The Vulkan engine of the chains</param>
    /// <returns>The active players, sorted by id</returns>
    public List<PlayerPresence> Snapshot(Backend backend, VulkanEngine vulkan)
    {
        ChainBackend chainBackend = ChainBackend.For(backend, vulkan);
        List<PlayerPresence> players = new List<PlayerPresence>();
        lock (this._state)
        {
            foreach (Entry entry in this._byPlayer.Values)
            {
                if (entry.Active)
                    players.Add(PresenceOf(entry, chainBackend));
            }
        }
        players.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        return players;
    }

    /// <summary>
    /// The active players with the envelope meter of the stream of their signal path
    /// </summary>
    /// <returns>The active players</returns>
    public List<MeteredPlayer> Metered()
    {
        List<MeteredPlayer> players = new List<MeteredPlayer>();
        lock (this._state)
        {
            foreach (Entry entry in this._byPlayer.Values)
            {
                if (entry.Active)
                    players.Add(new MeteredPlayer(entry.Id, entry.SignalPath?.Meters?.Waveform, entry.Playback?.State == PlaybackState.Failed));
            }
        }
        return players;
    }

    /// <summary>
    /// The players refused for their protocol version that have not connected since, the most recent first
    /// </summary>
    /// <returns>The refused players, the most recent first</returns>
    public List<RejectedPlayer> Rejected()
    {
        lock (this._state)
        {
            return new List<RejectedPlayer>(this._rejected);
        }
    }

    /// <summary>
    /// The saved log level of a registered player
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved level; <see langword="null"/> when the player is not registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public Task<LogLevel?> LogLevelAsync(string playerId, CancellationToken cancellation) =>
        this._store.LogLevelAsync(playerId, cancellation);

    /// <summary>
    /// Saves the log level of a registered player, which it then runs at from every connection, and sends it at once
    /// when the player is connected
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="level">The level</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <returns>Whether the player is registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<bool> SetLogLevelAsync(string playerId, LogLevel level, CancellationToken cancellation)
    {
        if (!await this._store.SetLogLevelAsync(playerId, level, cancellation))
            return false;
        bool unsent;
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry))
                return true;
            entry.LogLevel = level;
            // A player still in its handshake gets the level once its session is ready
            unsent = entry.Active && !entry.Link.Control.Writer.TryWrite(this.LevelRequest(entry));
        }
        if (unsent)
            LogLevelNotSent(this._logger, playerId);
        return true;
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Records whether a player waits for a free pipeline
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection the state belongs to</param>
    /// <param name="waiting">The player waits</param>
    internal void SetCapacityWait(string playerId, ulong generation, bool waiting)
    {
        lock (this._state)
        {
            if (this._byPlayer.TryGetValue(playerId, out Entry? entry) && entry.Generation == generation)
                entry.CapacityWait = waiting;
        }
    }

    /// <summary>
    /// Records the state of the session with the player's music server
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection the state belongs to</param>
    /// <param name="connected">The session is open</param>
    /// <param name="error">Why it is not</param>
    internal void SetSourceStatus(string playerId, ulong generation, bool connected, string? error)
    {
        lock (this._state)
        {
            if (this._byPlayer.TryGetValue(playerId, out Entry? entry) && entry.Generation == generation)
            {
                entry.SourceConnected = connected;
                entry.SourceError = error;
            }
        }
    }

    /// <summary>
    /// Records why the source did not take the volume set on the player's device, or <see langword="null"/> once it
    /// took one
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection the state belongs to</param>
    /// <param name="error">The code of why the source did not take it</param>
    internal void SetVolumeError(string playerId, ulong generation, string? error)
    {
        lock (this._state)
        {
            if (this._byPlayer.TryGetValue(playerId, out Entry? entry) && entry.Generation == generation)
                entry.VolumeError = error;
        }
    }

    /// <summary>
    /// Forgets the device gains of the player once the source holds them; newer device gains are kept. The stored
    /// gains follow: no newer device volume is stored or published before the forgotten one is cleared.
    /// </summary>
    /// <param name="active">The player</param>
    /// <param name="left">The left gain the source holds</param>
    /// <param name="right">The right gain the source holds</param>
    internal async Task ClearDeviceVolumeAsync(ActivePlayer active, int left, int right)
    {
        SemaphoreSlim writes = active.Handle.VolumeWrites;
        await writes.WaitAsync();
        try
        {
            if (active.Handle.ForgetDeviceVolume(left, right))
                await this.PersistPendingVolumeAsync(active.Id, null, null);
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>
    /// Records the playback status of a player, with the underruns it reported for an epoch, when it reported them
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection the status belongs to</param>
    /// <param name="status">The status</param>
    /// <param name="reportedUnderruns">The epoch and the underruns the player counted in it</param>
    internal void SetPlaybackStatus(string playerId, ulong generation, PlaybackPresence status, ReportedUnderruns? reportedUnderruns)
    {
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry) || entry.Generation != generation)
                return;
            // A stopped player has no path to show
            if (status.State == PlaybackState.Idle || status.State == PlaybackState.Ended || status.State == PlaybackState.Failed)
                entry.SignalPath = null;
            Issue.ExplainDsd(status.Issues, Conversions.DsdCauseOf(entry.Info, entry.Capabilities));
            if (reportedUnderruns is not null)
            {
                if (entry.UnderrunEpoch != reportedUnderruns.Epoch)
                {
                    entry.EarlierUnderruns += entry.CurrentUnderruns;
                    entry.UnderrunEpoch = reportedUnderruns.Epoch;
                }
                entry.CurrentUnderruns = reportedUnderruns.Count;
            }
            if (entry.Playback is null || entry.Playback.State != status.State)
                this._changes.Publish(0);
            entry.Playback = status with { Underruns = entry.EarlierUnderruns + entry.CurrentUnderruns };
        }
    }

    /// <summary>
    /// What a track of the player needs from its settings; <see langword="null"/> when that connection is gone
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection of the track</param>
    /// <returns>What the track needs; <see langword="null"/> when the connection is gone</returns>
    internal TrackSetup? TrackSetup(string playerId, ulong generation)
    {
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry) || entry.Generation != generation)
                return null;
            return new TrackSetup(entry.Profile, entry.Conversion);
        }
    }

    /// <summary>
    /// Whether a player plays at full level whatever the volume of the music server: its output has a fixed volume, and
    /// is not the one of an application, which owns its volume
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <returns>True for a connected player with a fixed volume</returns>
    public bool HasFixedVolume(string playerId)
    {
        lock (this._state)
        {
            return this._byPlayer.TryGetValue(playerId, out Entry? entry)
                && entry.Info.Options?.Volume == VolumeControl.Fixed
                && entry.Info.Device?.Backend.Kind != OutputBackendKind.External;
        }
    }

    /// <summary>
    /// The output the player plays on: the device it declares, whatever its formats
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection of the player</param>
    /// <returns>
    /// The output; <see langword="null"/> when the connection is gone, before the player declares a device, and for the
    /// output of an application, which owns its volume
    /// </returns>
    internal DeviceRef? OutputOf(string playerId, ulong generation)
    {
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry) || entry.Generation != generation)
                return null;
            return entry.Info.Device is DeviceInfo device && device.Backend.Kind != OutputBackendKind.External
                ? new DeviceRef { Backend = device.Backend, Id = device.Id }
                : null;
        }
    }

    /// <summary>
    /// Records the path of a prepared track. A track prepared with a profile revision that has since been replaced
    /// does not count as applied. The path of the player follows from what it declared for that epoch.
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The connection of the track</param>
    /// <param name="profile">The profile the track was prepared with</param>
    /// <param name="path">The path of the track</param>
    internal void SetSignalPath(string playerId, ulong generation, ProfileAssignment? profile, SignalPathPresence path)
    {
        lock (this._state)
        {
            if (this._byPlayer.TryGetValue(playerId, out Entry? entry) && entry.Generation == generation && entry.Profile == profile)
            {
                entry.SignalPath = path;
                entry.ProfileApplied = true;
                this._changes.Publish(0);
            }
        }
    }

    /// <summary>
    /// Registers a player from its <c>Hello</c>, persisting its identity, and returns what its control connection
    /// needs. The player is active only after <see cref="TryAttachAudio"/>. A <c>Hello</c> that resumes a session of
    /// the player with its token takes the session back, when the flow accepts what the player holds; otherwise the
    /// session of the player closes and a new one opens. A <c>Hello</c> without a resume from the same client closes
    /// the session of the player too; from another client it is refused.
    /// </summary>
    /// <param name="hello">What the player declared</param>
    /// <param name="cancellation">Cancels the registration</param>
    /// <returns>What the control connection needs</returns>
    /// <exception cref="RegistrationException">The player cannot register</exception>
    internal async Task<ControlLease> ReserveControlAsync(HelloData hello, CancellationToken cancellation)
    {
        // The gate of the player first: a change of its output may hold it while the player answers
        PlayerGate gate = await this.EnterAsync(hello.PlayerId, cancellation);
        try
        {
            await this._registration.WaitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            this.Leave(hello.PlayerId, gate);
            throw;
        }
        try
        {
            Entry? replaced = null;
            Link? lost = null;
            ControlLease? resumed = null;
            lock (this._state)
            {
                if (this._byPlayer.TryGetValue(hello.PlayerId, out Entry? existing))
                {
                    bool owned = hello.Resume is SessionResume resume && SameToken(existing.ResumeToken, resume.Token);
                    if (owned && existing.Handle is not null)
                    {
                        lock (existing.Flow.Gate)
                        {
                            if (existing.Flow.AcceptsResume(hello.Resume!))
                            {
                                // What the player declares may have changed while its link was down; a player LuxDSP
                                // configures declares nothing until its configuration applies, and keeps what it had
                                if (hello.Capabilities is Capabilities declared)
                                {
                                    existing.Flow.Capabilities = declared;
                                    existing.Capabilities = declared;
                                }
                                if (hello.Info.Device is not null)
                                    existing.Info = hello.Info;
                                // A player that rejected its configuration still declares the output it had
                                if (existing.Reason?.Kind != StateReasonKind.Rejected)
                                {
                                    existing.CapabilitiesDeclared |= hello.Capabilities is not null;
                                    existing.InfoDeclared |= hello.Info.Device is not null;
                                    existing.Promote();
                                }
                                existing.Handle.Suspend();
                                lost = existing.Link;
                                resumed = this.Resume(existing, hello.Resume!);
                            }
                        }
                    }
                    if (resumed is null)
                    {
                        if (!owned && existing.Client != hello.Client)
                            throw RegistrationException.Duplicate();
                        this._byPlayer.Remove(hello.PlayerId);
                        this._bySession.Remove(existing.Session);
                        this.PublishLifecycle();
                        replaced = existing;
                    }
                }
            }
            if (lost is not null)
            {
                lost.Close();
                lock (this._state)
                {
                    this.PublishLifecycle();
                }
                LogSessionResumed(this._logger, hello.PlayerId);
                return resumed!;
            }
            replaced?.Close();

            lock (this._state)
            {
                int pending = 0;
                foreach (Entry entry in this._byPlayer.Values)
                {
                    if (!entry.Active)
                        pending++;
                }
                if (pending >= MaxPending || this._byPlayer.Count >= MaxActive)
                    throw RegistrationException.Full();
            }

            byte[] mac = new byte[6];
            if (PlayerId.DerivePlayerMac(hello.PlayerId, mac) is not null)
                throw RegistrationException.Collision();
            StoredRegistration stored = await this.PersistIdentityAsync(hello, mac, cancellation);
            CancellationTokenSource cancel = new CancellationTokenSource();

            // The gate keeps other registrations, the only insertions, out until the end: the checks above still hold
            lock (this._state)
            {
                return this.AddEntry(hello, mac, stored, cancel);
            }
        }
        finally
        {
            this._registration.Release();
            this.Leave(hello.PlayerId, gate);
        }
    }

    /// <summary>
    /// Takes the gate of <paramref name="playerId"/>, waiting for the registration or the change that holds it
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the wait</param>
    /// <returns>The gate, to give back with <see cref="Leave"/></returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> fired</exception>
    private async Task<PlayerGate> EnterAsync(string playerId, CancellationToken cancellation)
    {
        PlayerGate? gate;
        lock (this._gates)
        {
            if (!this._gates.TryGetValue(playerId, out gate))
            {
                gate = new PlayerGate();
                this._gates.Add(playerId, gate);
            }
            gate.Users++;
        }
        try
        {
            await gate.Semaphore.WaitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            lock (this._gates)
            {
                if (--gate.Users == 0)
                    this._gates.Remove(playerId);
            }
            throw;
        }
        return gate;
    }

    /// <summary>
    /// Gives back the gate of <paramref name="playerId"/>; the last user removes it
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="gate">The gate taken with <see cref="EnterAsync"/></param>
    private void Leave(string playerId, PlayerGate gate)
    {
        gate.Semaphore.Release();
        lock (this._gates)
        {
            if (--gate.Users == 0)
                this._gates.Remove(playerId);
        }
    }

    /// <summary>
    /// Records a player refused for its protocol version, in place of an earlier refusal of the same player; beyond
    /// <see cref="MaxRejected"/> the oldest refusal is dropped
    /// </summary>
    /// <param name="rejected">The refused player</param>
    internal void RecordRejected(RejectedPlayer rejected)
    {
        lock (this._state)
        {
            this._rejected.RemoveAll(earlier => earlier.Id == rejected.Id);
            this._rejected.Insert(0, rejected);
            if (this._rejected.Count > MaxRejected)
                this._rejected.RemoveAt(MaxRejected);
            this._changes.Publish(0);
        }
    }

    /// <summary>
    /// Attaches the audio connection of the session that <paramref name="token"/> belongs to, which makes the player
    /// active and drops its refusal for the protocol version. Returns whether it did, and why it could not.
    /// </summary>
    /// <param name="session">The session the audio connection names</param>
    /// <param name="token">The token it presents</param>
    /// <param name="audio">The queue towards the audio connection</param>
    /// <param name="address">The address of the audio connection, as text</param>
    /// <param name="lease">What the audio connection needs, when attached</param>
    /// <param name="error">Why the connection could not be attached</param>
    /// <returns>Whether the audio connection was attached</returns>
    internal bool TryAttachAudio(
        SessionId session,
        AudioToken token,
        AudioQueue audio,
        string address,
        [NotNullWhen(true)] out AudioLease? lease,
        out AttachError error)
    {
        lease = null;
        error = AttachError.InvalidToken;
        lock (this._state)
        {
            if (!this._bySession.TryGetValue(session, out string? playerId) || !this._byPlayer.TryGetValue(playerId, out Entry? entry))
            {
                LogUnknownSession(this._logger);
                return false;
            }
            Link link = entry.Link;
            if (link.AudioToken is not AudioToken expected || !SameToken(expected, token))
            {
                LogTokenMismatch(this._logger, playerId);
                return false;
            }
            error = AttachError.QueueFull;
            if (!audio.TryReserve())
                return false;
            audio.Write(new AudioOutbound(new ControlMessage.AudioAttached { Session = session }, default, null, 0));
            if (!link.Control.Writer.TryWrite(new ControlMessage.SessionReady { Session = session }))
                return false;
            // A player LuxDSP configures takes its saved configuration first, at every new session and at a resume that
            // finds it not yet applied; any other resumed session keeps the one it plays with
            if (entry.State == PlayerState.Applying)
            {
                ulong request = ++this._lastRequest;
                entry.Requests.Add(request, new PendingRequest(new TaskCompletionSource<ControlMessage>(), null));
                if (!link.Control.Writer.TryWrite(new ControlMessage.SetOutputConfig { Session = session, RequestId = new WireU64(request), Config = entry.Output!.Config }))
                    return false;
            }
            // The player takes its saved level once its session is ready
            if (!link.Control.Writer.TryWrite(this.LevelRequest(entry)))
                return false;
            if (entry.Handle is PlayerHandle handle)
            {
                lock (entry.Flow.Gate)
                {
                    // The resumed player learns what it may have missed, then the session sends again
                    handle.Attach(link.Control.Writer, audio);
                    entry.Flow.Suspended = false;
                    if (entry.Resume is SessionResume resume && !entry.Flow.Restate(resume, link.Control.Writer, audio))
                        return false;
                }
                entry.Resume = null;
                // The grace ends once the resumed player is attached again
                entry.Expiry?.Cancel();
                entry.Expiry = null;
                this._changes.Publish(0);
            }
            else
            {
                entry.Handle = new PlayerHandle(session, link.Control.Writer, audio, entry.Events, entry.Flow, entry.Cancel, this._logger);
            }
            link.AudioToken = null;
            entry.AudioAddress = address;
            link.Ready.TrySetResult();
            this._rejected.RemoveAll(rejected => rejected.Id == playerId);
            this.PublishLifecycle();
            lease = new AudioLease(playerId, entry.Generation, link.Number, link.Cancel.Token, entry.Flow);
            return true;
        }
    }

    /// <summary>
    /// Ends the connections of a session once one of them ends, unless the player has already resumed the session on
    /// new ones. A player that never had its audio attached, whose session was ended, or that broke the protocol, is
    /// removed; otherwise its session is suspended for <paramref name="grace"/>, and removed when the player does not
    /// resume it in time.
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The session</param>
    /// <param name="connection">The connections that ended</param>
    /// <param name="ends">The player broke the protocol, failed for good or left: the session ends</param>
    /// <param name="grace">How long the session waits for the player to resume it</param>
    internal void Release(string playerId, ulong generation, ulong connection, bool ends, TimeSpan grace)
    {
        Entry? entry;
        Link? lost = null;
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out entry) || entry.Generation != generation || entry.Link.Number != connection)
                return;
            if (!ends && entry.Handle is PlayerHandle handle && !entry.Cancel.IsCancellationRequested)
            {
                lock (entry.Flow.Gate)
                {
                    handle.Suspend();
                }
                // The other connection of the pair, or the connections a resumed player lost before its audio
                // attached, started the grace already
                if (entry.Expiry is null)
                {
                    CancellationTokenSource expiry = new CancellationTokenSource();
                    entry.Expiry = expiry;
                    _ = this.ExpireAsync(playerId, generation, expiry.Token, grace);
                    this._changes.Publish(0);
                    LogSessionSuspended(this._logger, playerId);
                }
                lost = entry.Link;
            }
        }
        if (lost is null)
        {
            this.DisconnectIfGeneration(playerId, generation);
            return;
        }
        lost.Close();
    }

    /// <summary>
    /// Removes the session of a player that did not resume it within the grace
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The session</param>
    /// <param name="expiry">Cancelled when the player resumes, or the session ends</param>
    /// <param name="grace">How long the session waits</param>
    private async Task ExpireAsync(string playerId, ulong generation, CancellationToken expiry, TimeSpan grace)
    {
        await Task.Delay(grace, expiry).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        if (this.DisconnectIfGeneration(playerId, generation, expiry))
            LogSessionExpired(this._logger, playerId);
    }

    /// <summary>
    /// Takes a suspended or live session back for a player that resumes it, on new connections; under the locks of the
    /// registry and of the flow, with the flow suspended. The grace of a suspended session runs until the audio
    /// connection attaches
    /// </summary>
    /// <param name="entry">The entry of the player</param>
    /// <param name="resume">What the player holds</param>
    /// <returns>What the new control connection needs</returns>
    private ControlLease Resume(Entry entry, SessionResume resume)
    {
        entry.Resume = resume;
        entry.Link = this.NewLink(entry.Cancel, entry.Link.Number + 1);
        return entry.Lease(resumed: true);
    }

    /// <summary>
    /// The connections of a session: a new audio token and control queue, ended with the session
    /// </summary>
    /// <param name="session">Ends the session</param>
    /// <param name="number">The number of the connections in the session</param>
    /// <returns>The connections</returns>
    private Link NewLink(CancellationTokenSource session, ulong number) => new Link
    {
        Number = number,
        AudioToken = new AudioToken(Random128()),
        Cancel = CancellationTokenSource.CreateLinkedTokenSource(session.Token),
        Control = Channel.CreateBounded<ControlMessage>(new BoundedChannelOptions(SendFlow.ControlQueue)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        }),
    };

    /// <summary>
    /// Whether two tokens are equal, compared in constant time so the time of a refusal tells nothing of the
    /// expected token
    /// </summary>
    /// <typeparam name="TToken">The kind of token</typeparam>
    /// <param name="expected">The token of the session</param>
    /// <param name="presented">The token the player presents</param>
    /// <returns>Whether they are equal</returns>
    private static bool SameToken<TToken>(TToken expected, TToken presented)
        where TToken : struct =>
        CryptographicOperations.FixedTimeEquals(
            MemoryMarshal.AsBytes(new ReadOnlySpan<TToken>(in expected)),
            MemoryMarshal.AsBytes(new ReadOnlySpan<TToken>(in presented)));

    /// <summary>
    /// Removes the player and cancels its connections, unless a newer connection of the same player has replaced it
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="generation">The session to remove</param>
    /// <param name="kept">Keeps the player once cancelled, checked under the lock</param>
    /// <returns>Whether the player was removed</returns>
    internal bool DisconnectIfGeneration(string playerId, ulong generation, CancellationToken kept = default)
    {
        Entry? entry;
        lock (this._state)
        {
            if (kept.IsCancellationRequested || !this._byPlayer.TryGetValue(playerId, out entry) || entry.Generation != generation)
                return false;
            this._byPlayer.Remove(playerId);
            this._bySession.Remove(entry.Session);
            this.PublishLifecycle();
        }
        entry.Close();
        return true;
    }

    /// <summary>
    /// Disconnects every player
    /// </summary>
    internal void Shutdown()
    {
        List<Entry> entries;
        lock (this._state)
        {
            this._bySession.Clear();
            entries = new List<Entry>(this._byPlayer.Values);
            this._byPlayer.Clear();
            this.PublishLifecycle();
        }
        foreach (Entry entry in entries)
            entry.Close();
    }

    /// <summary>
    /// Applies a message from the player to its session and forwards it to the subscribers of its events
    /// </summary>
    /// <param name="playerId">The player that sent the message</param>
    /// <param name="generation">The connection it came on</param>
    /// <param name="message">The message</param>
    /// <returns>What the control connection does after the message</returns>
    internal async ValueTask<InboundDisposition> HandleInboundAsync(string playerId, ulong generation, ControlMessage message)
    {
        InboundDisposition disposition = this.Apply(playerId, generation, message, out Entry? device, out PlayerLogBatch? lines);
        // The lines are kept outside the lock: they go to the log file
        if (lines is not null)
            this._playerLog(lines);
        // The device gains outlive the connection: they are stored once applied, outside the lock, and published only
        // once stored, so a source that confirms them cannot clear them before they are written. The flow holds them
        // from the instant they are published, so a session that opens meanwhile gets them once. Without a music server
        // a level has no gain, and nothing is stored
        if (device is not null && message is ControlMessage.DeviceVolumeChanged changed)
        {
            int? gain;
            lock (device.Flow.Gate)
            {
                gain = device.Flow.VolumeCurve?.GainForVolume(changed.NeutralVolume);
            }

            await device.Flow.VolumeWrites.WaitAsync();
            try
            {
                if (gain is int stored)
                    await this.PersistPendingVolumeAsync(playerId, stored, stored);
                lock (device.Flow.Gate)
                {
                    if (gain is int held)
                        device.Flow.PendingVolume = new PendingVolume(held, held, changed.NeutralVolume);
                    device.Flow.Recent.Record(message);
                    device.Events.Send(message);
                }
            }
            finally
            {
                device.Flow.VolumeWrites.Release();
            }
        }
        return disposition;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Inserts or updates the player's row and returns its saved profile, at its current revision, its conversion and
    /// its pending device gains
    /// </summary>
    /// <param name="hello">What the player declared</param>
    /// <param name="mac">The MAC derived from the player id</param>
    /// <param name="cancellation">Cancels the registration</param>
    /// <returns>The saved profile, at its current revision, the conversion and the pending device gains</returns>
    /// <exception cref="RegistrationException">The MAC belongs to another id, or the database failed</exception>
    private async Task<StoredRegistration> PersistIdentityAsync(HelloData hello, byte[] mac, CancellationToken cancellation)
    {
        try
        {
            StoredPlayer? stored = await this._store.RegisterAsync(hello.PlayerId, hello.Name, hello.ConfigSource == ConfigSource.Player, mac, cancellation);
            if (stored is null)
                throw RegistrationException.Collision();
            ProfileAssignment? profile = null;
            if (stored.ProfileId is not null)
            {
                profile = await this._store.ProfileAsync(stored.ProfileId, cancellation);
                if (profile is null)
                    throw RegistrationException.Storage(new InvalidOperationException("the assigned profile does not exist"));
            }
            return new StoredRegistration(stored.Name, profile, stored.Conversion, stored.PendingVolume, stored.LogLevel, stored.Output);
        }
        catch (SqliteException error)
        {
            throw RegistrationException.Storage(error);
        }
    }

    /// <summary>
    /// Adds the connection of a player whose identity is stored and returns its lease; under the lock
    /// </summary>
    /// <param name="hello">What the player declared</param>
    /// <param name="mac">The MAC derived from the player id</param>
    /// <param name="stored">The saved settings of the player</param>
    /// <param name="cancel">Fires when the player is removed</param>
    /// <returns>What the control connection needs</returns>
    /// <exception cref="RegistrationException">No session id or connection generation is left</exception>
    private ControlLease AddEntry(
        HelloData hello,
        byte[] mac,
        StoredRegistration stored,
        CancellationTokenSource cancel)
    {
        SessionId? session = null;
        for (int attempt = 0; attempt < SessionIdAttempts && session is null; attempt++)
        {
            SessionId candidate = new SessionId(Random128());
            if (!this._bySession.ContainsKey(candidate))
                session = candidate;
        }
        if (session is not SessionId assigned)
            throw RegistrationException.Random();
        if (this._nextGeneration == ulong.MaxValue)
            throw RegistrationException.GenerationExhausted();
        ulong generation = this._nextGeneration++;
        SendFlow flow = new SendFlow(assigned, hello.Capabilities ?? s_noFormats, new PlayerClock(hello.PlayerJiffies))
        {
            PendingVolume = stored.PendingVolume,
            VolumeCurve = this._volumeCurve(),
        };
        Entry entry = new Entry
        {
            Generation = generation,
            Session = assigned,
            ResumeToken = new ResumeToken(Random128()),
            Client = hello.Client,
            Link = this.NewLink(cancel, 0),
            Id = hello.PlayerId,
            Mac = new MacAddress(mac),
            // LuxDSP names the players it configures
            Name = hello.Name ?? stored.Name,
            SelfConfigured = hello.ConfigSource == ConfigSource.Player,
            Output = stored.Output,
            Info = hello.Info,
            Capabilities = hello.Capabilities,
            ControlAddress = hello.ControlAddress,
            Profile = stored.Profile,
            Conversion = stored.Conversion,
            LogLevel = stored.LogLevel,
            PlayerJiffies = hello.PlayerJiffies,
            Cancel = cancel,
            Events = new EventBroadcast(cancel.Token),
            Flow = flow,
        };
        if (!entry.SelfConfigured)
            entry.Enter(stored.Output is null ? PlayerState.ToActivate : PlayerState.Applying, null);
        this._bySession.Add(assigned, hello.PlayerId);
        this._byPlayer.Add(hello.PlayerId, entry);
        return entry.Lease(resumed: false);
    }

    /// <summary>
    /// Stores the device gains of the player that the source does not hold yet. The write always completes, so the
    /// store keeps the gains the memory holds.
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="left">The left gain to store; <see langword="null"/> with <paramref name="right"/> clears them</param>
    /// <param name="right">The right gain to store</param>
    private async Task PersistPendingVolumeAsync(string playerId, int? left, int? right)
    {
        try
        {
            await this._store.SetPendingVolumeAsync(playerId, left, right);
        }
        catch (SqliteException error)
        {
            LogPendingVolumeNotStored(this._logger, playerId, error.Message);
        }
    }

    /// <summary>
    /// The state change of <see cref="HandleInboundAsync"/>, under the lock that cannot span its awaits. A device
    /// volume is neither held nor published here: <paramref name="device"/> is then the entry whose flow holds it, and
    /// whose subscribers get it, once stored.
    /// </summary>
    /// <param name="playerId">The player that sent the message</param>
    /// <param name="generation">The connection it came on</param>
    /// <param name="message">The message</param>
    /// <param name="device">The entry of a device volume change to store and publish, otherwise <see langword="null"/></param>
    /// <param name="lines">The log lines of a <c>LogLines</c> to keep, otherwise <see langword="null"/></param>
    /// <returns>What the control connection does after the message</returns>
    private InboundDisposition Apply(string playerId, ulong generation, ControlMessage message, out Entry? device, out PlayerLogBatch? lines)
    {
        device = null;
        lines = null;
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out Entry? entry))
                return InboundDisposition.Disconnect;
            if (entry.Generation != generation || PlayerMessages.SessionOf(message) != entry.Session)
                return InboundDisposition.ProtocolViolation;
            if (message is ControlMessage.LogLines batch)
            {
                lines = Received(entry, batch);
                return InboundDisposition.Keep;
            }
            // The level is saved and sent again at every connection: its confirmation changes nothing
            if (message is ControlMessage.LogLevelApplied)
                return InboundDisposition.Keep;
            switch (message)
            {
                case ControlMessage.Devices devices:
                    entry.Devices = devices;
                    Answer(entry, devices.RequestId, message);
                    return InboundDisposition.Keep;
                case ControlMessage.DeviceQueried queried:
                    entry.Read = queried;
                    Answer(entry, queried.RequestId, message);
                    return InboundDisposition.Keep;
                case ControlMessage.OutputConfigApplied applied:
                    this.ConfigAnswered(entry, applied);
                    return InboundDisposition.Keep;
                case ControlMessage.DeviceAbsent when !entry.SelfConfigured:
                    entry.Enter(PlayerState.ToConfigure, new StateReason(StateReasonKind.DeviceNotFound, null, null));
                    this.PublishLifecycle();
                    return InboundDisposition.Keep;
                case ControlMessage.DeviceAbsent:
                    return InboundDisposition.Keep;
            }

            InboundDisposition? refused = ApplyToSession(entry, message);
            if (refused.HasValue)
                return refused.Value;
            if (message is ControlMessage.DeviceVolumeChanged)
            {
                device = entry;
                return InboundDisposition.Keep;
            }
            entry.Events.Send(message);
            if (message is ControlMessage.Error error && error.Fatal)
                return InboundDisposition.Disconnect;
            // What the player declares decides the chain of the playing track
            if (message is ControlMessage.CapabilitiesChanged || message is ControlMessage.PlayerInfoChanged)
                this.PublishLifecycle();
            return InboundDisposition.Keep;
        }
    }

    /// <summary>
    /// Applies a message to the entry and to the flow of its session; under the lock
    /// </summary>
    /// <param name="entry">The entry of the player that sent the message</param>
    /// <param name="message">The message</param>
    /// <returns><see langword="null"/> when the message applies, otherwise why it is refused</returns>
    private static InboundDisposition? ApplyToSession(Entry entry, ControlMessage message)
    {
        SendFlow flow = entry.Flow;
        HandleError? error;
        switch (message)
        {
            case ControlMessage.CapabilitiesChanged changed:
                entry.Capabilities = changed.Capabilities;
                lock (flow.Gate)
                {
                    flow.Capabilities = changed.Capabilities;
                }
                entry.CapabilitiesDeclared = true;
                entry.Promote();
                return null;
            case ControlMessage.PlayerInfoChanged changed:
                entry.Info = changed.Info;
                entry.InfoDeclared = true;
                entry.Promote();
                return null;
            case ControlMessage.Credit credit:
                lock (flow.Gate)
                {
                    error = flow.GrantCredit(credit.Epoch, credit.TotalGrantedBytes);
                }
                break;
            case ControlMessage.Flushed flushed:
                lock (flow.Gate)
                {
                    if (!flow.CompleteTerminal(flushed.Epoch.Value, TerminalKind.Flush))
                        return InboundDisposition.IgnoredStale;
                    flow.Recent.Record(message);
                }
                return null;
            case ControlMessage.Stopped stopped:
                lock (flow.Gate)
                {
                    if (!flow.CompleteTerminal(stopped.Epoch.Value, TerminalKind.Stop))
                        return InboundDisposition.IgnoredStale;
                    flow.Recent.Record(message);
                }
                return null;
            case ControlMessage.PrepareFailed failed:
                lock (flow.Gate)
                {
                    error = flow.FailPrepare(failed.Epoch);
                }
                break;
            case ControlMessage.Prepared prepared:
                lock (flow.Gate)
                {
                    error = flow.AcceptPrepared(prepared.Epoch, prepared.Format, prepared.LatencyUnits);
                    if (error is null)
                        entry.OutputDevice = new OpenedOutput(prepared.Epoch.Value, prepared.Output);
                }
                break;
            case ControlMessage.PlaybackStatus status:
                lock (flow.Gate)
                {
                    if (!flow.AcceptsStatusEpoch(status.Epoch))
                        return InboundDisposition.IgnoredStale;
                    flow.Clock.Record(status.PlayerJiffies);
                    flow.Recent.Record(message);
                }
                entry.PlayerJiffies = status.PlayerJiffies;
                return null;
            case ControlMessage.VolumeApplied applied:
                lock (flow.Gate)
                {
                    if (!flow.AcceptsStatusEpoch(applied.Epoch))
                        return InboundDisposition.IgnoredStale;
                }
                entry.Volume = new AppliedVolume(applied.LeftGainQ16_16, applied.RightGainQ16_16, applied.Device, applied.PlayerSilence);
                return null;
            case ControlMessage.DeviceVolumeChanged changed:
                lock (flow.Gate)
                {
                    if (flow.VolumeCurve is VolumeCurve curve)
                    {
                        int gain = curve.GainForVolume(changed.NeutralVolume);
                        entry.Volume = new AppliedVolume(gain, gain, changed.Device, entry.Volume?.PlayerSilence ?? false);
                    }
                }
                return null;
            case ControlMessage.ControlResult result:
                lock (flow.Gate)
                {
                    error = flow.AcceptControlResult(result.Epoch, result.CommandId, result.Phase);
                    if (error is null)
                        flow.Recent.Record(message);
                }
                break;
            case ControlMessage.ClockStatus clock:
                entry.PlayerJiffies = clock.PlayerJiffies;
                lock (flow.Gate)
                {
                    flow.Clock.Record(clock.PlayerJiffies);
                }
                return null;
            case ControlMessage.Error remote:
                lock (flow.Gate)
                {
                    if (!flow.AcceptsAnyEpoch(remote.Epoch))
                        return InboundDisposition.IgnoredStale;
                }
                return null;
            default:
                return null;
        }

        // A flow that refuses a message of an epoch or a command no longer current ignores it; any other refusal breaks
        // the state of the session
        switch (error)
        {
            case null:
                return null;
            case HandleError.StaleEpoch:
            case HandleError.StaleCommand:
                return InboundDisposition.IgnoredStale;
            default:
                return InboundDisposition.ProtocolViolation;
        }
    }

    /// <summary>
    /// Sends a request to a connected player and waits for its answer, for at most <see cref="s_requestTimeout"/>.
    /// The request is checked against the protocol before it is queued, so a request that breaks it never reaches the
    /// connection
    /// </summary>
    /// <typeparam name="TAnswer">The message that answers the request</typeparam>
    /// <param name="playerId">The player</param>
    /// <param name="request">The request, from the session and the request id</param>
    /// <param name="draft">The name and the configuration a <c>SetOutputConfig</c> carries</param>
    /// <param name="cancellation">Cancels the wait</param>
    /// <returns>The answer</returns>
    /// <exception cref="EngineError">
    /// <c>player_disconnected</c>, <c>player_not_answering</c> or <c>invalid_request</c>
    /// </exception>
    private async Task<TAnswer> RequestAsync<TAnswer>(
        string playerId,
        Func<SessionId, WireU64, ControlMessage> request,
        OutputDraft? draft,
        CancellationToken cancellation)
        where TAnswer : ControlMessage
    {
        TaskCompletionSource<ControlMessage> answer = new TaskCompletionSource<ControlMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong id;
        Entry? entry;
        CancellationToken lost;
        lock (this._state)
        {
            if (!this._byPlayer.TryGetValue(playerId, out entry) || !entry.Active || entry.Expiry is not null)
                throw EngineError.Conflict(PlayerDisconnected);
            id = ++this._lastRequest;
            ControlMessage message = request(entry.Session, new WireU64(id));
            try
            {
                new FrameWriter().WriteControl(message, new ArrayBufferWriter<byte>());
            }
            catch (ProtocolException)
            {
                throw EngineError.BadRequest(new ErrorParameter("field", "config"));
            }
            entry.Requests.Add(id, new PendingRequest(answer, draft));
            if (!entry.Link.Control.Writer.TryWrite(message))
            {
                entry.Requests.Remove(id);
                throw EngineError.Conflict(PlayerDisconnected);
            }
            lost = entry.Link.Cancel.Token;
        }
        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lost);
        try
        {
            return (TAnswer)await answer.Task.WaitAsync(s_requestTimeout, wait.Token);
        }
        catch (TimeoutException)
        {
            throw EngineError.Conflict("player_not_answering");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw EngineError.Conflict(PlayerDisconnected);
        }
        finally
        {
            lock (this._state)
            {
                entry.Requests.Remove(id);
            }
        }
    }

    /// <summary>
    /// Completes the request <paramref name="requestId"/> of the entry with <paramref name="message"/>; an answer to no
    /// open request is dropped. Under the lock
    /// </summary>
    /// <param name="entry">The entry of the player that answered</param>
    /// <param name="requestId">The request the answer names</param>
    /// <param name="message">The answer</param>
    private static void Answer(Entry entry, WireU64 requestId, ControlMessage message)
    {
        if (entry.Requests.Remove(requestId.Value, out PendingRequest? pending))
            pending.Answer.TrySetResult(message);
    }

    /// <summary>
    /// Applies the answer of the player to a <c>SetOutputConfig</c>: a configuration applied waits for the
    /// declaration of the player, and one whose device is missing makes the player to configure. A rejection at the
    /// start of the session makes the player to configure too; a rejected change leaves the player as it was. Under the
    /// lock
    /// </summary>
    /// <param name="entry">The entry of the player that answered</param>
    /// <param name="applied">The answer</param>
    private void ConfigAnswered(Entry entry, ControlMessage.OutputConfigApplied applied)
    {
        if (!entry.Requests.Remove(applied.RequestId.Value, out PendingRequest? pending))
            return;
        OutputDraft? draft = pending.Draft;
        if (draft is not null && applied.Result != ConfigResult.Rejected)
        {
            entry.Name = draft.Name;
            entry.Output = draft.Output;
        }
        switch (applied.Result)
        {
            case ConfigResult.Applied:
                entry.Enter(PlayerState.Applying, null);
                entry.ConfigApplied = true;
                break;
            case ConfigResult.DeviceAbsent:
                entry.Enter(PlayerState.ToConfigure, new StateReason(StateReasonKind.DeviceNotFound, null, null));
                break;
            default:
                if (draft is null)
                    entry.Enter(PlayerState.ToConfigure, new StateReason(StateReasonKind.Rejected, applied.Code, applied.Message));
                break;
        }
        pending.Answer.TrySetResult(applied);
        this.PublishLifecycle();
    }

    /// <summary>
    /// The lines of <paramref name="batch"/> timed on the wall clock of the server: the player clock and the wall clock
    /// are read at its arrival, and a line is as old as the player clock says. A line up to a second ahead of the
    /// estimate of the player clock counts as the arrival. Under the lock
    /// </summary>
    /// <param name="entry">The entry of the player that sent the batch</param>
    /// <param name="batch">The batch</param>
    /// <returns>The lines to keep</returns>
    private static PlayerLogBatch Received(Entry entry, ControlMessage.LogLines batch)
    {
        uint jiffies;
        lock (entry.Flow.Gate)
        {
            jiffies = entry.Flow.Clock.Now();
        }
        ulong unixMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        List<ReceivedLogLine> lines = new List<ReceivedLogLine>(batch.Lines.Count);
        foreach (LogLine line in batch.Lines)
        {
            uint age = unchecked(jiffies - line.PlayerJiffies);
            if (age > uint.MaxValue - 1000)
                age = 0;
            lines.Add(new ReceivedLogLine(line.PlayerJiffies, unixMs > age ? unixMs - age : 0, line.Level, line.Component, line.Message));
        }
        return new PlayerLogBatch(entry.Id, batch.Dropped.Value, lines);
    }

    /// <summary>
    /// The <c>SetLogLevel</c> of the saved level of <paramref name="entry"/>; under the lock
    /// </summary>
    /// <param name="entry">The entry of the player</param>
    /// <returns>The message</returns>
    private ControlMessage.SetLogLevel LevelRequest(Entry entry) =>
        new ControlMessage.SetLogLevel { Session = entry.Session, RequestId = new WireU64(++this._lastRequest), Level = entry.LogLevel };

    /// <summary>
    /// An active player as the API shows it; under the lock
    /// </summary>
    /// <param name="entry">The entry of the player</param>
    /// <param name="chainBackend">The backend the conversion is checked for</param>
    /// <returns>The player as the API shows it</returns>
    private static PlayerPresence PresenceOf(Entry entry, ChainBackend chainBackend)
    {
        DsdCause? dsdCause = Conversions.DsdCauseOf(entry.Info, entry.Capabilities);
        List<Issue> issues = entry.Capabilities is Capabilities capabilities ? Conversions.Validate(entry.Conversion, capabilities, chainBackend) : [];
        Issue.ExplainDsd(issues, dsdCause);

        // The output belongs to the path only when the player opened it for the epoch of the path
        SignalPathPresence? path = entry.SignalPath;
        OutputDevice? output = null;
        if (path is not null)
        {
            if (entry.OutputDevice is not null && entry.OutputDevice.Epoch == path.Epoch && entry.Info.Device is DeviceInfo device)
            {
                output = entry.OutputDevice.Device;
                path = path with { Steps = [.. path.Steps, .. SignalPaths.PlayerSteps(device, output, entry.Volume, path.Output)] };
            }
            path = path with { Live = path.LiveOf(path.Steps) };
        }

        ProfileRevisionPresence? profileRevision = null;
        if (entry.Profile is not null)
            profileRevision = new ProfileRevisionPresence(entry.Profile.Revision, entry.ProfileApplied ? entry.Profile.Revision : null);
        return new PlayerPresence(
            entry.Id,
            entry.Name,
            entry.State,
            entry.Reason,
            entry.Profile?.Id,
            new ConversionPresence(entry.Conversion.BitPerfect, issues),
            entry.Info,
            new PlayerAddresses(entry.ControlAddress, entry.AudioAddress),
            entry.Capabilities,
            dsdCause,
            output,
            entry.Playback,
            new SourcePresence(entry.SourceConnected, entry.SourceError, entry.VolumeError),
            profileRevision,
            path,
            entry.CapacityWait,
            entry.PlayerJiffies,
            entry.Expiry is not null);
    }

    /// <summary>
    /// Bumps the lifecycle revision and publishes the active players; under the lock
    /// </summary>
    private void PublishLifecycle()
    {
        if (this._lifecycleRevision != ulong.MaxValue)
            this._lifecycleRevision++;
        if (this._profilesRevision != ulong.MaxValue)
            this._profilesRevision++;
        List<ActivePlayer> players = new List<ActivePlayer>();
        // The music servers take a player that configures itself, or one LuxDSP configured once it declares its formats
        foreach (Entry entry in this._byPlayer.Values)
        {
            if (entry.Handle is not null && (entry.SelfConfigured || entry.State == PlayerState.Active))
                players.Add(new ActivePlayer(entry.Identity, entry.Generation, entry.Handle));
        }
        players.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        this.Lifecycle.Publish(new RegistrySnapshot(this._lifecycleRevision, players));
    }

    /// <summary>
    /// 16 random bytes of the operating system
    /// </summary>
    /// <returns>The 16 bytes</returns>
    /// <exception cref="RegistrationException">The operating system gave none</exception>
    private static byte[] Random128()
    {
        try
        {
            return RandomNumberGenerator.GetBytes(16);
        }
        catch (CryptographicException)
        {
            throw RegistrationException.Random();
        }
    }

    /// <summary>
    /// Logs that a profile change reached the players it is assigned to
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="profileId">The profile</param>
    /// <param name="revision">Its new revision; <see langword="null"/> when it is removed</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Debug, Message = "assigned profile revision changed profile_id={ProfileId} revision={Revision}")]
    private static partial void LogProfileRevisionChanged(ILogger logger, string profileId, long? revision);

    /// <summary>
    /// Logs that the device gains of a player could not be stored
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "pending device volume not stored player_id={PlayerId} error={Error}")]
    private static partial void LogPendingVolumeNotStored(ILogger logger, string playerId, string error);

    /// <summary>
    /// Logs an audio connection for a session the registry does not hold
    /// </summary>
    /// <param name="logger">The log</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "audio attachment referenced an unknown session")]
    private static partial void LogUnknownSession(ILogger logger);

    /// <summary>
    /// Logs that a player lost its connections and its session waits for it
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "player session suspended player_id={PlayerId}")]
    private static partial void LogSessionSuspended(ILogger logger, string playerId);

    /// <summary>
    /// Logs that a player took its session back
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "player session resumed player_id={PlayerId}")]
    private static partial void LogSessionResumed(ILogger logger, string playerId);

    /// <summary>
    /// Logs that a player did not resume its session in time
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "player session expired player_id={PlayerId}")]
    private static partial void LogSessionExpired(ILogger logger, string playerId);

    /// <summary>
    /// Logs an audio connection whose token does not match its session
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "audio attachment token did not match pending session player_id={PlayerId}")]
    private static partial void LogTokenMismatch(ILogger logger, string playerId);

    /// <summary>
    /// Logs a log level saved for a connected player that its full control queue did not take; the player gets it at
    /// its next connection
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "log level saved but not sent, the control queue is full player_id={PlayerId}")]
    private static partial void LogLevelNotSent(ILogger logger, string playerId);

    /// <summary>
    /// Logs a profile assigned to a player, or cleared
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="profileId">The profile; <c>none</c> when cleared</param>
    /// <param name="revision">The revision of the profile; 0 when cleared</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "profile assigned player_id={PlayerId} profile_id={ProfileId} revision={Revision}")]
    private static partial void LogProfileAssigned(ILogger logger, string playerId, string profileId, long revision);

    #endregion

    #region Properties

    /// <summary>
    /// The active players, published at every change of the set
    /// </summary>
    internal Watch<RegistrySnapshot> Lifecycle { get; } = new Watch<RegistrySnapshot>(new RegistrySnapshot(0, []));

    /// <summary>
    /// The revision of the profile list; it grows with every profile change and every lifecycle change
    /// </summary>
    public ulong ProfilesRevision
    {
        get
        {
            lock (this._state)
            {
                return this._profilesRevision;
            }
        }
    }

    /// <summary>
    /// The streams measure the envelope of their tracks
    /// </summary>
    public bool Waveforms
    {
        get => Volatile.Read(ref this._waveforms);
        set => Volatile.Write(ref this._waveforms, value);
    }

    /// <summary>
    /// Grows when players connect or leave, change what they declare, when a signal path or a playback state changes,
    /// or when a player is refused for its protocol version
    /// </summary>
    public ulong PresenceVersion => this.Lifecycle.Current.Version + this._changes.Current.Version;

    #endregion

    #region Nested classes

    /// <summary>
    /// The saved settings a registering player starts from
    /// </summary>
    /// <param name="Name">The name of the player; <see langword="null"/> for a player LuxDSP has not named yet</param>
    /// <param name="Profile">The assigned profile, at its current revision</param>
    /// <param name="Conversion">The saved conversion</param>
    /// <param name="PendingVolume">The device gains the source did not hold when the player left</param>
    /// <param name="LogLevel">The log level the player runs at</param>
    /// <param name="Output">The saved output configuration; <see langword="null"/> until LuxDSP configures the player</param>
    private sealed record StoredRegistration(
        string? Name,
        ProfileAssignment? Profile,
        PlayerConversion Conversion,
        PendingVolume? PendingVolume,
        LogLevel LogLevel,
        SavedOutput? Output);

    /// <summary>
    /// The output a player opened for an epoch
    /// </summary>
    /// <param name="Epoch">The epoch</param>
    /// <param name="Device">The output</param>
    private sealed record OpenedOutput(ulong Epoch, OutputDevice Device);

    /// <summary>
    /// The gate of one player, with the registrations and changes that hold it or wait for it
    /// </summary>
    private sealed class PlayerGate
    {
        /// <summary>
        /// One holder at a time
        /// </summary>
        public SemaphoreSlim Semaphore { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// The holder and the waiters, under the lock of the gates
        /// </summary>
        public int Users { get; set; }
    }

    /// <summary>
    /// A request sent to a player that waits for its answer
    /// </summary>
    /// <param name="Answer">Completes with the answer</param>
    /// <param name="Draft">The name and the configuration a <c>SetOutputConfig</c> from the API carries</param>
    private sealed record PendingRequest(TaskCompletionSource<ControlMessage> Answer, OutputDraft? Draft);

    /// <summary>
    /// A registered connection and what the API shows of it
    /// </summary>
    private sealed class Entry
    {
        #region Public methods

        /// <summary>
        /// Moves the player to <paramref name="state"/>: the answer and the declaration of the player count again from
        /// there
        /// </summary>
        /// <param name="state">The new state</param>
        /// <param name="reason">Why the player is <see cref="PlayerState.ToConfigure"/></param>
        public void Enter(PlayerState state, StateReason? reason)
        {
            this.State = state;
            this.Reason = reason;
            this.ConfigApplied = false;
            this.CapabilitiesDeclared = false;
            this.InfoDeclared = false;
        }

        /// <summary>
        /// Makes the player active once it declared its formats and its information after applying its configuration,
        /// or while it is to configure: a player declares only the configuration it plays with, so its device came back
        /// or opened
        /// </summary>
        public void Promote()
        {
            if (((this.State == PlayerState.Applying && this.ConfigApplied) || this.State == PlayerState.ToConfigure)
                && this.CapabilitiesDeclared && this.InfoDeclared)
                this.Enter(PlayerState.Active, null);
        }

        /// <summary>
        /// Ends the connections and the waits on them; outside the registry lock
        /// </summary>
        public void Close()
        {
            this.Cancel.Cancel();
            this.Expiry?.Cancel();
            this.Link.Close();
            this.Handle?.CloseAudio();
        }

        /// <summary>
        /// What the control connection of the current connections needs
        /// </summary>
        /// <param name="resumed">The player resumed the session</param>
        /// <returns>The lease</returns>
        public ControlLease Lease(bool resumed) => new ControlLease(
            this.Id,
            this.Generation,
            this.Link.Number,
            this.Session,
            this.Link.AudioToken!.Value,
            this.ResumeToken,
            resumed,
            this.Link.Cancel.Token,
            this.Link.Ready.Task,
            this.Link.Control.Writer,
            this.Link.Control.Reader);

        #endregion

        #region Properties

        /// <summary>
        /// Distinguishes this connection from earlier ones of the same player
        /// </summary>
        public required ulong Generation { get; init; }

        /// <summary>
        /// The session of the connection
        /// </summary>
        public required SessionId Session { get; init; }

        /// <summary>
        /// The token a resume of the session presents
        /// </summary>
        public required ResumeToken ResumeToken { get; init; }

        /// <summary>
        /// Who opened the session: the home network, or a device logged in through the proxy
        /// </summary>
        public required string Client { get; init; }

        /// <summary>
        /// The current connections of the session
        /// </summary>
        public required Link Link { get; set; }

        /// <summary>
        /// What the player that resumed the session holds, until its audio connection attaches
        /// </summary>
        public SessionResume? Resume { get; set; }

        /// <summary>
        /// Ends the wait of a suspended session for its player
        /// </summary>
        public CancellationTokenSource? Expiry { get; set; }

        /// <summary>
        /// The player as the sources know it, with the MAC address derived from its id; only a named player reaches
        /// them
        /// </summary>
        public PlayerIdentity Identity => new PlayerIdentity(this.Id, this.Name!, this.Mac, this.SelfConfigured);

        /// <summary>
        /// The player id
        /// </summary>
        public required string Id { get; init; }

        /// <summary>
        /// The MAC address derived from the player id
        /// </summary>
        public required MacAddress Mac { get; init; }

        /// <summary>
        /// The name the player declared when it configures itself, the one LuxDSP gave it otherwise;
        /// <see langword="null"/> until LuxDSP gives one
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// The player configures its output itself
        /// </summary>
        public required bool SelfConfigured { get; init; }

        /// <summary>
        /// The saved output configuration of a player LuxDSP configures, or the one it took in the session
        /// </summary>
        public SavedOutput? Output { get; set; }

        /// <summary>
        /// Who configures the player and where its configuration stands
        /// </summary>
        public PlayerState State { get; private set; } = PlayerState.SelfConfigured;

        /// <summary>
        /// Why the player is <see cref="PlayerState.ToConfigure"/>
        /// </summary>
        public StateReason? Reason { get; private set; }

        /// <summary>
        /// The player applied the configuration of <see cref="PlayerState.Applying"/>
        /// </summary>
        public bool ConfigApplied { get; set; }

        /// <summary>
        /// The player declared its formats since the last change of <see cref="State"/>
        /// </summary>
        public bool CapabilitiesDeclared { get; set; }

        /// <summary>
        /// The player declared its information since the last change of <see cref="State"/>
        /// </summary>
        public bool InfoDeclared { get; set; }

        /// <summary>
        /// The requests sent to the player that wait for its answer, by request id
        /// </summary>
        public Dictionary<ulong, PendingRequest> Requests { get; } = [];

        /// <summary>
        /// The last device list the player gave in the session
        /// </summary>
        public ControlMessage.Devices? Devices { get; set; }

        /// <summary>
        /// The last device read the player gave in the session
        /// </summary>
        public ControlMessage.DeviceQueried? Read { get; set; }

        /// <summary>
        /// The player information of its <c>Hello</c>, or of its last <c>PlayerInfoChanged</c>
        /// </summary>
        public required PlayerInfo Info { get; set; }

        /// <summary>
        /// The formats the player accepts now; <see langword="null"/> until it declares them
        /// </summary>
        public required Capabilities? Capabilities { get; set; }

        /// <summary>
        /// The address of the control connection, as text
        /// </summary>
        public required string ControlAddress { get; init; }

        /// <summary>
        /// The address of the audio connection, as text; <see langword="null"/> until it is attached
        /// </summary>
        public string? AudioAddress { get; set; }

        /// <summary>
        /// The assigned profile, at the revision the registry last read
        /// </summary>
        public ProfileAssignment? Profile { get; set; }

        /// <summary>
        /// The saved conversion
        /// </summary>
        public required PlayerConversion Conversion { get; set; }

        /// <summary>
        /// The last playback status
        /// </summary>
        public PlaybackPresence? Playback { get; set; }

        /// <summary>
        /// The session with the player's music server is open
        /// </summary>
        public bool SourceConnected { get; set; }

        /// <summary>
        /// Why the session with the music server is not open
        /// </summary>
        public string? SourceError { get; set; }

        /// <summary>
        /// Why the source did not take the volume set on the player's device
        /// </summary>
        public string? VolumeError { get; set; }

        /// <summary>
        /// The path of the playing epoch
        /// </summary>
        public SignalPathPresence? SignalPath { get; set; }

        /// <summary>
        /// The last track was prepared with the assigned profile revision
        /// </summary>
        public bool ProfileApplied { get; set; }

        /// <summary>
        /// The output the player opened for an epoch
        /// </summary>
        public OpenedOutput? OutputDevice { get; set; }

        /// <summary>
        /// The volume the player last applied
        /// </summary>
        public AppliedVolume? Volume { get; set; }

        /// <summary>
        /// The player waits for a free pipeline
        /// </summary>
        public bool CapacityWait { get; set; }

        /// <summary>
        /// The latest reading of the player's clock
        /// </summary>
        public uint PlayerJiffies { get; set; }

        /// <summary>
        /// The epoch of the last underrun report; the player counts underruns per epoch
        /// </summary>
        public ulong? UnderrunEpoch { get; set; }

        /// <summary>
        /// The underruns of <see cref="UnderrunEpoch"/>
        /// </summary>
        public ulong CurrentUnderruns { get; set; }

        /// <summary>
        /// The underruns of the earlier epochs
        /// </summary>
        public ulong EarlierUnderruns { get; set; }

        /// <summary>
        /// Fires when the player is removed
        /// </summary>
        public required CancellationTokenSource Cancel { get; init; }

        /// <summary>
        /// The messages of the player, ending when <see cref="Cancel"/> fires
        /// </summary>
        public required EventBroadcast Events { get; init; }

        /// <summary>
        /// The outbound flow of the session
        /// </summary>
        public required SendFlow Flow { get; init; }

        /// <summary>
        /// The handle of the player, once the audio connection is attached
        /// </summary>
        public PlayerHandle? Handle { get; set; }

        /// <summary>
        /// Registered on control and attached on audio
        /// </summary>
        public bool Active => this.Handle is not null;

        /// <summary>
        /// The log level the player runs at, saved for it
        /// </summary>
        public required LogLevel LogLevel { get; set; }

        #endregion
    }

    /// <summary>
    /// The connections of a session: the player's control and audio connections until they end
    /// </summary>
    private sealed class Link
    {
        #region Public methods

        /// <summary>
        /// Ends the connections
        /// </summary>
        public void Close()
        {
            this.Cancel.Cancel();
            this.Control.Writer.TryComplete();
        }

        #endregion

        #region Properties

        /// <summary>
        /// The number of the connections in the session
        /// </summary>
        public required ulong Number { get; init; }

        /// <summary>
        /// The token the audio connection presents; <see langword="null"/> once it is attached
        /// </summary>
        public AudioToken? AudioToken { get; set; }

        /// <summary>
        /// Ends the connections, and fires with the end of the session
        /// </summary>
        public required CancellationTokenSource Cancel { get; init; }

        /// <summary>
        /// The queue towards the control connection
        /// </summary>
        public required Channel<ControlMessage> Control { get; init; }

        /// <summary>
        /// Completes once the audio connection is attached
        /// </summary>
        public TaskCompletionSource Ready { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion
    }

    #endregion
}
