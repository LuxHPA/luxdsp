using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Identity;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Threading.Channels;

namespace LuxDsp.Tests;

/// <summary>
/// The outbound flow of a player session and the registry of the players, with access to their internal state
/// </summary>
public sealed class RegistryTests : IDisposable
{
    #region Fields

    /// <summary>
    /// The database file of the tests that use the registry, deleted at the end
    /// </summary>
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"luxdsp-registry-{Guid.NewGuid():N}.sqlite3");

    #endregion

    #region Public methods

    /// <summary>
    /// Deletes the database file of the test
    /// </summary>
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(this._path);
    }

    /// <summary>
    /// Credit, <c>Start</c> and audio wait for the player's <c>Prepared</c>
    /// </summary>
    [Fact]
    public void CreditStartVolumeAndAudioRequireRealPreparedReceipt()
    {
        SendFlow flow = Flow();
        Prepare(flow, 1);
        Assert.Equal(HandleError.InvalidState, flow.GrantCredit(new WireU64(1), new WireU64(16_384)));
        ControlMessage.Start start = new ControlMessage.Start { Session = Session(), Epoch = new WireU64(1) };
        Assert.Equal(HandleError.InvalidState, flow.ValidateCommand(Session(), start, out _));
        AudioBlock block = new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 1, new byte[8], 8);
        Assert.Equal(HandleError.InvalidState, flow.ValidateAudio(block, out _));
        Assert.Null(flow.AcceptPrepared(new WireU64(1), Format(), new WireU64(0)));
        Assert.Null(flow.GrantCredit(new WireU64(1), new WireU64(16_384)));
        Assert.Null(flow.ValidateCommand(Session(), start, out _));
    }

    /// <summary>
    /// <c>Prepared</c> counts once, in the format of the <c>Prepare</c>
    /// </summary>
    [Fact]
    public void PreparedReceiptRequiresExactCurrentCapabilityFormatOnce()
    {
        SendFlow flow = Flow();
        Prepare(flow, 1);
        Assert.Equal(HandleError.InvalidFormat, flow.AcceptPrepared(new WireU64(1), Format(44_100), new WireU64(0)));
        Assert.Null(flow.AcceptPrepared(new WireU64(1), Format(), new WireU64(0)));
        Assert.Equal(HandleError.InvalidState, flow.AcceptPrepared(new WireU64(1), Format(), new WireU64(0)));
    }

    /// <summary>
    /// A new epoch waits for the current one to end and for its terminal receipt
    /// </summary>
    [Fact]
    public void ActiveAndPendingTerminalEpochsBlockPrepareUntilTerminalCompletion()
    {
        SendFlow flow = Flow();
        PrepareAndAccept(flow, 1);
        Assert.Equal(HandleError.InvalidState, flow.ValidateCommand(Session(), PrepareMessage(2), out _));
        Stop(flow, 1);
        Assert.Equal(HandleError.InvalidState, flow.ValidateCommand(Session(), PrepareMessage(2), out _));
        Assert.True(flow.CompleteTerminal(1, TerminalKind.Stop));
        Prepare(flow, 2);
    }

    /// <summary>
    /// <c>PrepareFailed</c> frees the epoch and keeps its number used
    /// </summary>
    [Fact]
    public void PrepareFailedReleasesEpochButKeepsEpochMonotonic()
    {
        SendFlow flow = Flow();
        Prepare(flow, 4);
        Assert.Null(flow.FailPrepare(new WireU64(4)));
        Assert.Equal(HandleError.StaleEpoch, flow.ValidateCommand(Session(), PrepareMessage(4), out _));
        Prepare(flow, 5);
    }

    /// <summary>
    /// <c>Stop</c> drops the queued audio of its epoch and takes only its own receipt
    /// </summary>
    [Fact]
    public void StopInvalidatesQueuedAudioEpochAndRejectsStaleTerminalReceipts()
    {
        SendFlow flow = Flow();
        PrepareAndAccept(flow, 7);
        Assert.Null(flow.GrantCredit(new WireU64(7), new WireU64(16_384)));
        Assert.True(flow.AcceptsQueuedEpoch(new WireU64(7)));
        Stop(flow, 7);
        Assert.False(flow.AcceptsQueuedEpoch(new WireU64(7)));
        Assert.Equal(HandleError.StaleEpoch, flow.GrantCredit(new WireU64(7), new WireU64(16_384)));
        Assert.False(flow.CompleteTerminal(7, TerminalKind.Flush));
        Assert.True(flow.CompleteTerminal(7, TerminalKind.Stop));
        Assert.False(flow.CompleteTerminal(7, TerminalKind.Stop));
    }

    /// <summary>
    /// An Opus block declares the units its packets decode to; only the last block of the epoch declares fewer, and no
    /// block follows it
    /// </summary>
    [Fact]
    public void OpusBlocksCountTheirPacketsAndOnlyTheLastIsShort()
    {
        AudioFormat opus = new AudioFormat.Opus { SampleRateHz = 48_000, Channels = 2 };
        SendFlow flow = new SendFlow(
            Session(),
            new Capabilities { Formats = ValueList.Create([Format(), opus]), MaxAudioPayload = 16 * 1024 },
            new PlayerClock(0))
        {
            VolumeCurve = LmsVolume.SqueezePlay,
        };
        ControlMessage.Prepare prepare = PrepareMessage(1) with { Format = opus, CodecDelayUnits = 312 };
        Assert.Null(flow.ValidateCommand(Session(), prepare, out FlowAction action));
        flow.Apply(action);
        Assert.Null(flow.AcceptPrepared(new WireU64(1), opus, new WireU64(0)));
        Assert.Null(flow.GrantCredit(new WireU64(1), new WireU64(16_384)));

        // A 20 ms CELT stereo packet: 960 units
        byte[] packet = [0x00, 0x03, 0xFC, 0x01, 0x02];
        byte[] two = [.. packet, .. packet];
        Assert.Equal(HandleError.InvalidPayload, flow.ValidateAudio(new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 961, packet, packet.Length), out _));
        AudioBlock whole = new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 960, packet, packet.Length);
        Assert.Null(flow.ValidateAudio(whole, out _) ?? flow.CommitAudio(whole));
        AudioBlock last = new AudioBlock(new WireU64(1), new WireU64(1), new WireU64(960), 1_500, two, two.Length);
        Assert.Null(flow.ValidateAudio(last, out _) ?? flow.CommitAudio(last));
        Assert.Equal(HandleError.InvalidState, flow.ValidateAudio(new AudioBlock(new WireU64(1), new WireU64(2), new WireU64(2_460), 960, packet, packet.Length), out _));
        ControlMessage.EndOfStream end = new ControlMessage.EndOfStream { Session = Session(), Epoch = new WireU64(1), NextSequence = new WireU64(2), EndPosition = new WireU64(2_460) };
        Assert.Null(flow.ValidateCommand(Session(), end, out _));
    }

    /// <summary>
    /// The data of an Opus block is whole packets, each after its length, that decode to the units of the block; a
    /// PCM block holds the bytes of its units exactly
    /// </summary>
    [Fact]
    public void BlocksHoldTheUnitsTheyDeclare()
    {
        AudioFormat opus = new AudioFormat.Opus { SampleRateHz = 48_000, Channels = 2 };
        SendFlow flow = new SendFlow(
            Session(),
            new Capabilities { Formats = ValueList.Create([Format(), opus]), MaxAudioPayload = 16 * 1024 },
            new PlayerClock(0))
        {
            VolumeCurve = LmsVolume.SqueezePlay,
        };
        ControlMessage.Prepare prepare = PrepareMessage(1) with { Format = opus, CodecDelayUnits = 312 };
        Assert.Null(flow.ValidateCommand(Session(), prepare, out FlowAction action));
        flow.Apply(action);
        Assert.Null(flow.AcceptPrepared(new WireU64(1), opus, new WireU64(0)));
        Assert.Null(flow.GrantCredit(new WireU64(1), new WireU64(16_384)));

        // A 20 ms CELT stereo packet of 960 units, a packet cut short, an empty packet and a code 3 packet of no frames
        byte[] truncated = [0x00, 0x05, 0xFC, 0x01, 0x02];
        byte[] empty = [0x00, 0x00];
        byte[] noFrames = [0x00, 0x02, 0xFF, 0x00];
        foreach (byte[] invalid in new byte[][] { truncated, empty, noFrames })
            Assert.Equal(HandleError.InvalidPayload, flow.ValidateAudio(new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 960, invalid, invalid.Length), out _));
        byte[] two = [0x00, 0x03, 0xFC, 0x01, 0x02, 0x00, 0x03, 0xFC, 0x03, 0x04];
        AudioBlock whole = new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 1_920, two, two.Length);
        Assert.Null(flow.ValidateAudio(whole, out _) ?? flow.CommitAudio(whole));
        AudioBlock next = new AudioBlock(new WireU64(1), new WireU64(1), new WireU64(1_920), 1_920, two, two.Length);
        Assert.Null(flow.ValidateAudio(next, out _));

        SendFlow pcm = Flow();
        PrepareAndAccept(pcm, 1);
        Assert.Null(pcm.GrantCredit(new WireU64(1), new WireU64(16_384)));
        Assert.Equal(HandleError.InvalidPayload, pcm.ValidateAudio(new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 2, new byte[12], 12), out _));
        Assert.Null(pcm.ValidateAudio(new AudioBlock(new WireU64(1), new WireU64(0), new WireU64(0), 2, new byte[16], 16), out _));
    }

    /// <summary>
    /// The audio queue keeps the blocks in order, and a block cancelled while it waits for room is never committed
    /// </summary>
    [Fact]
    public async Task SendAudioBoundedMailboxPreservesOrderAndCancelledPendingBlock()
    {
        SendFlow flow = Flow();
        lock (flow.Gate)
        {
            PrepareAndAccept(flow, 1);
            Assert.Null(flow.GrantCredit(new WireU64(1), new WireU64(AudioQueue.Capacity * 8)));
        }
        AudioQueue audio = new AudioQueue();
        using CancellationTokenSource cancel = new CancellationTokenSource();
        PlayerHandle handle = new PlayerHandle(
            Session(),
            Channel.CreateBounded<ControlMessage>(SendFlow.ControlQueue).Writer,
            audio,
            new EventBroadcast(cancel.Token),
            flow,
            cancel,
            NullLogger.Instance);
        Notify wake = new Notify();
        for (ulong sequence = 0; sequence < AudioQueue.Capacity; sequence++)
            await handle.SendAudioAsync(Block(sequence, (byte)sequence), wake, CancellationToken.None);

        using CancellationTokenSource pendingCancel = new CancellationTokenSource();
        Task pending = handle.SendAudioAsync(Block(AudioQueue.Capacity, 0xFF), wake, pendingCancel.Token).AsTask();
        await Task.Yield();
        Assert.False(pending.IsCompleted, "pending block bypassed full mailbox");
        await pendingCancel.CancelAsync();
        PlayerHandleException refused = await Assert.ThrowsAsync<PlayerHandleException>(() => pending.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.Equal(HandleError.Cancelled, refused.Error);

        lock (flow.Gate)
        {
            Assert.Equal((ulong)AudioQueue.Capacity, flow.Epoch!.NextSequence);
            Assert.Equal((ulong)AudioQueue.Capacity * 8, flow.Epoch.TotalSent);
        }
        for (ulong expected = 0; expected < AudioQueue.Capacity; expected++)
        {
            AudioOutbound? read = await audio.ReadAsync(CancellationToken.None);
            Assert.NotNull(read);
            AudioOutbound frame = read.Value;
            Assert.Null(frame.Control);
            Assert.Equal(expected, frame.Header.Sequence.Value);
            Assert.Equal(expected, frame.Header.Position.Value);
            Assert.Equal(Enumerable.Repeat((byte)expected, 8), frame.Data!.AsSpan(0, frame.Length).ToArray());
            ArrayPool<byte>.Shared.Return(frame.Data!);
        }
        audio.Close();
        Assert.Null(await audio.ReadAsync(CancellationToken.None));
    }

    /// <summary>
    /// The active player carries the identity the registry built at registration, with the MAC address it stored
    /// </summary>
    [Fact]
    public async Task ActivePlayerCarriesTheStoredMac()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);

        bool attached = Attach(registry, lease);
        byte[] stored = (byte[])(await ScalarAsync(database, "SELECT mac FROM registered_players WHERE player_id = 'studio'"))!;

        Assert.True(attached);
        Assert.Equal(
            new PlayerIdentity("studio", "Studio", new MacAddress(stored)),
            Assert.Single(registry.Lifecycle.Current.Value.Players).Identity);
        registry.Shutdown();
    }

    /// <summary>
    /// A second connection of a connected player id, and an id whose MAC another id owns, are refused
    /// </summary>
    [Fact]
    public async Task RegistrationRefusesDuplicateAndCollidingIds()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        RegistrationException duplicate = await Assert.ThrowsAsync<RegistrationException>(
            () => registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None));
        Assert.Equal(RejectCode.DuplicatePlayerId, duplicate.Code);

        byte[] mac = new byte[6];
        Assert.Null(PlayerId.DerivePlayerMac("kitchen", mac));
        await ExecuteAsync(database, "INSERT INTO registered_players (player_id, mac, display_name) VALUES ('squatter', $mac, 'Squatter')", mac);
        RegistrationException collision = await Assert.ThrowsAsync<RegistrationException>(
            () => registry.ReserveControlAsync(Hello("kitchen", "Kitchen"), CancellationToken.None));
        Assert.Equal(RejectCode.IdentityCollision, collision.Code);
        registry.Shutdown();
    }

    /// <summary>
    /// A <c>hello</c> of an older or missing protocol version updates LuxPlayer, or LuxDroid on Android, a newer one
    /// LuxDSP; the registry keeps
    /// the latest refusal of each player, the most recent first, until the player attaches its audio
    /// </summary>
    [Fact]
    public async Task VersionRefusalsLastUntilThePlayerConnects()
    {
        PlayerRegistry registry = Registry(await this.CreateDatabaseAsync());
        RejectedPlayer older = RejectedPlayer.Of(new HelloPreview("studio", "Studio", "1.0.0", "linux", ProtocolVersion.Current - 1));
        RejectedPlayer missing = RejectedPlayer.Of(new HelloPreview("studio", "Studio", "1.0.0", "linux", null));
        RejectedPlayer newer = RejectedPlayer.Of(new HelloPreview("kitchen", "Kitchen", "1.0.0", "linux", ProtocolVersion.Current + 1));
        RejectedPlayer phone = RejectedPlayer.Of(new HelloPreview("phone", null, null, "android", null));
        RejectedPlayer newerPhone = RejectedPlayer.Of(new HelloPreview("phone", "Phone", "1.0.0", "android", ProtocolVersion.Current + 1));

        Assert.Equal(ProtocolUpdate.Player, older.Update);
        Assert.Equal($"Update LuxPlayer: LuxPlayer protocol version {ProtocolVersion.Current - 1}, LuxDSP protocol version {ProtocolVersion.Current}", older.Reason);
        Assert.Equal(ProtocolUpdate.Player, missing.Update);
        Assert.Equal($"Update LuxPlayer: LuxPlayer protocol version none, LuxDSP protocol version {ProtocolVersion.Current}", missing.Reason);
        Assert.Equal(ProtocolUpdate.Server, newer.Update);
        Assert.Equal($"Update LuxDSP: LuxPlayer protocol version {ProtocolVersion.Current + 1}, LuxDSP protocol version {ProtocolVersion.Current}", newer.Reason);
        Assert.Equal(new RejectedPlayer("kitchen", "Kitchen", "1.0.0", ProtocolVersion.Current + 1, ProtocolVersion.Current, ProtocolUpdate.Server, newer.Reason), newer);
        Assert.Equal(
            new RejectedPlayer("phone", "phone", null, null, ProtocolVersion.Current, ProtocolUpdate.App,
                $"Update LuxDroid: LuxDroid protocol version none, LuxDSP protocol version {ProtocolVersion.Current}"),
            phone);
        Assert.Equal(ProtocolUpdate.Server, newerPhone.Update);
        Assert.Equal($"Update LuxDSP: LuxDroid protocol version {ProtocolVersion.Current + 1}, LuxDSP protocol version {ProtocolVersion.Current}", newerPhone.Reason);

        ulong presence = registry.PresenceVersion;
        registry.RecordRejected(older);
        registry.RecordRejected(newer);
        registry.RecordRejected(missing);
        Assert.True(registry.PresenceVersion > presence);
        Assert.Equal(new List<RejectedPlayer> { missing, newer }, registry.Rejected());

        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        Assert.Equal(2, registry.Rejected().Count);
        Assert.True(Attach(registry, lease));
        Assert.Equal(new List<RejectedPlayer> { newer }, registry.Rejected());
        registry.Shutdown();
    }

    /// <summary>
    /// The registered players are listed by name, and only a player that is not connected can be forgotten
    /// </summary>
    [Fact]
    public async Task ForgetRemovesOnlyPlayersThatAreNotConnected()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        ControlLease studio = await registry.ReserveControlAsync(Hello("studio", "studio"), CancellationToken.None);
        await registry.ReserveControlAsync(Hello("kitchen", "Kitchen"), CancellationToken.None);
        Assert.Equal(
            [new RegisteredPlayer("kitchen", "Kitchen", null), new RegisteredPlayer("studio", "studio", null)],
            await registry.RegisteredAsync(CancellationToken.None));

        Assert.Equal(ForgetError.Connected, await registry.ForgetAsync("studio", CancellationToken.None));
        Assert.True(registry.DisconnectIfGeneration("studio", studio.Generation));
        Assert.Null(await registry.ForgetAsync("studio", CancellationToken.None));
        Assert.Equal(ForgetError.NotFound, await registry.ForgetAsync("studio", CancellationToken.None));
        Assert.Equal([new RegisteredPlayer("kitchen", "Kitchen", null)], await registry.RegisteredAsync(CancellationToken.None));
        registry.Shutdown();
    }

    /// <summary>
    /// A profile is assigned only to a registered player and when it exists; the connected player takes it, and its
    /// newer revisions, for its next track
    /// </summary>
    [Fact]
    public async Task AssignedProfileReachesTheConnectedPlayer()
    {
        Database database = await this.CreateDatabaseAsync();
        await ExecuteAsync(database, "INSERT INTO profiles (id, revision) VALUES ('warm', 3)", null);
        PlayerRegistry registry = Registry(database);
        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);

        Assert.Equal(new AssignmentResult(null, false, AssignmentError.ProfileNotFound), await registry.AssignProfileAsync("studio", "cold", CancellationToken.None));
        Assert.Equal(new AssignmentResult(null, false, AssignmentError.PlayerNotFound), await registry.AssignProfileAsync("nobody", "warm", CancellationToken.None));
        Assert.Equal(new AssignmentResult(3L, true, null), await registry.AssignProfileAsync("studio", "warm", CancellationToken.None));
        Assert.Equal(new ProfileAssignment("warm", 3), registry.TrackSetup("studio", lease.Generation)!.Profile);

        registry.NotifyProfileChanged("warm", 4);
        Assert.Equal(new ProfileAssignment("warm", 4), registry.TrackSetup("studio", lease.Generation)!.Profile);
        Assert.True(registry.DisconnectIfGeneration("studio", lease.Generation));

        ControlLease again = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        Assert.Equal(new ProfileAssignment("warm", 3), registry.TrackSetup("studio", again.Generation)!.Profile);
        Assert.Equal(new AssignmentResult(null, true, null), await registry.AssignProfileAsync("studio", null, CancellationToken.None));
        Assert.Null(registry.TrackSetup("studio", again.Generation)!.Profile);
        registry.Shutdown();
    }

    /// <summary>
    /// The saved conversion is read back with the capabilities of the connected player, and is refused for an unknown
    /// player
    /// </summary>
    [Fact]
    public async Task ConversionIsSavedAndReadBack()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);

        ConversionContext? pending = await registry.ConversionContextAsync("studio", CancellationToken.None);
        Assert.NotNull(pending);
        Assert.False(pending.Conversion.BitPerfect);
        Assert.Null(pending.Capabilities);

        PlayerConversion bitPerfect = pending.Conversion with { BitPerfect = true };
        await registry.SetConversionAsync("studio", bitPerfect, CancellationToken.None);
        Assert.Equal(bitPerfect, registry.TrackSetup("studio", lease.Generation)!.Conversion);
        Assert.True(Attach(registry, lease));
        ConversionContext? attached = await registry.ConversionContextAsync("studio", CancellationToken.None);
        Assert.NotNull(attached);
        Assert.True(attached.Conversion.BitPerfect);
        Assert.Equal(Flow().Capabilities, attached.Capabilities);

        Assert.Null(await registry.ConversionContextAsync("nobody", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.SetConversionAsync("nobody", bitPerfect, CancellationToken.None));
        registry.Shutdown();
    }

    /// <summary>
    /// A level taken on the player's device is stored until the source holds it, and comes back with the next
    /// connection
    /// </summary>
    [Fact]
    public async Task DeviceVolumeIsStoredUntilTheSourceHoldsIt()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        Assert.True(Attach(registry, lease));
        ControlMessage.DeviceVolumeChanged changed = new ControlMessage.DeviceVolumeChanged
        {
            Session = lease.Session,
            NeutralVolume = 50,
            Device = new DeviceVolume.Decibels { LeftCentiDb = -1000, RightCentiDb = -1000, Muted = false },
        };
        Assert.Equal(InboundDisposition.Keep, await registry.HandleInboundAsync("studio", lease.Generation, changed));
        int gain = LmsVolume.SqueezePlay.GainForVolume(50);
        Assert.Equal((long)gain, await ScalarAsync(database, "SELECT pending_volume_left FROM registered_players WHERE player_id = 'studio'"));
        Assert.True(registry.DisconnectIfGeneration("studio", lease.Generation));

        ControlLease again = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        Assert.True(Attach(registry, again));
        ActivePlayer active = Assert.Single(registry.Lifecycle.Current.Value.Players);
        Assert.Equal(new PendingVolume(gain, gain, null), active.Handle.DeviceVolume());
        await registry.ClearDeviceVolumeAsync(active, gain, gain);
        Assert.Null(active.Handle.DeviceVolume());
        Assert.Equal(DBNull.Value, await ScalarAsync(database, "SELECT pending_volume_left FROM registered_players WHERE player_id = 'studio'"));
        registry.Shutdown();
    }

    /// <summary>
    /// A message of another connection or session breaks the protocol, one of a stale epoch is ignored, and one of a
    /// player that is gone ends the connection
    /// </summary>
    [Fact]
    public async Task InboundMessagesAreCheckedAgainstTheSession()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        Assert.True(Attach(registry, lease));
        ControlMessage.Credit credit = new ControlMessage.Credit { Session = lease.Session, Epoch = new WireU64(1), TotalGrantedBytes = new WireU64(8) };

        Assert.Equal(InboundDisposition.IgnoredStale, await registry.HandleInboundAsync("studio", lease.Generation, credit));
        Assert.Equal(InboundDisposition.ProtocolViolation, await registry.HandleInboundAsync("studio", lease.Generation + 1, credit));
        Assert.Equal(InboundDisposition.ProtocolViolation, await registry.HandleInboundAsync("studio", lease.Generation, credit with { Session = Session() }));
        Assert.Equal(InboundDisposition.Disconnect, await registry.HandleInboundAsync("nobody", lease.Generation, credit));
        registry.Shutdown();
    }

    /// <summary>
    /// A log request is answered by the reply with its request id, once
    /// </summary>
    [Fact]
    public async Task LogExchangeTakesTheCorrelatedReply()
    {
        Database database = await this.CreateDatabaseAsync();
        PlayerRegistry registry = Registry(database);
        ControlLease lease = await registry.ReserveControlAsync(Hello("studio", "Studio"), CancellationToken.None);
        Assert.Equal(new LogExchangeResult(null, LogExchangeError.NotConnected), await registry.ExchangeLogsAsync("studio", new LogQuery.Lines(0, 10), CancellationToken.None));
        Assert.True(Attach(registry, lease));

        Task<LogExchangeResult> exchange = registry.ExchangeLogsAsync("studio", new LogQuery.Lines(0, 10), CancellationToken.None);
        ControlMessage.LogRequest? request = null;
        while (request is null)
            request = await lease.Outbound.ReadAsync() as ControlMessage.LogRequest;
        ControlMessage.LogLines lines = new ControlMessage.LogLines
        {
            Session = lease.Session,
            RequestId = request.RequestId,
            Lines = ValueList.Create<LogLine>([]),
            LatestSequence = new WireU64(0),
        };
        Assert.Equal(InboundDisposition.Keep, await registry.HandleInboundAsync("studio", lease.Generation, lines));
        (LogReply? reply, LogExchangeError? error) = await exchange.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(error);
        Assert.Equal(lines, reply!.Message);
        Assert.Equal(InboundDisposition.IgnoredStale, await registry.HandleInboundAsync("studio", lease.Generation, lines));
        registry.Shutdown();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Creates the tables the registry reads and writes, and returns the database
    /// </summary>
    private async Task<Database> CreateDatabaseAsync()
    {
        Database database = new Database(this._path);
        await ExecuteAsync(
            database,
            "CREATE TABLE profiles (id TEXT PRIMARY KEY NOT NULL, revision INTEGER NOT NULL); "
            + "CREATE TABLE registered_players (player_id TEXT PRIMARY KEY NOT NULL, "
            + "mac BLOB NOT NULL UNIQUE, display_name TEXT NOT NULL, profile_id TEXT, "
            + "conversion_json TEXT NOT NULL DEFAULT '{\"bit_perfect\":false,\"mode\":{\"kind\":\"automatic\"}}', "
            + "pending_volume_left INTEGER, pending_volume_right INTEGER)",
            null);
        return database;
    }

    /// <summary>
    /// Runs <paramref name="text"/> on <paramref name="database"/>, with <paramref name="mac"/> as <c>$mac</c> when given
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="text">The statements</param>
    /// <param name="mac">The value of <c>$mac</c></param>
    private static async Task ExecuteAsync(Database database, string text, byte[]? mac)
    {
        await using SqliteConnection connection = await database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = text;
        if (mac is not null)
            command.Parameters.AddWithValue("$mac", mac);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// The first value of the query <paramref name="text"/> on <paramref name="database"/>
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="text">The query</param>
    private static async Task<object?> ScalarAsync(Database database, string text)
    {
        await using SqliteConnection connection = await database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = text;
        return await command.ExecuteScalarAsync();
    }

    /// <summary>
    /// A registry on <paramref name="database"/> with the volume curve of SqueezePlay
    /// </summary>
    /// <param name="database">The database</param>
    private static PlayerRegistry Registry(Database database) => new PlayerRegistry(database, () => LmsVolume.SqueezePlay, NullLogger.Instance);

    /// <summary>
    /// What player <paramref name="id"/> declares in its <c>Hello</c>, with the capabilities of <see cref="Flow"/>
    /// </summary>
    /// <param name="id">The player id</param>
    /// <param name="name">The player name</param>
    private static HelloData Hello(string id, string name) => new HelloData(id, name, Info(), Flow().Capabilities, 0, "127.0.0.1:1");

    /// <summary>
    /// Attaches the audio connection of <paramref name="lease"/>; returns whether it was attached
    /// </summary>
    /// <param name="registry">The registry</param>
    /// <param name="lease">The lease of the control connection</param>
    private static bool Attach(PlayerRegistry registry, ControlLease lease) =>
        registry.TryAttachAudio(lease.Session, lease.AudioToken, new AudioQueue(), "127.0.0.1:2", out _, out _);

    /// <summary>
    /// The session of the flows of the tests
    /// </summary>
    private static SessionId Session() => new SessionId(Enumerable.Repeat((byte)0x41, 16).ToArray());

    /// <summary>
    /// Stereo 32-bit PCM at <paramref name="rate"/>
    /// </summary>
    /// <param name="rate">The sample rate</param>
    private static AudioFormat Format(uint rate = 48_000) => new AudioFormat.Pcm
    {
        SampleType = PcmSampleType.SignedInteger,
        ValidBits = 32,
        SlotBits = 32,
        Endianness = Endianness.Little,
        SampleRateHz = rate,
        Channels = 2,
    };

    /// <summary>
    /// The information of a player that writes to stdout
    /// </summary>
    private static PlayerInfo Info() => new PlayerInfo
    {
        Version = new PlayerVersion { Version = "1.0.0" },
        Platform = new PlayerPlatform { Os = "linux", Arch = "x86_64" },
        Options = new StartOptions
        {
            Access = DeviceAccess.Shared,
            Volume = VolumeControl.Software,
            FollowsMusicServer = true,
            OutputBufferBytes = 1 << 20,
            RateChangeDelayMs = 0,
            DsdSwitchDelayMs = 0,
        },
        Device = new DeviceInfo { Backend = OutputBackend.Stdout, Id = "-" },
    };

    /// <summary>
    /// A flow with no epoch, for a player that takes only <see cref="Format"/> at 48 kHz
    /// </summary>
    private static SendFlow Flow() => new SendFlow(
        Session(),
        new Capabilities { Formats = ValueList.Create([Format()]), MaxAudioPayload = 16 * 1024 },
        new PlayerClock(0))
    {
        VolumeCurve = LmsVolume.SqueezePlay,
    };

    /// <summary>
    /// <c>Prepare</c> of <paramref name="epoch"/> in <see cref="Format"/>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    private static ControlMessage.Prepare PrepareMessage(ulong epoch) => new ControlMessage.Prepare
    {
        Session = Session(),
        Epoch = new WireU64(epoch),
        Format = Format(),
        StartPosition = new WireU64(0),
        LatencyUnits = new WireU64(0),
        Processing = new WireU64(0),
    };

    /// <summary>
    /// Sends <c>Prepare</c> of <paramref name="epoch"/> through <paramref name="flow"/>
    /// </summary>
    /// <param name="flow">The flow</param>
    /// <param name="epoch">The epoch</param>
    private static void Prepare(SendFlow flow, ulong epoch)
    {
        Assert.Null(flow.ValidateCommand(Session(), PrepareMessage(epoch), out FlowAction action));
        flow.Apply(action);
    }

    /// <summary>
    /// Sends <c>Prepare</c> of <paramref name="epoch"/> through <paramref name="flow"/> and applies its <c>Prepared</c>
    /// </summary>
    /// <param name="flow">The flow</param>
    /// <param name="epoch">The epoch</param>
    private static void PrepareAndAccept(SendFlow flow, ulong epoch)
    {
        Prepare(flow, epoch);
        Assert.Null(flow.AcceptPrepared(new WireU64(epoch), Format(), new WireU64(0)));
    }

    /// <summary>
    /// Sends <c>Stop</c> of <paramref name="epoch"/> through <paramref name="flow"/>
    /// </summary>
    /// <param name="flow">The flow</param>
    /// <param name="epoch">The epoch</param>
    private static void Stop(SendFlow flow, ulong epoch)
    {
        Assert.Null(flow.ValidateCommand(Session(), new ControlMessage.Stop { Session = Session(), Epoch = new WireU64(epoch) }, out FlowAction action));
        flow.Apply(action);
    }

    /// <summary>
    /// An audio block of 8 bytes filled with <paramref name="fill"/>, in a buffer of the pool
    /// </summary>
    /// <param name="sequence">The sequence and position of the block</param>
    /// <param name="fill">The byte the block holds</param>
    private static AudioBlock Block(ulong sequence, byte fill)
    {
        byte[] data = ArrayPool<byte>.Shared.Rent(8);
        data.AsSpan(0, 8).Fill(fill);
        return new AudioBlock(new WireU64(1), new WireU64(sequence), new WireU64(sequence), 1, data, 8);
    }

    #endregion
}
