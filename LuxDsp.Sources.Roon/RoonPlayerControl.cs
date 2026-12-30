// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.Common;
using LuxHPA.RoonBroker;
using LuxHPA.RoonBroker.Api;
using LuxDsp.Control;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// The control of Roon over the internal protocol of the Core: the zones of the LuxDSP players as players, their
/// queues, commands, the library of one profile, the internet radio, images, and the return of the volumes the
/// players take on their devices
/// </summary>
/// <remarks>
/// The control connects to the Core at the host of the settings and connects again when the connection ends or a ping
/// goes unanswered, waiting from 1 to 10 seconds. A Core counts as connected once it has pushed its services and has
/// the profile of the settings. A LuxDSP player is known by what it tells the Core about itself on the transport of the
/// source, from the time it is attached: the audio device of the Core with exactly that key is the player's. The
/// control sets the device up once in the life of the player on each transport: it enables a disabled device with the
/// defaults of LuxDSP and, when the Core enables it without a name, names its zone after the player, as the Roon app
/// asks for a name; it tries again on the next connection when that fails, and records the device as set up once it
/// finds it enabled; from then on enabling or disabling it is the user's choice in Roon. The players are the LuxDSP
/// players whose device is enabled and alone in its zone, named after its endpoint; every command, play and volume goes
/// only to that zone, and a player that is not one fails with <see cref="ControlErrorKind.NotFound"/> before anything
/// reaches the Core. After each change the Core pushes, the players and the snapshots of the followed players are read
/// again from the objects of the session and published when they differ. The queue version is the count, the length and
/// the current item of the queue, and the moves the control made in it. A queue edit names items by their positions in
/// the queue as the Core lists it when the command arrives; a position past its end fails with
/// <see cref="ControlErrorKind.NotFound"/>.
/// </remarks>
public sealed partial class RoonPlayerControl : IPlayerControl
{
    #region Constants

    /// <summary>
    /// The items read at most at a time
    /// </summary>
    private const int MaxPage = 200;

    /// <summary>
    /// The prefix of the image URLs of the Core
    /// </summary>
    private const string ImageUrlPrefix = "broker:///image/";

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for the Core to carry out a request
    /// </summary>
    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The time between two pings of the Core, and the longest wait for its answer
    /// </summary>
    private static readonly TimeSpan s_pingInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The first wait before connecting again; it doubles at each failure up to <see cref="s_maxRetryWait"/>
    /// </summary>
    private static readonly TimeSpan s_minRetryWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest wait before connecting again
    /// </summary>
    private static readonly TimeSpan s_maxRetryWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// What Roon offers
    /// </summary>
    private static readonly ControlCapabilities s_capabilities = new ControlCapabilities(
        EditableQueue: true,
        ArtistImage: true,
        ZoneName: true,
        Sorts: new LibrarySorts(
            [LibrarySort.Name, LibrarySort.MostPlayed],
            [LibrarySort.Name, LibrarySort.Artist, LibrarySort.Year, LibrarySort.Added, LibrarySort.MostPlayed],
            [LibrarySort.Name, LibrarySort.Album, LibrarySort.Artist, LibrarySort.Year, LibrarySort.Added, LibrarySort.MostPlayed],
            [],
            [LibrarySort.Name]),
        // The genres come in the tree of the Core, not by name, and their query has no index
        Indexes: new LibraryIndexes(true, true, false),
        Filters: LibraryFilters.All,
        ShufflePlay: true,
        // The albums of the queries come with their format
        AlbumFormats: false,
        Waveforms: true,
        Services: true,
        Radio: true);

    #endregion

    #region Fields

    /// <summary>
    /// The host of the Core
    /// </summary>
    private readonly string _host;

    /// <summary>
    /// The id of the profile the library, the search and the playback belong to
    /// </summary>
    private readonly byte[] _profileId;

    /// <summary>
    /// The log of the control
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Stops connecting
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// The connections to the Core, one after the other
    /// </summary>
    private readonly Task _running;

    /// <summary>
    /// Reads the images of the Core
    /// </summary>
    private readonly HttpClient _http = new HttpClient { Timeout = s_requestTimeout };

    /// <summary>
    /// Serializes the access to the session, the registered and followed players and the snapshots
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// Wakes the reading of the players when the registered or followed players change. The disposal leaves it, since the
    /// players and the feeds let go of the control after it.
    /// </summary>
    private readonly SemaphoreSlim _changed = new SemaphoreSlim(0);

    /// <summary>
    /// The LuxDSP players attached to the control, by id
    /// </summary>
    private readonly Dictionary<string, Registration> _registered = new Dictionary<string, Registration>(StringComparer.Ordinal);

    /// <summary>
    /// The handles of <see cref="Follow"/> open on each player, by id
    /// </summary>
    private readonly Dictionary<string, int> _followed = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>
    /// The snapshots of the followed players, by id
    /// </summary>
    private Dictionary<string, PlayerSnapshot> _snapshots = new Dictionary<string, PlayerSnapshot>(StringComparer.Ordinal);

    /// <summary>
    /// The players whose device the control tried to enable on the current connection
    /// </summary>
    private readonly HashSet<string> _enabling = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The players whose device is set up, read at each connection; <see langword="null"/> while they cannot be read
    /// </summary>
    private HashSet<string>? _setUp;

    /// <summary>
    /// Where the players whose device is set up are kept
    /// </summary>
    private readonly IRoonDeviceRecords _devices;

    /// <summary>
    /// The transport of the devices
    /// </summary>
    private readonly TransportKind _transport;

    /// <summary>
    /// The key of the device of a player on the transport
    /// </summary>
    private readonly Func<PlayerIdentity, RoonDeviceKey> _keyOf;

    /// <summary>
    /// Gives a player the defaults of its transport, by id, before its device is enabled
    /// </summary>
    private readonly Action<string> _setDefaults;

    /// <summary>
    /// The session of the connected Core, <see langword="null"/> while there is none
    /// </summary>
    private RoonSession? _session;

    /// <summary>
    /// The connected Core, <see langword="null"/> while there is none
    /// </summary>
    private RoonCoreInfo? _core;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts connecting to the Core at <paramref name="host"/>
    /// </summary>
    /// <param name="host">The host of the Core</param>
    /// <param name="profileId">The id of the profile the library, the search and the playback belong to</param>
    /// <param name="transport">The transport of the devices</param>
    /// <param name="keyOf">The key of the device of a player on the transport</param>
    /// <param name="setDefaults">Gives a player the defaults of its transport, by id, before its device is enabled</param>
    /// <param name="devices">Where the players whose device is set up are kept</param>
    /// <param name="logger">The log of the control</param>
    public RoonPlayerControl(
        string host,
        byte[] profileId,
        TransportKind transport,
        Func<PlayerIdentity, RoonDeviceKey> keyOf,
        Action<string> setDefaults,
        IRoonDeviceRecords devices,
        ILogger logger)
    {
        this._host = host;
        this._profileId = profileId;
        this._transport = transport;
        this._keyOf = keyOf;
        this._setDefaults = setDefaults;
        this._devices = devices;
        this._logger = logger;
        this._running = Task.Run(this.ConnectLoopAsync);
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public IDisposable Follow(string playerId)
    {
        lock (this._gate)
        {
            this._followed[playerId] = this._followed.GetValueOrDefault(playerId) + 1;
        }

        this.Wake();
        return new FollowHandle(this, playerId);
    }

    /// <inheritdoc/>
    public PlayerSnapshot? Snapshot(string playerId)
    {
        lock (this._gate)
        {
            return this._snapshots.GetValueOrDefault(playerId);
        }
    }

    /// <inheritdoc/>
    public Task<QueuePage> GetQueueAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        RoonDeviceKey key = this.KeyOf(playerId);
        return this.CallAsync(async (session, token) =>
        {
            RoonOwnedZone zone = session.OwnedZone(key);
            int moves;
            // Read before the items: a move in between leaves an older version, which the next snapshot replaces
            lock (this._gate)
            {
                moves = this._registered.GetValueOrDefault(playerId)?.QueueMoves ?? 0;
            }

            await using RoonQuery<TransportItem> queue = await zone.OpenQueueAsync(token);
            IReadOnlyList<TransportItem> items = queue.Items;
            List<QueueItem> page = new List<QueueItem>();

            foreach (TransportItem item in Slice(items, offset, count))
            {
                TrackLite? track = CurrentTrack(item);
                string? trackRef = TrackRef(track);
                page.Add(new QueueItem(
                    item.TransportItemId?.ToString(CultureInfo.InvariantCulture) ?? "",
                    track?.Title ?? "",
                    PerformedBy(track?.Album),
                    track?.Album?.Title,
                    track?.LengthSeconds,
                    ImageKeyOf(track?.Album?.Image),
                    trackRef,
                    AlbumRef(track?.Album),
                    ArtistRef(track?.Album),
                    trackRef is not null));
            }

            return new QueuePage(offset, items.Count, QueueVersion(zone.Zone, moves), page);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task ExecuteAsync(string playerId, PlayerCommand command, CancellationToken cancellationToken)
    {
        RoonDeviceKey key = this.KeyOf(playerId);
        return this.CallAsync(async (session, token) =>
        {
            RoonOwnedZone zone = session.OwnedZone(key);
            switch (command)
            {
                case PlayerCommand.Play:
                    await zone.PlayAsync(token);
                    break;
                case PlayerCommand.Pause:
                    await zone.PauseAsync(token);
                    break;
                case PlayerCommand.Stop:
                    await zone.StopAsync(token);
                    break;
                case PlayerCommand.Next:
                    await zone.NextAsync(token);
                    break;
                case PlayerCommand.Previous:
                    await zone.PreviousAsync(token);
                    break;
                case PlayerCommand.Seek seek:
                    await zone.SeekAsync((int)Math.Round(Math.Max(0, seek.Seconds)), token);
                    break;
                case PlayerCommand.SetShuffle shuffle:
                    await zone.SetShuffleAsync(shuffle.On, token);
                    break;
                case PlayerCommand.SetRepeat repeat:
                    await zone.SetLoopAsync(
                        repeat.Mode switch
                        {
                            RepeatMode.One => LoopMode.LoopOne,
                            RepeatMode.All => LoopMode.Loop,
                            _ => LoopMode.Disabled,
                        },
                        token);
                    break;
                case PlayerCommand.SetRadio radio:
                    await zone.SetAutoRadioAsync(radio.On, token);
                    break;
                case PlayerCommand.SetVolume set:
                    await zone.SetVolumeAsync(RoonVolume.Squeezebox.VolumeOf(set.Value), token);
                    break;
                case PlayerCommand.StepVolume step:
                    await zone.IncrementVolumeAsync(step.Steps, token);
                    break;
                case PlayerCommand.SetMute mute:
                    await zone.SetMuteAsync(mute.Muted, token);
                    break;
                case PlayerCommand.PlayFromQueue from:
                    if (!long.TryParse(from.ItemId, NumberStyles.None, CultureInfo.InvariantCulture, out long itemId))
                        throw new ControlException(ControlErrorKind.NotFound, $"unknown queue item {from.ItemId}");

                    await zone.PlayFromQueueAsync(itemId, token);
                    break;
                case PlayerCommand.MoveInQueue move:
                    await zone.MoveInQueueAsync(move.From, move.To, token);
                    lock (this._gate)
                    {
                        Registration? registration = this._registered.GetValueOrDefault(playerId);
                        if (registration is not null)
                            registration.QueueMoves++;
                    }

                    this.Wake();
                    break;
                case PlayerCommand.RemoveFromQueue remove:
                    await zone.RemoveFromQueueAsync(remove.Index, token);
                    break;
                case PlayerCommand.ClearQueue:
                    await zone.RemoveOthersFromQueueAsync(token);
                    break;
                case PlayerCommand.SaveQueue save:
                    await (await session.Service<Playlists>().CreatePlaylistFromZoneAsync(this._profileId, save.Name, zone.Zone, token)).DisposeAsync();
                    break;
                default:
                    throw new ControlException(ControlErrorKind.NotSupported, $"Roon does not take {command.GetType().Name}");
            }

            return true;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(key) || !key.All(char.IsAsciiLetterOrDigit))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown image {key}");

        RoonCoreInfo core;
        lock (this._gate)
        {
            core = this._core ?? throw new ControlException(ControlErrorKind.Unavailable, "roon_unreachable");
        }

        try
        {
            using HttpResponseMessage response = await this._http.GetAsync(
                $"http://{core.Address}:{core.HttpPort}/image/{key}.{Math.Clamp(pixels, 16, 2048)}.jpg", cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new ControlException(ControlErrorKind.NotFound, $"Roon has no image {key}");

            return new ControlImage(
                await response.Content.ReadAsByteArrayAsync(cancellationToken),
                response.Content.Headers.ContentType?.MediaType ?? "image/jpeg");
        }
        catch (HttpRequestException error)
        {
            throw new ControlException(ControlErrorKind.Unavailable, "roon_unreachable", error);
        }
        catch (TaskCanceledException error)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;

            throw new ControlException(ControlErrorKind.Failed, "Roon did not give the image in time", error);
        }
    }

    /// <inheritdoc/>
    public IPlayerLink Attach(PlayerIdentity player)
    {
        RoonDeviceKey key = this._keyOf(player);
        Registration registration;
        lock (this._gate)
        {
            if (!this._registered.TryGetValue(player.Id, out registration!) || registration.Key != key)
            {
                registration = new Registration(key);
                this._registered[player.Id] = registration;
            }

            registration.Name = player.Name;
            registration.Links++;
        }

        this.Wake();
        return new RoonPlayerLink(this, player, key, () => this.Detach(player.Id, registration), this._logger);
    }

    /// <summary>
    /// Stops connecting to the Core and closes the connection
    /// </summary>
    /// <returns>A task that completes once the connection is closed</returns>
    public async ValueTask DisposeAsync()
    {
        await this._stop.CancelAsync();
        await this._running;
        this._stop.Dispose();
        this._http.Dispose();
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// The volume of the endpoint of the device with <paramref name="key"/>, while it is in a zone of its own
    /// </summary>
    /// <param name="key">The key of the device</param>
    /// <returns>The volume, <see langword="null"/> when it is not known, and whether the endpoint is muted</returns>
    internal EndpointState EndpointVolume(RoonDeviceKey key)
    {
        RoonSession? session;
        lock (this._gate)
        {
            session = this._session;
        }

        try
        {
            Endpoint? endpoint = session?.OwnedZone(key).Endpoint;
            return new EndpointState(endpoint?.Volume, endpoint?.IsMuted == true);
        }
        catch (Exception error)
        {
            if (error is not InvalidOperationException && error is not InvalidDataException && error is not IOException)
                throw;

            return new EndpointState(null, false);
        }
    }

    /// <summary>
    /// Whether the device with <paramref name="key"/> is connected to the Core: also when more than one
    /// device has it, a fault that then stays visible
    /// </summary>
    /// <param name="key">The key of the device</param>
    /// <returns>Whether the device is connected</returns>
    internal bool DeviceConnected(RoonDeviceKey key)
    {
        RoonSession? session;
        lock (this._gate)
        {
            session = this._session;
        }

        try
        {
            return session?.ResolveDevice(key) is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    /// <summary>
    /// Sets the volume of the endpoint of the device with <paramref name="key"/>, while it is in a zone of its own
    /// </summary>
    /// <param name="key">The key of the device</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <returns>A task that completes once the Core took the volume</returns>
    internal Task SetEndpointVolumeAsync(RoonDeviceKey key, int volume) =>
        this.CallAsync(async (session, token) =>
        {
            await session.OwnedZone(key).SetVolumeAsync(volume, token);
            return true;
        }, CancellationToken.None);

    #endregion

    #region Private methods

    /// <summary>
    /// What the control does next for the device of a player. The device is set up once in the life of the player:
    /// a device found enabled, by the control or by the user, is recorded as set up, and from then on is left to the
    /// user, also when the user disables it. A disabled device not set up yet is enabled at most once per connection:
    /// a failed enable leaves it not set up, so the next connection tries again, while the same connection does not
    /// try again at every change the Core pushes. A successful enable is recorded when the control then reads the
    /// device enabled.
    /// </summary>
    /// <param name="enabled">Whether the device is enabled; <see langword="null"/> while the device or its state is missing</param>
    /// <param name="setUp">Whether the device is set up; <see langword="null"/> while the records cannot be read</param>
    /// <param name="attempted">Whether the control tried to enable the device on the current connection</param>
    /// <returns>The step</returns>
    private static DeviceStep NextDeviceStep(bool? enabled, bool? setUp, bool attempted) =>
        setUp != false || enabled is null ? DeviceStep.None
        : enabled == true ? DeviceStep.Record
        : attempted ? DeviceStep.None
        : DeviceStep.Enable;

    /// <summary>
    /// The current track of a queue item
    /// </summary>
    /// <param name="item">The item</param>
    /// <returns>The track, <see langword="null"/> without one</returns>
    private static TrackLite? CurrentTrack(TransportItem? item) =>
        (item?.Tracks?.FirstOrDefault(track => track.IsCurrent == true) ?? item?.Tracks?.FirstOrDefault())?.Track;

    /// <summary>
    /// The version of the queue of <paramref name="zone"/>: its count, its length, its current item and the moves the
    /// control made in it, which change none of the others
    /// </summary>
    /// <param name="zone">The zone</param>
    /// <param name="moves">The moves the control made in the queue</param>
    /// <returns>The version</returns>
    private static string QueueVersion(Zone zone, int moves) => string.Create(
        CultureInfo.InvariantCulture, $"{zone.Queue?.Count}:{zone.Queue?.LengthSeconds}:{zone.NowPlaying?.TransportItemId}:{moves}");

    /// <summary>
    /// Who performed an album, its links to performers, <c>[[id|name]]</c>, as their names
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The names, <see langword="null"/> when the album tells none</returns>
    private static string? PerformedBy(AlbumLite? album) =>
        album?.PerformedBy is string performedBy ? PerformerLink().Replace(performedBy, "$1") : null;

    /// <summary>
    /// A link of the Core to a performer, <c>[[id|name]]</c>, with the name as its group
    /// </summary>
    /// <returns>The expression</returns>
    [GeneratedRegex(@"\[\[\d+\|([^\]]*)\]\]")]
    private static partial Regex PerformerLink();

    /// <summary>
    /// The key of an image of the Core, <see langword="null"/> for an image without one
    /// </summary>
    /// <param name="image">The image</param>
    /// <returns>The key</returns>
    private static string? ImageKeyOf(Image? image)
    {
        string? url = image?.Url;
        if (url is null || !url.StartsWith(ImageUrlPrefix, StringComparison.Ordinal))
            return null;

        string key = url.Substring(ImageUrlPrefix.Length).Split('.')[0];
        return key.Length > 0 && key.All(char.IsAsciiLetterOrDigit) ? key : null;
    }

    /// <summary>
    /// What <paramref name="zone"/> and <paramref name="endpoint"/> show for the player <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="name">The name of the player</param>
    /// <param name="zone">The zone of the player</param>
    /// <param name="endpoint">The endpoint of its device</param>
    /// <param name="queueMoves">The moves the control made in the queue of the zone</param>
    /// <returns>The snapshot</returns>
    private static PlayerSnapshot SnapshotOf(string playerId, string name, Zone zone, Endpoint endpoint, int queueMoves)
    {
        PlayState state = zone.State switch
        {
            ZoneState.Playing => PlayState.Playing,
            ZoneState.Paused => PlayState.Paused,
            ZoneState.Loading => PlayState.Loading,
            _ => PlayState.Stopped,
        };
        PlayerCommands commands = (zone.IsPlayAllowed == true ? PlayerCommands.Play : PlayerCommands.None)
            | (zone.IsPauseAllowed == true ? PlayerCommands.Pause : PlayerCommands.None)
            | (state == PlayState.Stopped ? PlayerCommands.None : PlayerCommands.Stop)
            | (zone.IsNextAllowed == true ? PlayerCommands.Next : PlayerCommands.None)
            | (zone.IsPreviousAllowed == true ? PlayerCommands.Previous : PlayerCommands.None)
            | (zone.IsSeekAllowed == true ? PlayerCommands.Seek : PlayerCommands.None);
        RepeatMode repeat = zone.Loop switch
        {
            LoopMode.Loop => RepeatMode.All,
            LoopMode.LoopOne => RepeatMode.One,
            _ => RepeatMode.Off,
        };
        RadioState radio = RadioState.Unavailable;
        bool? autoRadio = zone.AutoSwim;

        if (autoRadio.HasValue)
            radio = autoRadio.Value ? RadioState.On : RadioState.Off;

        return new PlayerSnapshot(
            new ControlPlayer(playerId, name, state, commands, zone.Shuffle == true, repeat, radio, PlayerVolumeOf(endpoint)),
            NowPlayingOf(zone),
            new QueueSummary(zone.Queue?.Count ?? 0, zone.Queue?.CurrentItemIndex, zone.Queue?.LengthSecondsRemaining, QueueVersion(zone, queueMoves)));
    }

    /// <summary>
    /// The volume of a player as its endpoint shows it
    /// </summary>
    /// <param name="endpoint">The endpoint of the device of the player</param>
    /// <returns>The volume</returns>
    private static PlayerVolume PlayerVolumeOf(Endpoint endpoint)
    {
        bool muted = endpoint.IsMuted == true;

        switch (endpoint.VolumeControlType)
        {
            case VolumeControlType.Other:
                double? level = endpoint.Volume is int value ? RoonVolume.Squeezebox.LevelOf(value) : null;
                return new PlayerVolume(VolumeKind.Absolute, level, RoonVolume.Squeezebox.Levels, muted);
            case VolumeControlType.Incremental:
                return new PlayerVolume(VolumeKind.Incremental, null, null, muted);
            default:
                return new PlayerVolume(VolumeKind.Fixed, null, null, muted);
        }
    }

    /// <summary>
    /// The current track of a zone
    /// </summary>
    /// <param name="zone">The zone</param>
    /// <returns>The track, <see langword="null"/> without one</returns>
    private static NowPlaying? NowPlayingOf(Zone zone)
    {
        TrackLite? track = CurrentTrack(zone.NowPlaying);
        PerformerLite? artist;
        string? trackRef;

        if (track is null)
            return null;

        artist = track.Album?.MainPerformers?.FirstOrDefault();
        trackRef = TrackRef(track);
        return new NowPlaying(
            track.Title ?? "",
            PerformedBy(track.Album),
            track.Album?.Title,
            track.LengthSeconds,
            zone.SeekPosition,
            ImageKeyOf(track.Album?.Image),
            ImageKeyOf(artist?.Photo ?? artist?.Avatar),
            null,
            trackRef,
            AlbumRef(track.Album),
            ArtistRef(track.Album),
            trackRef is not null);
    }

    /// <summary>
    /// The key of the device of a LuxDSP player attached to the control
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>The key</returns>
    /// <exception cref="ControlException">The player is not attached</exception>
    private RoonDeviceKey KeyOf(string playerId)
    {
        lock (this._gate)
        {
            return this._registered.GetValueOrDefault(playerId)?.Key
                   ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown player {playerId}");
        }
    }

    /// <summary>
    /// Carries out a request on the session of the connected Core within <see cref="s_requestTimeout"/>, its failures as
    /// <see cref="ControlException"/>: a device that is not in a zone of its own is not found
    /// </summary>
    /// <param name="request">The request</param>
    /// <param name="cancellationToken">Abandons the request: the caller stops waiting, the request still completes</param>
    /// <typeparam name="T">What the request gives</typeparam>
    /// <returns>What the request gives</returns>
    private async Task<T> CallAsync<T>(Func<RoonSession, CancellationToken, Task<T>> request, CancellationToken cancellationToken)
    {
        RoonSession session;
        lock (this._gate)
        {
            session = this._session ?? throw new ControlException(ControlErrorKind.Unavailable, "roon_unreachable");
        }

        // The session takes the token of a request as its deadline and closes when a request it already sent is
        // cancelled, so that what the Core created for it cannot stay bound. The cancellation of the caller, such as a
        // client that aborts its HTTP request, must not drop the session: the request runs under its own deadline and
        // completes, releasing what it opened, while the caller only stops waiting for it.
        Task<T> running = this.RunWithDeadlineAsync(request, session);
        try
        {
            return await running.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException error)
        {
            if (!cancellationToken.IsCancellationRequested)
                throw new ControlException(ControlErrorKind.Failed, "Roon did not answer in time", error);

            // Nobody awaits the abandoned request any more: observe its failure, which concerns no caller
            _ = running.ContinueWith(abandoned => abandoned.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
        catch (ObjectDisposedException error)
        {
            throw new ControlException(ControlErrorKind.Unavailable, "roon_unreachable", error);
        }
        catch (IOException error)
        {
            throw new ControlException(ControlErrorKind.Unavailable, "roon_unreachable", error);
        }
        catch (InvalidOperationException error)
        {
            throw new ControlException(ControlErrorKind.NotFound, error.Message, error);
        }
        catch (NotSupportedException error)
        {
            throw new ControlException(ControlErrorKind.NotSupported, error.Message, error);
        }
        catch (RoonCallException error)
        {
            throw new ControlException(
                error.Status == "NotFound" ? ControlErrorKind.NotFound : ControlErrorKind.Failed, $"Roon refused the request: {error.Status}", error);
        }
        catch (InvalidDataException error)
        {
            throw new ControlException(ControlErrorKind.Failed, $"Roon failed the request: {error.Message}", error);
        }
        catch (ArgumentException error)
        {
            throw new ControlException(ControlErrorKind.Failed, $"Roon failed the request: {error.Message}", error);
        }
    }

    /// <summary>
    /// Runs a request on <paramref name="session"/> under its own deadline of <see cref="s_requestTimeout"/>, which
    /// belongs to the running request and can outlive the wait of the caller
    /// </summary>
    /// <param name="request">The request</param>
    /// <param name="session">The session of the connected Core</param>
    /// <typeparam name="T">What the request gives</typeparam>
    /// <returns>What the request gives</returns>
    private async Task<T> RunWithDeadlineAsync<T>(Func<RoonSession, CancellationToken, Task<T>> request, RoonSession session)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(this._stop.Token);
        deadline.CancelAfter(s_requestTimeout);
        return await request(session, deadline.Token);
    }

    /// <summary>
    /// Wakes the reading of the players
    /// </summary>
    private void Wake()
    {
        if (this._changed.CurrentCount == 0)
            this._changed.Release();
    }

    /// <summary>
    /// Connects to the Core and, when the connection ends, connects again until the control stops
    /// </summary>
    /// <returns>A task that completes once the control stops</returns>
    private async Task ConnectLoopAsync()
    {
        ExponentialBackoff backoff = new ExponentialBackoff(s_minRetryWait, s_maxRetryWait);
        while (!this._stop.IsCancellationRequested)
        {
            RoonSession? session = null;
            try
            {
                RoonConnection connection = await RoonCore.ConnectAsync(this._host, this._stop.Token);
                session = connection.Session;
                if (!session.FindAll<Profile>().Any(profile => profile.ProfileId.AsSpan().SequenceEqual(this._profileId)))
                {
                    LogProfileMissing(this._logger, connection.Core.Name);
                }
                else
                {
                    await this.StartSessionAsync(connection);
                    backoff.Reset();
                    await this.ReadPlayersAsync(session);
                }
            }
            catch (Exception error)
            {
                bool stopped = error is OperationCanceledException && this._stop.IsCancellationRequested;
                if (!stopped)
                {
                    if (!RoonCore.IsConnectionFailure(error, this._stop.Token) && error is not InvalidOperationException)
                        throw;

                    LogUnreachable(this._logger, this._host, error.Message);
                }
            }
            finally
            {
                await this.EndSessionAsync(session);
            }

            if (this._stop.IsCancellationRequested)
                break;

            this.State.Publish(ControlState.Unreachable);
            try
            {
                await backoff.WaitAsync(this._stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Makes the session of a Core that has the profile of the settings the current one: reads the players whose device
    /// is set up and publishes the control as connected
    /// </summary>
    /// <param name="connection">The connected Core and its session</param>
    /// <returns>A task that completes once the session is current</returns>
    private async Task StartSessionAsync(RoonConnection connection)
    {
        HashSet<string>? setUp;

        // Without the records no device is enabled: one the user disabled would be enabled again
        try
        {
            setUp = new HashSet<string>(await this._devices.SetUpAsync(this._transport, this._stop.Token), StringComparer.Ordinal);
        }
        catch (DbException error)
        {
            LogDeviceRecordsUnreadable(this._logger, error.Message);
            setUp = null;
        }

        lock (this._gate)
        {
            this._session = connection.Session;
            this._core = connection.Core;
            this._enabling.Clear();
            this._setUp = setUp;
        }

        this.State.Publish(ControlState.Connected);
        LogConnected(this._logger, connection.Core.Name, connection.Core.Version ?? "");
    }

    /// <summary>
    /// Ends a session of the Core: forgets it when it is the current one with the snapshots of the followed players,
    /// publishes no players, tells the followed players of the change and disposes the session
    /// </summary>
    /// <param name="session">The session; <see langword="null"/> when the connection failed before it opened</param>
    /// <returns>A task that completes once the session is disposed</returns>
    private async Task EndSessionAsync(RoonSession? session)
    {
        string[] followed = [];

        lock (this._gate)
        {
            if (this._session is not null && this._session == session)
            {
                this._session = null;
                this._core = null;
                followed = [.. this._snapshots.Keys];
                this._snapshots = new Dictionary<string, PlayerSnapshot>(StringComparer.Ordinal);
            }
        }

        if (this.Players.Current.Value.Count > 0)
            this.Players.Publish([]);

        foreach (string playerId in followed)
            this.PlayerChanged?.Invoke(playerId);

        if (session is not null)
            await session.DisposeAsync();
    }

    /// <summary>
    /// Reads the players again after each change of the session or of the registered and followed players, and pings the
    /// Core, until the session ends
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <returns>A task that ends with the session</returns>
    /// <exception cref="IOException">The session ended</exception>
    private async Task ReadPlayersAsync(RoonSession session)
    {
        using CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(this._stop.Token);
        Task pinging = Task.Run(() => this.PingAsync(session, connection.Token));
        try
        {
            while (true)
            {
                long version = session.Version;
                this.ReadPlayers(session);
                using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
                Task woken = await Task.WhenAny(session.WaitForChangeAsync(version, waiting.Token), this._changed.WaitAsync(waiting.Token));
                await waiting.CancelAsync();
                connection.Token.ThrowIfCancellationRequested();
                if (woken.IsFaulted)
                    await woken;
            }
        }
        finally
        {
            await connection.CancelAsync();
            await pinging;
        }
    }

    /// <summary>
    /// Pings the Core every <see cref="s_pingInterval"/> until <paramref name="connection"/> is cancelled, and closes the
    /// session when a ping goes unanswered
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="connection">Cancelled when the connection ends</param>
    /// <returns>A task that completes once the pinging ends</returns>
    private async Task PingAsync(RoonSession session, CancellationToken connection)
    {
        try
        {
            while (true)
            {
                await Task.Delay(s_pingInterval, connection);
                using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(connection);
                deadline.CancelAfter(s_pingInterval);
                await session.PingAsync(deadline.Token);
            }
        }
        catch (Exception error)
        {
            if (!connection.IsCancellationRequested)
            {
                LogPingFailed(this._logger, error.Message);
                await session.DisposeAsync();
            }
            else if (error is not OperationCanceledException)
            {
                throw;
            }
        }
    }

    /// <summary>
    /// Reads the players and the snapshots of the followed players from the objects of <paramref name="session"/>,
    /// publishes what changed and enables the disabled devices of the registered players
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    private void ReadPlayers(RoonSession session)
    {
        KeyValuePair<string, Registration>[] registered;
        HashSet<string> followed;
        lock (this._gate)
        {
            registered = [.. this._registered];
            followed = [.. this._followed.Keys];
        }

        List<PlayerEntry> players = new List<PlayerEntry>();
        Dictionary<string, PlayerSnapshot> snapshots = new Dictionary<string, PlayerSnapshot>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, Registration> entry in registered)
        {
            string playerId = entry.Key;
            Registration registration = entry.Value;
            RoonDeviceIdentity? identity;
            Zone zone;
            Endpoint endpoint;
            string name;

            try
            {
                identity = session.ResolveDevice(registration.Key);
            }
            catch (InvalidDataException error)
            {
                this._logger.LogLimited(
                    LogLevel.Debug, $"Roon device of the player ambiguous player_id={playerId}",
                    $"Roon device of the player ambiguous player_id={playerId} error={error.Message}", player: playerId);
                continue;
            }

            this.SetUpDevice(session, playerId, registration.Key, registration.Name, identity?.Enabled);
            if (identity is null || identity.Enabled != true || !identity.HasExclusiveZone)
                continue;

            try
            {
                RoonOwnedZone owned = session.OwnedZone(registration.Key);
                zone = owned.Zone;
                endpoint = owned.Endpoint;
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            name = endpoint.Name ?? playerId;
            players.Add(new PlayerEntry(playerId, name, zone.State == ZoneState.Playing, playerId));
            if (followed.Contains(playerId))
                snapshots[playerId] = SnapshotOf(playerId, name, zone, endpoint, registration.QueueMoves);
        }

        List<string> changed = this.ReplaceSnapshots(snapshots);
        IReadOnlyList<PlayerEntry> sorted = [.. players.OrderBy(player => player.Name, StringComparer.CurrentCultureIgnoreCase)];
        if (!sorted.SequenceEqual(this.Players.Current.Value))
            this.Players.Publish(sorted);

        foreach (string playerId in changed)
            this.PlayerChanged?.Invoke(playerId);
    }

    /// <summary>
    /// Takes the next step of the set up of the device of a registered player: records the device as set up, or
    /// enables it, in the background
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="key">The key of its device</param>
    /// <param name="name">The name of the player, the name of the zone of a device enabled without one</param>
    /// <param name="enabled">Whether the device is enabled; <see langword="null"/> while the device or its state is missing</param>
    private void SetUpDevice(RoonSession session, string playerId, RoonDeviceKey key, string name, bool? enabled)
    {
        DeviceStep step;

        lock (this._gate)
        {
            step = NextDeviceStep(enabled, this._setUp?.Contains(playerId), this._enabling.Contains(playerId));
            if (step == DeviceStep.Record)
            {
                this._setUp!.Add(playerId);
            }
            else if (step == DeviceStep.Enable)
            {
                this._enabling.Add(playerId);
            }
        }

        if (step == DeviceStep.Record)
        {
            _ = this.RecordSetUpAsync(playerId);
        }
        else if (step == DeviceStep.Enable)
        {
            _ = this.EnableAsync(session, playerId, key, name);
        }
    }

    /// <summary>
    /// Replaces the snapshots of the followed players with <paramref name="snapshots"/>
    /// </summary>
    /// <param name="snapshots">The snapshots just read</param>
    /// <returns>The players whose snapshot changed, appeared or went away</returns>
    private List<string> ReplaceSnapshots(Dictionary<string, PlayerSnapshot> snapshots)
    {
        List<string> changed = new List<string>();

        lock (this._gate)
        {
            foreach (KeyValuePair<string, PlayerSnapshot> snapshot in snapshots)
            {
                if (!Equals(this._snapshots.GetValueOrDefault(snapshot.Key), snapshot.Value))
                    changed.Add(snapshot.Key);
            }

            foreach (string playerId in this._snapshots.Keys)
            {
                if (!snapshots.ContainsKey(playerId))
                    changed.Add(playerId);
            }

            this._snapshots = snapshots;
        }

        return changed;
    }

    /// <summary>
    /// Releases a link of a registered player: the last link of the registration forgets the player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="registration">The registration the link was attached to</param>
    private void Detach(string playerId, Registration registration)
    {
        lock (this._gate)
        {
            if (--registration.Links == 0 && this._registered.GetValueOrDefault(playerId) == registration)
                this._registered.Remove(playerId);
        }

        this.Wake();
    }

    /// <summary>
    /// Enables the disabled device of a registered player with the defaults of LuxDSP, naming its zone after the player
    /// when the Core enables it without a name
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="key">The key of its device</param>
    /// <param name="name">The name of the player</param>
    /// <returns>A task that completes once the device is enabled or the enabling failed</returns>
    private async Task EnableAsync(RoonSession session, string playerId, RoonDeviceKey key, string name)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(this._stop.Token);
        deadline.CancelAfter(s_requestTimeout);
        try
        {
            this._setDefaults(playerId);
            await session.EnableDeviceWithDefaultsAsync(key, name, deadline.Token);
            LogDeviceEnabled(this._logger, playerId);
        }
        catch (Exception error)
        {
            // The enabling runs detached from the reading of the players: a failure not logged here is lost unobserved
            LogDeviceNotEnabled(this._logger, playerId, error.Message);
        }

        this.Wake();
    }

    /// <summary>
    /// Saves the device of a player as set up
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>A task that completes once the record is saved or the saving failed</returns>
    private async Task RecordSetUpAsync(string playerId)
    {
        try
        {
            await this._devices.MarkSetUpAsync(playerId, this._transport, this._stop.Token);
        }
        catch (Exception error)
        {
            // The saving runs detached from the reading of the players: a failure not logged here is lost unobserved.
            // The device stays set up for the life of the control, and is set up again after a restart at most once.
            LogDeviceRecordNotSaved(this._logger, playerId, error.Message);
        }
    }

    /// <summary>
    /// Logs the Core connected
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="core">The name of the Core</param>
    /// <param name="version">The version of the Core</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Roon Core connected core={Core} version={Version}")]
    private static partial void LogConnected(ILogger logger, string core, string version);

    /// <summary>
    /// Logs a Core without the profile of the settings
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="core">The name of the Core</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Roon Core has not the profile of the settings core={Core}")]
    private static partial void LogProfileMissing(ILogger logger, string core);

    /// <summary>
    /// Logs the failure to reach the Core
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="host">The host of the Core</param>
    /// <param name="error">Why it failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Roon Core not reached host={Host} error={Error}")]
    private static partial void LogUnreachable(ILogger logger, string host, string error);

    /// <summary>
    /// Logs a ping the Core did not answer
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="error">Why it failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Roon Core did not answer the ping error={Error}")]
    private static partial void LogPingFailed(ILogger logger, string error);

    /// <summary>
    /// Logs a device the control enabled
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="playerId">The id of the player</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Roon device of the player enabled player_id={PlayerId}")]
    private static partial void LogDeviceEnabled(ILogger logger, string playerId);

    /// <summary>
    /// Logs a device the control did not enable
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="error">Why it failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Roon device of the player not enabled player_id={PlayerId} error={Error}")]
    private static partial void LogDeviceNotEnabled(ILogger logger, string playerId, string error);

    /// <summary>
    /// Logs the players whose device is set up not read, so that no device is enabled on this connection
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="error">Why it failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Roon devices set up not read, none is enabled error={Error}")]
    private static partial void LogDeviceRecordsUnreadable(ILogger logger, string error);

    /// <summary>
    /// Logs a device set up whose record was not saved
    /// </summary>
    /// <param name="logger">The log of the control</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="error">Why it failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Roon device of the player set up not saved player_id={PlayerId} error={Error}")]
    private static partial void LogDeviceRecordNotSaved(ILogger logger, string playerId, string error);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public ControlCapabilities Capabilities => s_capabilities;

    /// <inheritdoc/>
    public Watch<ControlState> State { get; } = new Watch<ControlState>(ControlState.Unreachable);

    /// <inheritdoc/>
    public Watch<IReadOnlyList<PlayerEntry>> Players { get; } = new Watch<IReadOnlyList<PlayerEntry>>([]);

    #endregion

    #region Events

    /// <inheritdoc/>
    public event Action<string>? PlayerChanged;

    #endregion

    #region Nested classes

    /// <summary>
    /// What the control does next for the device of a player
    /// </summary>
    private enum DeviceStep
    {
        /// <summary>
        /// Nothing
        /// </summary>
        None,

        /// <summary>
        /// Records the device as set up
        /// </summary>
        Record,

        /// <summary>
        /// Enables the device with the defaults of LuxDSP
        /// </summary>
        Enable,
    }

    /// <summary>
    /// The volume of the endpoint of a device in a zone of its own
    /// </summary>
    /// <param name="Volume">The volume, 0 to 100; <see langword="null"/> when it is not known</param>
    /// <param name="Muted">Whether the endpoint is muted</param>
    internal sealed record EndpointState(int? Volume, bool Muted);

    /// <summary>
    /// A LuxDSP player attached to the control
    /// </summary>
    /// <param name="key">The key of its device</param>
    private sealed class Registration(RoonDeviceKey key)
    {
        /// <summary>
        /// The key of its device
        /// </summary>
        public RoonDeviceKey Key { get; } = key;

        /// <summary>
        /// The name of the player, as it last attached
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// The links of the player still open
        /// </summary>
        public int Links { get; set; }

        /// <summary>
        /// The moves the control made in the queue of the player, part of its queue version
        /// </summary>
        public int QueueMoves { get; set; }
    }

    /// <summary>
    /// A handle of <see cref="Follow"/>: the last one disposed stops following the player
    /// </summary>
    /// <param name="control">The control that hands out the handle</param>
    /// <param name="playerId">The id of the followed player</param>
    private sealed class FollowHandle(RoonPlayerControl control, string playerId) : IDisposable
    {
        #region Fields

        /// <summary>
        /// Whether the handle was disposed
        /// </summary>
        private int _disposed;

        #endregion

        #region Public methods

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this._disposed, 1) == 1)
                return;

            lock (control._gate)
            {
                if (control._followed.TryGetValue(playerId, out int handles) && handles > 1)
                {
                    control._followed[playerId] = handles - 1;
                }
                else
                {
                    control._followed.Remove(playerId);
                    control._snapshots.Remove(playerId);
                }
            }

            control.Wake();
        }

        #endregion
    }

    #endregion
}
