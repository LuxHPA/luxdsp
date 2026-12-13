using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Control;
using System.Globalization;
using System.Text.Json;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The control of LMS players against a fake server: state, commands, library, catalogs and images
/// </summary>
public sealed class LmsPlayerControlTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player Studio of the fixtures
    /// </summary>
    private const string Studio = "02:00:00:00:00:01";

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for what a test expects
    /// </summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The Cometd interface of the fake server
    /// </summary>
    private readonly FakeCometd _cometd = new FakeCometd();

    /// <summary>
    /// The JSON-RPC requests received by the fake server: player and terms
    /// </summary>
    private readonly List<SentRequest> _requests = new List<SentRequest>();

    /// <summary>
    /// The sources of Don't Stop The Music the control keeps
    /// </summary>
    private readonly MemoryRadioSources _radioSources = new MemoryRadioSources();

    /// <summary>
    /// The source of Don't Stop The Music the fake LMS holds for every player, <c>0</c> when off
    /// </summary>
    private string _provider = "PLUGIN_RANDOM_TRACK";

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The control under test
    /// </summary>
    private LmsPlayerControl _control = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server and the control, and waits until the control lists the two players
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(null);
        this._lms.Cometd = this._cometd.HandleAsync;
        this._lms.JsonRpc = async context =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
            string player = body.RootElement.GetProperty("params")[0].GetString()!;
            string[] terms = body.RootElement.GetProperty("params")[1].EnumerateArray().Select(term => term.ToString()).ToArray();
            lock (this._requests)
            {
                this._requests.Add(new SentRequest(player, terms));
            }
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(this.Answer(terms));
        };
        this._control = new LmsPlayerControl(this._lms.Server, this._radioSources, NullLogger.Instance);
        await UntilAsync(() => this._control.Players.Current.Value.Count == 2);
    }

    /// <summary>
    /// Stops the control, then the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._control.DisposeAsync();
        await this._lms.DisposeAsync();
    }

    /// <summary>
    /// The players and the state of the connection come from the server status
    /// </summary>
    [Fact]
    public void PlayersAndStateComeFromTheServerStatus()
    {
        Assert.Equal(ControlState.Connected, this._control.State.Current.Value);
        Assert.Equal(
            new PlayerEntry[] { new PlayerEntry("02:00:00:00:00:02", "Cucina", false), new PlayerEntry(Studio, "Studio", true) },
            this._control.Players.Current.Value);
    }

    /// <summary>
    /// A followed player has its state, the three lines of its track, its queue and the time left in it
    /// </summary>
    [Fact]
    public async Task FollowedPlayerHasThreeLinesQueueAndTimeLeft()
    {
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() =>
        {
            PlayerSnapshot? current = this._control.Snapshot(Studio);
            return current is not null && current.Queue.RemainingSeconds is not null && current.NowPlaying is not null && current.NowPlaying.Favorite is not null;
        });

        PlayerSnapshot snapshot = this._control.Snapshot(Studio)!;
        Assert.Equal("Studio", snapshot.Player.Name);
        Assert.Equal(PlayState.Loading, snapshot.Player.State);
        Assert.True(snapshot.Player.Shuffle);
        Assert.Equal(RepeatMode.All, snapshot.Player.Repeat);
        Assert.Equal(RadioState.On, snapshot.Player.Radio);
        Assert.Equal(VolumeKind.Absolute, snapshot.Player.Volume.Kind);
        Assert.Equal(LmsVolume.SqueezePlay.LevelOf(35), snapshot.Player.Volume.Value);
        Assert.False(snapshot.Player.Volume.Muted);
        Assert.Equal(98, snapshot.Player.Volume.Scale!.Count);
        Assert.Null(snapshot.Player.Volume.Scale[0]);
        Assert.True(snapshot.Player.Commands.HasFlag(PlayerCommands.Seek));
        NowPlaying track = snapshot.NowPlaying!;
        Assert.Equal("Mareggiata", track.Line1);
        Assert.Equal("Città Aperta", track.Line2);
        Assert.Equal("Porto", track.Line3);
        Assert.Equal(24.5, track.Duration);
        Assert.Equal(0, track.Position);
        Assert.True(track.Favorite);
        Assert.NotNull(track.ImageKey);
        Assert.Equal("track_id:5", track.Ref);
        Assert.Equal("album_id:3", track.AlbumRef);
        Assert.Equal("artist_id:4", track.ArtistRef);
        Assert.False(track.StartsRadio);
        Assert.Equal(3, snapshot.Queue.Count);
        Assert.Equal(1, snapshot.Queue.CurrentIndex);
        Assert.Equal(30.1 + 24.5, snapshot.Queue.RemainingSeconds!.Value, 6);

        QueuePage page = await this._control.GetQueueAsync(Studio, 1, 5, CancellationToken.None);
        Assert.Equal(snapshot.Queue.Version, page.Version);
        Assert.Equal(3, page.Count);
        Assert.Equal(new string[] { "1", "2" }, page.Items.Select(item => item.Id));
        Assert.Equal(new string[] { "Mareggiata", "Notturno" }, page.Items.Select(item => item.Line1));
        Assert.Equal(
            new ItemRefs[] { new ItemRefs("track_id:5", "album_id:3", "artist_id:4"), new ItemRefs("track_id:6", "album_id:4", "artist_id:6") },
            page.Items.Select(item => new ItemRefs(item.Ref, item.AlbumRef, item.ArtistRef)));
    }

    /// <summary>
    /// The volume is fixed when LMS keeps the output level of the player
    /// </summary>
    [Fact]
    public async Task VolumeIsFixedWhenLmsKeepsTheOutputLevel()
    {
        this._cometd.EditStatus = status => status["use_volume_control"] = 0;
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio)?.Player.Volume.Kind == VolumeKind.Fixed);

        Assert.Equal(new PlayerVolume(VolumeKind.Fixed, null, null, false), this._control.Snapshot(Studio)!.Player.Volume);
    }

    /// <summary>
    /// The transport commands a player takes follow its mode, its place in the queue and the repeat
    /// </summary>
    /// <param name="mode">The mode of the player</param>
    /// <param name="current">The index of the current track in a queue of three</param>
    /// <param name="repeat">The repeat of LMS</param>
    /// <param name="commands">The commands the player takes</param>
    [Theory]
    [MemberData(nameof(TransportStates))]
    public async Task TransportCommandsFollowTheStateAndTheQueue(string mode, int current, int repeat, PlayerCommands commands)
    {
        this._cometd.EditStatus = status =>
        {
            status["mode"] = mode;
            status["playlist_cur_index"] = current.ToString(CultureInfo.InvariantCulture);
            status["playlist repeat"] = repeat;
        };
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio) is not null);

        Assert.Equal(commands, this._control.Snapshot(Studio)!.Player.Commands);
    }

    /// <summary>
    /// The cases of <see cref="TransportCommandsFollowTheStateAndTheQueue"/>
    /// </summary>
    /// <returns>Mode, current index, repeat and commands taken</returns>
    public static TheoryData<string, int, int, PlayerCommands> TransportStates()
    {
        return new TheoryData<string, int, int, PlayerCommands>
    {
        { "play", 1, 0, PlayerCommands.Pause | PlayerCommands.Stop | PlayerCommands.Next | PlayerCommands.Previous | PlayerCommands.Seek },
        { "play", 2, 0, PlayerCommands.Pause | PlayerCommands.Stop | PlayerCommands.Previous | PlayerCommands.Seek },
        { "play", 2, 1, PlayerCommands.Pause | PlayerCommands.Stop | PlayerCommands.Next | PlayerCommands.Previous | PlayerCommands.Seek },
        { "play", 2, 2, PlayerCommands.Pause | PlayerCommands.Stop | PlayerCommands.Next | PlayerCommands.Previous | PlayerCommands.Seek },
        { "pause", 2, 0, PlayerCommands.Play | PlayerCommands.Stop | PlayerCommands.Previous | PlayerCommands.Seek },
        { "stop", 0, 0, PlayerCommands.Play | PlayerCommands.Next | PlayerCommands.Previous },
    };
    }

    /// <summary>
    /// A player with an empty queue takes no transport command
    /// </summary>
    [Fact]
    public async Task EmptyQueueTakesNoTransportCommand()
    {
        this._cometd.EditStatus = status =>
        {
            status["mode"] = "stop";
            status["playlist_tracks"] = 0;
            status.Remove("playlist_cur_index");
            status.Remove("playlist_loop");
            status.Remove("can_seek");
            status.Remove("duration");
        };
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio) is not null);

        Assert.Equal(PlayerCommands.None, this._control.Snapshot(Studio)!.Player.Commands);
    }

    /// <summary>
    /// The list of the players marks at once a player that starts or stops playing
    /// </summary>
    [Fact]
    public async Task PlayerThatStartsOrStopsPlayingIsMarkedAtOnce()
    {
        const string cucina = "02:00:00:00:00:02";

        this._cometd.PushMode("00000001", cucina, "play");
        await UntilAsync(() => this._control.Players.Current.Value.Single(player => player.Id == cucina).Playing);
        this._cometd.PushMode("00000001", Studio, "pause");
        await UntilAsync(() => !this._control.Players.Current.Value.Single(player => player.Id == Studio).Playing);
    }

    /// <summary>
    /// A player stays followed until its last handle is released, and a handle released twice counts once
    /// </summary>
    [Fact]
    public async Task LastHandleStopsFollowing()
    {
        IDisposable first = this._control.Follow(Studio);
        IDisposable second = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio) is not null);

        first.Dispose();
        first.Dispose();
        Assert.NotNull(this._control.Snapshot(Studio));
        second.Dispose();

        Assert.Null(this._control.Snapshot(Studio));
    }

    /// <summary>
    /// Each command of a player sends its terms
    /// </summary>
    /// <param name="command">The command</param>
    /// <param name="terms">The terms sent</param>
    [Theory]
    [MemberData(nameof(Commands))]
    public async Task CommandsSendTheirTerms(PlayerCommand command, string[] terms)
    {
        await this._control.ExecuteAsync(Studio, command, CancellationToken.None);

        Assert.Equal(terms, await this.SentAsync(sent => sent.SequenceEqual(terms)));
    }

    /// <summary>
    /// The cases of <see cref="CommandsSendTheirTerms"/>
    /// </summary>
    /// <returns>Command and terms sent</returns>
    public static TheoryData<PlayerCommand, string[]> Commands()
    {
        return new TheoryData<PlayerCommand, string[]>
    {
        { new PlayerCommand.Play(), new string[] { "play" } },
        { new PlayerCommand.Pause(), new string[] { "pause", "1" } },
        { new PlayerCommand.Stop(), new string[] { "stop" } },
        { new PlayerCommand.Next(), new string[] { "playlist", "index", "+1" } },
        { new PlayerCommand.Previous(), new string[] { "playlist", "index", "-1" } },
        { new PlayerCommand.Seek(12.5), new string[] { "time", "12.5" } },
        { new PlayerCommand.Seek(-3), new string[] { "time", "0" } },
        { new PlayerCommand.SetShuffle(true), new string[] { "playlist", "shuffle", "1" } },
        { new PlayerCommand.SetShuffle(false), new string[] { "playlist", "shuffle", "0" } },
        { new PlayerCommand.SetRepeat(RepeatMode.One), new string[] { "playlist", "repeat", "1" } },
        { new PlayerCommand.SetRepeat(RepeatMode.All), new string[] { "playlist", "repeat", "2" } },
        { new PlayerCommand.SetRepeat(RepeatMode.Off), new string[] { "playlist", "repeat", "0" } },
        { new PlayerCommand.RemoveFromQueue(1), new string[] { "playlist", "delete", "1" } },
        { new PlayerCommand.SaveQueue("Sera"), new string[] { "playlist", "save", "Sera" } },
        { new PlayerCommand.SetVolume(LmsVolume.SqueezePlay.LevelOf(40)), new string[] { "mixer", "volume", "40" } },
        { new PlayerCommand.SetVolume(null), new string[] { "mixer", "volume", "0" } },
        { new PlayerCommand.StepVolume(-2), new string[] { "mixer", "volume", "-2" } },
        { new PlayerCommand.SetMute(true), new string[] { "mixer", "muting", "1" } },
        { new PlayerCommand.PlayFromQueue("2"), new string[] { "playlist", "index", "2" } },
        { new PlayerCommand.MoveInQueue(0, 2), new string[] { "playlist", "move", "0", "2" } },
        { new PlayerCommand.ClearQueue(), new string[] { "playlist", "clear" } },
        { new PlayerCommand.AddFavorite(), new string[] { "favorites", "add", "url:file:///music/Citta%20Aperta/Porto/01%20Intro.flac", "title:Intro", "type:audio" } },
    };
    }

    /// <summary>
    /// The current track of a followed player leaves the favorites by the index LMS gives it, and a player without a
    /// known current track has no favorite to remove
    /// </summary>
    [Fact]
    public async Task CurrentTrackLeavesTheFavoritesByItsIndex()
    {
        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(
                () => this._control.ExecuteAsync(Studio, new PlayerCommand.RemoveFavorite(), CancellationToken.None))).Kind);

        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio)?.NowPlaying?.Favorite is not null);
        await this._control.ExecuteAsync(Studio, new PlayerCommand.RemoveFavorite(), CancellationToken.None);

        Assert.Equal(new string[] { "favorites", "delete", "item_id:1" }, await this.SentAsync(terms => StartsWith(terms, "favorites", "delete")));
    }

    /// <summary>
    /// A change of the favorites reads again whether the current track of each followed player is one
    /// </summary>
    [Fact]
    public async Task ChangedFavoritesAreReadAgainForTheFollowedPlayers()
    {
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio)?.NowPlaying?.Favorite is not null);
        int before;
        lock (this._requests)
        {
            before = this._requests.Count(request => StartsWith(request.Terms, "favorites", "exists"));
        }

        this._cometd.Push("00000001", "Cometd/favorites_event.json");

        await UntilAsync(() =>
        {
            lock (this._requests)
            {
                return this._requests.Count(request => StartsWith(request.Terms, "favorites", "exists")) > before;
            }
        });
    }

    /// <summary>
    /// The queue of a player that is not followed is read from LMS for the page asked
    /// </summary>
    [Fact]
    public async Task QueueOfAPlayerNotFollowedIsReadForThePage()
    {
        QueuePage page = await this._control.GetQueueAsync(Studio, 0, 2, CancellationToken.None);

        Assert.Equal(new string[] { "status", "0", "2", "tags:acdelsKNtuxy" }, await this.SentAsync(terms => StartsWith(terms, "status")));
        Assert.Equal(3, page.Count);
        Assert.Equal(new string[] { "0", "1", "2" }, page.Items.Select(item => item.Id));
    }

    /// <summary>
    /// Each edit of a playlist sends its terms with the id of the playlist
    /// </summary>
    /// <param name="edit">The edit</param>
    /// <param name="terms">The terms sent</param>
    [Theory]
    [MemberData(nameof(PlaylistEdits))]
    public async Task PlaylistEditsSendTheirTerms(PlaylistEdit edit, string[] terms)
    {
        await this._control.EditPlaylistAsync(edit, CancellationToken.None);

        Assert.Equal(terms, await this.SentAsync(sent => StartsWith(sent, "playlists")));
    }

    /// <summary>
    /// The cases of <see cref="PlaylistEditsSendTheirTerms"/>
    /// </summary>
    /// <returns>Edit and terms sent</returns>
    public static TheoryData<PlaylistEdit, string[]> PlaylistEdits()
    {
        return new TheoryData<PlaylistEdit, string[]>
    {
        { new PlaylistEdit.Delete() { PlaylistRef = "playlist_id:9" }, new string[] { "playlists", "delete", "playlist_id:9" } },
        { new PlaylistEdit.MoveTrack(4, 1) { PlaylistRef = "playlist_id:9" }, new string[] { "playlists", "edit", "cmd:move", "playlist_id:9", "index:4", "toindex:1" } },
        { new PlaylistEdit.RemoveTrack(4) { PlaylistRef = "playlist_id:9" }, new string[] { "playlists", "edit", "cmd:delete", "playlist_id:9", "index:4" } },
    };
    }

    /// <summary>
    /// Only playing now starts from an item of a folder, and only an album or a playlist plays from one of its tracks
    /// </summary>
    /// <param name="itemRef">The reference of the item</param>
    /// <param name="action">What happens to the item</param>
    /// <param name="from">The index the playback starts from</param>
    [Theory]
    [InlineData("favorites:2", ItemAction.PlayNext, 1)]
    [InlineData("track_id:12", ItemAction.PlayNow, 1)]
    [InlineData("album_id:2", ItemAction.AddToQueue, 1)]
    [InlineData("qobuz", ItemAction.PlayNow, null)]
    public async Task PlayingFromAnItemIsRefusedWhereLmsCannot(string itemRef, ItemAction action, int? from)
    {
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => this._control.PlayAsync(Studio, new ItemPlay(itemRef, action, from), CancellationToken.None));

        Assert.Equal(ControlErrorKind.NotSupported, error.Kind);
    }

    /// <summary>
    /// Each level of the volume scale sets the LMS volume of that level
    /// </summary>
    [Fact]
    public async Task EveryLevelOfTheScaleSetsAVolumeOfThatLevel()
    {
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio) is not null);
        List<double?> scale = new List<double?>(this._control.Snapshot(Studio)!.Player.Volume.Scale!);

        Assert.Equal(scale.Count, scale.Distinct().Count());
        for (int position = 0; position < scale.Count; position++)
        {
            // The level travels as JSON text to the API and back
            double? level = JsonSerializer.Deserialize<double?>(JsonSerializer.Serialize(scale[position]));
            await this._control.ExecuteAsync(Studio, new PlayerCommand.SetVolume(level), CancellationToken.None);
            string[] terms;
            lock (this._requests)
            {
                terms = this._requests.Last(request => Matches(request.Terms, "mixer", "volume", null)).Terms;
            }
            Assert.Equal(position, scale.IndexOf(LmsVolume.SqueezePlay.LevelOf(int.Parse(terms[2], CultureInfo.InvariantCulture))));
        }
    }

    /// <summary>
    /// A command for a player the server does not know is refused as not found
    /// </summary>
    [Fact]
    public async Task UnknownPlayerIsRefused()
    {
        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(
                () => this._control.ExecuteAsync("02:00:00:00:00:09", new PlayerCommand.Play(), CancellationToken.None))).Kind);
    }

    /// <summary>
    /// Don't Stop The Music turned off comes back on with its source after a restart of the control, and is
    /// unavailable when no source is known
    /// </summary>
    [Fact]
    public async Task RadioTurnedOffComesBackOnWithItsSourceAfterARestart()
    {
        using (this._control.Follow(Studio))
        {
            await UntilAsync(() => this._control.Snapshot(Studio)?.Player.Radio == RadioState.On);
            await this._control.ExecuteAsync(Studio, new PlayerCommand.SetRadio(false), CancellationToken.None);
            Assert.Equal("0", this._provider);
            Assert.Equal(RadioState.Off, this._control.Snapshot(Studio)!.Player.Radio);
        }

        await using (LmsPlayerControl restarted = new LmsPlayerControl(this._lms.Server, this._radioSources, NullLogger.Instance))
        {
            using IDisposable follow = restarted.Follow(Studio);
            await UntilAsync(() => restarted.Snapshot(Studio)?.Player.Radio == RadioState.Off);
            await restarted.ExecuteAsync(Studio, new PlayerCommand.SetRadio(true), CancellationToken.None);
            Assert.Equal("PLUGIN_RANDOM_TRACK", this._provider);
            Assert.Equal(RadioState.On, restarted.Snapshot(Studio)!.Player.Radio);
        }

        this._radioSources.Sources.Clear();
        this._provider = "0";
        await using LmsPlayerControl withoutSource = new LmsPlayerControl(this._lms.Server, this._radioSources, NullLogger.Instance);
        using IDisposable followed = withoutSource.Follow(Studio);
        await UntilAsync(() => withoutSource.Snapshot(Studio)?.Player.Radio == RadioState.Unavailable);
        Assert.Equal(
            ControlErrorKind.NotSupported,
            (await Assert.ThrowsAsync<ControlException>(
                () => withoutSource.ExecuteAsync(Studio, new PlayerCommand.SetRadio(true), CancellationToken.None))).Kind);
    }

    /// <summary>
    /// The artists are listed with their references
    /// </summary>
    [Fact]
    public async Task ArtistsAreListedWithTheirReferences()
    {
        Page<Artist> page = await this._control.GetArtistsAsync(0, 100, null, CancellationToken.None);

        Assert.Equal(0, page.Offset);
        Assert.Equal(2, page.Total);
        Assert.Equal(new Artist[] { new Artist("artist_id:4", "Astra", null, false), new Artist("artist_id:6", "Mare", null, false) }, page.Items);
        Assert.Equal(new string[] { "artists", "0", "100" }, await this.SentAsync(terms => StartsWith(terms, "artists")));
    }

    /// <summary>
    /// An artist opens with its albums, and an artist the server does not know is not found
    /// </summary>
    [Fact]
    public async Task ArtistOpensItsAlbums()
    {
        ArtistDetail detail = await this._control.GetArtistAsync("artist_id:4", 0, 50, CancellationToken.None);

        Assert.Equal("Astra", detail.Artist.Name);
        Assert.Equal("album_id:2", detail.Albums.Items[0].Ref);
        Assert.Equal("Porto", detail.Albums.Items[0].Title);
        Assert.Equal(2019, detail.Albums.Items[0].Year);
        Assert.Equal(new string[] { "albums", "0", "50", "artist_id:4", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(() => this._control.GetArtistAsync("artist_id:5", 0, 50, CancellationToken.None))).Kind);
    }

    /// <summary>
    /// An album opens with its tracks in the order of the album
    /// </summary>
    [Fact]
    public async Task AlbumOpensItsTracksInTheirOrder()
    {
        AlbumDetail detail = await this._control.GetAlbumAsync("album_id:2", 0, 100, CancellationToken.None);

        Assert.Equal("Porto", detail.Album.Title);
        Assert.Equal("Astra", detail.Album.Artist);
        Assert.Null(detail.Album.Year);
        Assert.Equal("artist_id:4", detail.Album.ArtistRef);
        Assert.NotNull(detail.Album.ImageKey);
        Assert.Equal(2, detail.Tracks.Total);
        Assert.Equal("track_id:12", detail.Tracks.Items[0].Ref);
        Assert.Equal("Uno", detail.Tracks.Items[0].Title);
        Assert.Equal(1, detail.Tracks.Items[0].Number);
        Assert.Equal(30.0, detail.Tracks.Items[0].Duration);
        Assert.Equal("album_id:2", detail.Tracks.Items[0].AlbumRef);
        Assert.Equal("artist_id:4", detail.Tracks.Items[0].ArtistRef);
        Assert.Null(detail.Tracks.Items[1].Number);
        Assert.Null(detail.Tracks.Items[1].AlbumRef);
        Assert.Null(detail.Tracks.Items[1].ArtistRef);
        // The disc counts on an album of more discs only
        Assert.Equal(new int?[] { 2, null }, detail.Tracks.Items.Select(track => track.Disc));
        Assert.Equal(new string[] { "tracks", "0", "100", "album_id:2", "sort:tracknum", "tags:adltcKiqes" }, await this.SentAsync(terms => StartsWith(terms, "tracks")));
    }

    /// <summary>
    /// A genre opens with its albums
    /// </summary>
    [Fact]
    public async Task GenreOpensItsAlbums()
    {
        GenreDetail detail = await this._control.GetGenreAsync("genre_id:3", 0, 100, CancellationToken.None);

        Assert.Equal(new Genre("genre_id:3", "Jazz", false), detail.Genre);
        Assert.Equal(new string[] { "genres", "0", "1", "genre_id:3" }, await this.SentAsync(terms => StartsWith(terms, "genres")));
        Assert.Equal(new string[] { "albums", "0", "100", "genre_id:3", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
    }

    /// <summary>
    /// The playlists are listed with the count of their tracks
    /// </summary>
    [Fact]
    public async Task PlaylistsCountTheirTracks()
    {
        Page<Playlist> page = await this._control.GetPlaylistsAsync(0, 100, null, CancellationToken.None);

        Assert.Equal(
            new Playlist[] { new Playlist("playlist_id:17", "Notte", 3, null, true, false), new Playlist("playlist_id:18", "Alba", 3, null, true, false) },
            page.Items);
        Assert.Contains(this._requests, request => Matches(request.Terms, "playlists", "tracks", "0", "0", "playlist_id:18", "tags:"));
    }

    /// <summary>
    /// A playlist opens with its name and its tracks
    /// </summary>
    [Fact]
    public async Task PlaylistOpensWithItsNameAndTracks()
    {
        PlaylistDetail detail = await this._control.GetPlaylistAsync("playlist_id:17", 0, 100, CancellationToken.None);

        Assert.Equal("Notte", detail.Playlist.Name);
        Assert.Equal(3, detail.Playlist.TrackCount);
        Assert.Equal(new string[] { "track_id:13" }, detail.Tracks.Items.Select(track => track.Ref));
    }

    /// <summary>
    /// Each group of the search filters the library by the text
    /// </summary>
    [Fact]
    public async Task SearchFiltersEachGroupByTheText()
    {
        Assert.Equal(2, (await this._control.SearchArtistsAsync(Studio, "notte blu", 0, 100, CancellationToken.None)).Total);
        Assert.Equal(1, (await this._control.SearchAlbumsAsync(Studio, "notte blu", 0, 100, CancellationToken.None)).Total);
        Assert.Equal(2, (await this._control.SearchTracksAsync(Studio, "notte blu", 0, 100, CancellationToken.None)).Total);
        Assert.Equal(2, (await this._control.SearchPlaylistsAsync(Studio, "notte blu", 0, 100, CancellationToken.None)).Total);
        Assert.Equal(1, (await this._control.SearchGenresAsync(Studio, "notte blu", 0, 100, CancellationToken.None)).Total);

        Assert.Equal(new string[] { "artists", "0", "100", "search:notte blu" }, await this.SentAsync(terms => StartsWith(terms, "artists")));
        Assert.Equal(new string[] { "albums", "0", "100", "search:notte blu", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
        Assert.Equal(new string[] { "tracks", "0", "100", "search:notte blu", "tags:adltcKiqes" }, await this.SentAsync(terms => StartsWith(terms, "tracks")));
        Assert.Equal(new string[] { "playlists", "0", "100", "search:notte blu", "tags:u" }, await this.SentAsync(terms => StartsWith(terms, "playlists", "0")));
        Assert.Equal(new string[] { "genres", "0", "100", "search:notte blu" }, await this.SentAsync(terms => StartsWith(terms, "genres")));
    }

    /// <summary>
    /// The items of the library play through <c>playlistcontrol</c>
    /// </summary>
    /// <param name="itemRef">The reference of the item</param>
    /// <param name="action">What happens to the item</param>
    /// <param name="from">The index of the track the playback starts from</param>
    /// <param name="terms">The terms sent</param>
    [Theory]
    [InlineData("album_id:2", ItemAction.PlayNow, 3, new string[] { "playlistcontrol", "cmd:load", "album_id:2", "play_index:3" })]
    [InlineData("playlist_id:17", ItemAction.PlayNow, 0, new string[] { "playlistcontrol", "cmd:load", "playlist_id:17", "play_index:0" })]
    [InlineData("track_id:12", ItemAction.PlayNext, null, new string[] { "playlistcontrol", "cmd:insert", "track_id:12" })]
    [InlineData("genre_id:3", ItemAction.AddToQueue, null, new string[] { "playlistcontrol", "cmd:add", "genre_id:3" })]
    public async Task ItemsPlayThroughPlaylistControl(string itemRef, ItemAction action, int? from, string[] terms)
    {
        PlayResult outcome = await this._control.PlayAsync(Studio, new ItemPlay(itemRef, action, from), CancellationToken.None);

        Assert.Equal(action == ItemAction.PlayNow ? ActionOutcome.NowPlaying : ActionOutcome.None, outcome.Outcome);
        Assert.Equal(terms, await this.SentAsync(sent => StartsWith(sent, "playlistcontrol")));
    }

    /// <summary>
    /// The search adds the matches of the online services after those of the library, opening only the categories of
    /// the services that hold them
    /// </summary>
    [Fact]
    public async Task SearchAddsTheMatchesOfTheServicesAfterThoseOfTheLibrary()
    {
        Page<Album> page = await this._control.SearchAlbumsAsync(Studio, "porto", 0, 100, CancellationToken.None);

        Assert.Equal(2, page.Total);
        Assert.Equal(new string[] { "album_id:2", "globalsearch:ab_porto.1.0.0" }, page.Items.Select(album => album.Ref));
        Assert.Equal("Porto", page.Items[1].Title);
        Assert.Equal("Astra (2019)", page.Items[1].Artist);
        Assert.True(page.Items[1].FromService);
        Assert.Equal(new string[] { "getstring", "MY_MUSIC,ALBUMS,PLUGIN_QOBUZ_RELEASES" }, await this.SentAsync(terms => StartsWith(terms, "getstring")));
        lock (this._requests)
        {
            Assert.DoesNotContain(
                this._requests,
                request => request.Terms.Length > 0
                    && (request.Terms[request.Terms.Length - 1] == "item_id:ab_porto.0" || request.Terms[request.Terms.Length - 1] == "item_id:ab_porto.1.1"));
        }
    }

    /// <summary>
    /// The favorites are folders, contents, sections and albums of the library, and their folders open by id
    /// </summary>
    [Fact]
    public async Task FavoritesAreFoldersContentsSectionsAndAlbumsOfTheLibrary()
    {
        Page<CatalogItem> page = await this._control.GetFavoritesAsync(Studio, 0, 100, CancellationToken.None);

        Assert.Equal(
            new CatalogLine[]
            {
                new CatalogLine(CatalogKind.Folder, false, null),
                new CatalogLine(CatalogKind.Content, true, null),
                new CatalogLine(CatalogKind.Folder, true, null),
                new CatalogLine(CatalogKind.Section, false, null),
                new CatalogLine(CatalogKind.Content, true, "album_id:2"),
                new CatalogLine(CatalogKind.Content, true, null),
            },
            page.Items.Select(item => new CatalogLine(item.Kind, item.Playable, item.Album?.Ref)));
        Assert.Equal("favorites:6a1f02c4.0", page.Items[0].Ref);
        Assert.NotNull(page.Items[1].ImageKey);

        await this._control.GetFolderAsync(Studio, "favorites:0", 0, 100, CancellationToken.None);
        Assert.Equal(new string[] { "favorites", "items", "0", "100", "item_id:0", "want_url:1" }, await this.SentAsync(terms => StartsWith(terms, "favorites", "items")));
    }

    /// <summary>
    /// The favorite albums are the favorites that stand for an album of the library
    /// </summary>
    [Fact]
    public async Task FavoriteAlbumsAreTheFavoritesOfAnAlbumOfTheLibrary()
    {
        Page<Album> page = await this._control.GetFavoriteAlbumsAsync(Studio, 0, 100, CancellationToken.None);

        Assert.Equal(1, page.Total);
        Assert.Equal("album_id:2", Assert.Single(page.Items).Ref);
    }

    /// <summary>
    /// The online services are catalogs, and a server app that is not a service is not found
    /// </summary>
    [Fact]
    public async Task ServicesAreCatalogs()
    {
        Page<Service> services = await this._control.GetServicesAsync(Studio, 0, 100, CancellationToken.None);
        Assert.Equal("qobuz", Assert.Single(services.Items).Ref);
        Assert.Equal("Qobuz", services.Items[0].Name);

        CatalogDetail top = await this._control.GetServiceAsync(Studio, "qobuz", 0, 100, CancellationToken.None);
        Assert.Equal("qobuz:q1.1", Assert.Single(top.Items.Items).Ref);
        Assert.Equal(CatalogKind.Folder, top.Items.Items[0].Kind);

        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(
                () => this._control.GetServiceAsync(Studio, "rescan", 0, 100, CancellationToken.None))).Kind);
    }

    /// <summary>
    /// The internet radio has catalogs of stations, without the one that searches the others
    /// </summary>
    [Fact]
    public async Task RadioHasCatalogsOfStations()
    {
        CatalogDetail top = await this._control.GetRadioAsync(Studio, 0, 100, CancellationToken.None);
        Assert.Equal("local", Assert.Single(top.Items.Items).Ref);
        Assert.Equal("Local Radio", top.Items.Items[0].Title);
        Assert.Equal(CatalogKind.Folder, top.Items.Items[0].Kind);

        CatalogFolder stations = await this._control.GetFolderAsync(Studio, "local:3", 0, 100, CancellationToken.None);
        // What a folder takes comes with its item
        Assert.Null(stations.Playable);
        Assert.Null(stations.Queues);
        Assert.Equal("local:3.0", Assert.Single(stations.Items.Items).Ref);
        Assert.Equal(CatalogKind.Station, stations.Items.Items[0].Kind);
    }

    /// <summary>
    /// The information of an album gathers its tracks: one format, the duration of all, the discs of the album, the
    /// first addition and the folder above the folders of the discs; the year 0 of LMS is no year
    /// </summary>
    [Fact]
    public async Task AlbumInfoGathersItsTracks()
    {
        AlbumInfo info = await this._control.GetAlbumInfoAsync("album_id:2", CancellationToken.None);

        Assert.Equal(new string[] { "tracks", "0", "200", "album_id:2", "tags:doTIuDq" }, await this.SentAsync(terms => StartsWith(terms, "tracks")));
        Assert.Equal(
            new AlbumInfo(null, 241.373 + 198.5 + 302, 3, 2, "FLAC", 96000, 24, false, DateTimeOffset.FromUnixTimeSeconds(1700000000), "/music/Astra/Porto (2019)", null),
            info);
    }

    /// <summary>
    /// Tracks of different formats make an album of mixed formats, without one of its own; tracks that are not files
    /// give no folder, and an album without discs or dates in LMS has none
    /// </summary>
    [Fact]
    public async Task AlbumInfoOfMixedFormatsHasNoFormat()
    {
        AlbumInfo info = await this._control.GetAlbumInfoAsync("album_id:5", CancellationToken.None);

        Assert.Equal(new AlbumInfo(2019, 400, 2, null, null, null, null, true, null, null, null), info);
    }

    /// <summary>
    /// The new and the recently played albums come sorted by LMS
    /// </summary>
    [Fact]
    public async Task NewAndRecentlyPlayedAlbumsAreSortedByLms()
    {
        await this._control.GetNewMusicAsync(0, 100, CancellationToken.None);
        Assert.Equal(new string[] { "albums", "0", "100", "sort:new", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));

        await this._control.GetRecentlyPlayedAsync(0, 100, CancellationToken.None);
        Assert.Equal(new string[] { "albums", "0", "100", "sort:recentlyplayed", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
    }

    /// <summary>
    /// The albums and the tracks take the orders LMS sorts their whole lists by, through the <c>sort</c> of their
    /// queries; the others lists take only their own order, by name
    /// </summary>
    [Fact]
    public async Task LibraryListsTakeTheOrdersOfLms()
    {
        Assert.Equal(new LibrarySort[] { LibrarySort.Name, LibrarySort.Artist, LibrarySort.Year }, this._control.Capabilities.Sorts.Albums);
        Assert.Equal(new LibrarySort[] { LibrarySort.Name, LibrarySort.Album }, this._control.Capabilities.Sorts.Tracks);
        Assert.Equal(new LibrarySort[] { LibrarySort.Name }, this._control.Capabilities.Sorts.Artists);

        await this._control.GetAlbumsAsync(0, 100, LibrarySort.Name, CancellationToken.None);
        Assert.Equal(new string[] { "albums", "0", "100", "sort:album", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
        await this._control.GetAlbumsAsync(0, 100, LibrarySort.Artist, CancellationToken.None);
        Assert.Equal(new string[] { "albums", "0", "100", "sort:artistalbum", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
        await this._control.GetAlbumsAsync(0, 100, LibrarySort.Year, CancellationToken.None);
        Assert.Equal(new string[] { "albums", "0", "100", "sort:yearalbum", "tags:alyjKS" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
        await this._control.GetTracksAsync(0, 100, LibrarySort.Album, CancellationToken.None);
        Assert.Equal(new string[] { "tracks", "0", "100", "sort:albumtrack", "tags:adltcKiqes" }, await this.SentAsync(terms => StartsWith(terms, "tracks")));
        await this._control.GetArtistsAsync(0, 100, LibrarySort.Name, CancellationToken.None);
        Assert.Equal(new string[] { "artists", "0", "100" }, await this.SentAsync(terms => StartsWith(terms, "artists")));

        Assert.Equal(
            ControlErrorKind.NotSupported,
            (await Assert.ThrowsAsync<ControlException>(() => this._control.GetArtistsAsync(0, 100, LibrarySort.Year, CancellationToken.None))).Kind);
        Assert.Equal(
            ControlErrorKind.NotSupported,
            (await Assert.ThrowsAsync<ControlException>(() => this._control.GetAlbumsAsync(0, 100, LibrarySort.Album, CancellationToken.None))).Kind);
    }

    /// <summary>
    /// The artists, the albums and the genres tell where each initial letter starts from the index alone of their query
    /// in their order: the letters start at the running count of the characters before them, the characters before A
    /// start <c>#</c>, those after a letter belong to it, and an index without letters, as the years, has none
    /// </summary>
    [Fact]
    public async Task LibraryListsTellWhereEachLetterStarts()
    {
        Assert.Equal(new LibraryIndexes(true, true, true), this._control.Capabilities.Indexes);

        Assert.Equal(
            new IndexLetter[] { new IndexLetter('#', 0), new IndexLetter('A', 1), new IndexLetter('M', 4) },
            await this._control.GetArtistIndexAsync(null, CancellationToken.None));
        Assert.Equal(new string[] { "artists", "0", "0", "tags:ZZ" }, await this.SentAsync(terms => StartsWith(terms, "artists")));
        Assert.Equal(
            new IndexLetter[] { new IndexLetter('#', 0), new IndexLetter('A', 3), new IndexLetter('C', 6), new IndexLetter('Z', 10) },
            await this._control.GetAlbumIndexAsync(LibrarySort.Artist, CancellationToken.None));
        Assert.Equal(new string[] { "albums", "0", "0", "sort:artistalbum", "tags:ZZ" }, await this.SentAsync(terms => StartsWith(terms, "albums")));
        Assert.Empty(await this._control.GetAlbumIndexAsync(LibrarySort.Year, CancellationToken.None));
        Assert.Empty(await this._control.GetGenreIndexAsync(null, CancellationToken.None));
        Assert.Equal(
            ControlErrorKind.NotSupported,
            (await Assert.ThrowsAsync<ControlException>(() => this._control.GetArtistIndexAsync(LibrarySort.Year, CancellationToken.None))).Kind);
    }

    /// <summary>
    /// The items of the menus play by their ids through the <c>playlist</c> command of their menu
    /// </summary>
    /// <param name="itemRef">The reference of the item</param>
    /// <param name="action">What happens to the item</param>
    /// <param name="from">The index of the item the playback starts from</param>
    /// <param name="terms">The terms sent</param>
    [Theory]
    [InlineData("favorites:2", ItemAction.PlayNext, null, new string[] { "favorites", "playlist", "insert", "item_id:2" })]
    [InlineData("globalsearch:ab_porto.1.0.0", ItemAction.PlayNow, 3, new string[] { "globalsearch", "playlist", "play", "item_id:ab_porto.1.0.0.3", "touchToPlay:1" })]
    [InlineData("local:3.0", ItemAction.AddToQueue, null, new string[] { "local", "playlist", "add", "item_id:3.0" })]
    public async Task ItemsOfMenusPlayByTheirIds(string itemRef, ItemAction action, int? from, string[] terms)
    {
        await this._control.PlayAsync(Studio, new ItemPlay(itemRef, action, from), CancellationToken.None);

        Assert.Equal(terms, await this.SentAsync(sent => StartsWith(sent, null, "playlist")));
    }

    /// <summary>
    /// A reference the control does not read is refused as not found
    /// </summary>
    /// <param name="itemRef">The reference</param>
    [Theory]
    [InlineData("album_id:2;stop")]
    [InlineData("work_id:2")]
    [InlineData("album_id:")]
    public async Task UnknownReferenceIsRefused(string itemRef)
    {
        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(
                () => this._control.PlayAsync(Studio, new ItemPlay(itemRef, ItemAction.PlayNow), CancellationToken.None))).Kind);
    }

    /// <summary>
    /// A playlist is edited by its id
    /// </summary>
    [Fact]
    public async Task PlaylistIsEditedByItsId()
    {
        await this._control.EditPlaylistAsync(new PlaylistEdit.Rename("Alba") { PlaylistRef = "playlist_id:9" }, CancellationToken.None);

        Assert.Contains(this._requests, request => Matches(request.Terms, "playlists", "rename", "playlist_id:9", "newname:Alba"));
    }

    /// <summary>
    /// A new playlist is the empty one LMS creates with the name, and a name already taken is refused
    /// </summary>
    [Fact]
    public async Task PlaylistIsCreatedWithAFreeNameOnly()
    {
        Playlist created = await this._control.CreatePlaylistAsync("Alba", CancellationToken.None);

        Assert.Equal(new Playlist("playlist_id:21", "Alba", 0, null, true, false), created);
        Assert.Contains(this._requests, request => Matches(request.Terms, "playlists", "new", "name:Alba"));
        Assert.Equal(
            ControlErrorKind.Failed,
            (await Assert.ThrowsAsync<ControlException>(() => this._control.CreatePlaylistAsync("Notte", CancellationToken.None))).Kind);
    }

    /// <summary>
    /// The tracks of an item of the library are added one at a time by their addresses, in the order of the item
    /// </summary>
    /// <param name="itemRef">The item</param>
    /// <param name="query">The terms of the query of the tracks</param>
    [Theory]
    [InlineData("album_id:2", new string[] { "tracks", "0", "200", "album_id:2", "sort:tracknum", "tags:u" })]
    [InlineData("artist_id:4", new string[] { "tracks", "0", "200", "artist_id:4", "sort:albumtrack", "tags:u" })]
    [InlineData("track_id:12", new string[] { "tracks", "0", "200", "track_id:12", "tags:u" })]
    [InlineData("playlist_id:17", new string[] { "playlists", "tracks", "0", "200", "playlist_id:17", "tags:u" })]
    public async Task TracksOfAnItemAreAddedByTheirAddresses(string itemRef, string[] query)
    {
        await this._control.EditPlaylistAsync(new PlaylistEdit.AddTracks(itemRef) { PlaylistRef = "playlist_id:9" }, CancellationToken.None);

        lock (this._requests)
        {
            Assert.Contains(this._requests, request => request.Terms.SequenceEqual(query));
            Assert.Equal(
                new string[] { "url:file:///musica/uno.flac", "url:file:///musica/due.flac" },
                this._requests.Where(request => StartsWith(request.Terms, "playlists", "edit", "cmd:add", "playlist_id:9")).Select(request => request.Terms[4]));
        }
    }

    /// <summary>
    /// A genre or an item of a menu is not added to a playlist
    /// </summary>
    /// <param name="itemRef">The item</param>
    [Theory]
    [InlineData("genre_id:3")]
    [InlineData("globalsearch:ab_porto.1.0.0")]
    public async Task OnlyItemsOfTheLibraryAreAdded(string itemRef)
    {
        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(() => this._control.EditPlaylistAsync(
                new PlaylistEdit.AddTracks(itemRef) { PlaylistRef = "playlist_id:9" }, CancellationToken.None))).Kind);
    }

    /// <summary>
    /// A player that left the server leaves the list of the players
    /// </summary>
    [Fact]
    public async Task PlayerThatLeftTheServerIsNotListed()
    {
        this._cometd.SetConnected(Studio, false);
        this._cometd.PushServerStatus("00000001");

        await UntilAsync(() => this._control.Players.Current.Value.Count == 1);
        Assert.Equal(new string[] { "02:00:00:00:00:02" }, this._control.Players.Current.Value.Select(player => player.Id));
    }

    /// <summary>
    /// The images are read from the web server of LMS at the side asked, and a key the control did not give is
    /// not found
    /// </summary>
    [Fact]
    public async Task ImagesAreReadFromTheWebServerOfLms()
    {
        List<string> paths = new List<string>();
        this._lms.Files = async context =>
        {
            lock (paths)
            {
                paths.Add(context.Request.Path + context.Request.QueryString);
            }
            context.Response.ContentType = "image/png";
            await context.Response.Body.WriteAsync(new byte[] { 1, 2, 3 });
        };
        Album album = (await this._control.GetAlbumsAsync(0, 1, null, CancellationToken.None)).Items[0];
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio)?.NowPlaying is not null);

        ControlImage image = await this._control.GetImageAsync(album.ImageKey!, 80, CancellationToken.None);
        await this._control.GetImageAsync(this._control.Snapshot(Studio)!.NowPlaying!.ImageKey!, 700, CancellationToken.None);

        Assert.Equal("image/png", image.ContentType);
        Assert.Equal(new byte[] { 1, 2, 3 }, image.Content);
        Assert.Equal(new string[] { "/music/00909545/cover_80x80.jpg", "/music/a1669444/cover_700x700.jpg" }, paths);
        Assert.Equal(
            ControlErrorKind.NotFound,
            (await Assert.ThrowsAsync<ControlException>(
                () => this._control.GetImageAsync("not-a-key", 80, CancellationToken.None))).Kind);
    }

    /// <summary>
    /// The link of a LuxDSP player sends its volumes as the volume of the mixer of the player and expects their echo;
    /// LMS lists the player with its LuxDSP id while a link of it is open
    /// </summary>
    [Fact]
    public async Task LinkSendsMixerVolumeAndMarksThePlayerUntilReleased()
    {
        PlayerIdentity player = new PlayerIdentity("player-1", "Studio", new MacAddress([0x02, 0, 0, 0, 0, 0x01]));
        await UntilAsync(() => this._control.Players.Current.Value.Any(entry => entry.Id == Studio));

        IPlayerLink link = this._control.Attach(player);

        Assert.Equal(41, link.Send(41));
        await this.SentAsync(terms => Matches(terms, "mixer", "volume", "41"));
        lock (this._requests)
        {
            Assert.Equal(Studio, this._requests.Last(request => StartsWith(request.Terms, "mixer")).Player);
        }
        Assert.Null(link.Failure.Current.Value);
        Assert.Equal("player-1", this._control.Players.Current.Value.Single(entry => entry.Id == Studio).LuxDspPlayerId);
        link.Dispose();
        Assert.Null(this._control.Players.Current.Value.Single(entry => entry.Id == Studio).LuxDspPlayerId);
    }

    /// <summary>
    /// A player attached again before its earlier link is released, as when its actor restarts, stays listed until
    /// its last link is released
    /// </summary>
    [Fact]
    public async Task PlayerStaysMarkedUntilItsLastLinkIsReleased()
    {
        PlayerIdentity player = new PlayerIdentity("player-1", "Studio", new MacAddress([0x02, 0, 0, 0, 0, 0x01]));
        await UntilAsync(() => this._control.Players.Current.Value.Any(entry => entry.Id == Studio));

        IPlayerLink earlier = this._control.Attach(player);
        IPlayerLink later = this._control.Attach(player);
        earlier.Dispose();
        earlier.Dispose();

        Assert.Equal("player-1", this._control.Players.Current.Value.Single(entry => entry.Id == Studio).LuxDspPlayerId);
        later.Dispose();
        Assert.Null(this._control.Players.Current.Value.Single(entry => entry.Id == Studio).LuxDspPlayerId);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The answer of the fake server to a request, chosen by its terms in order; setting the source of Don't Stop The
    /// Music keeps it in <see cref="_provider"/>
    /// </summary>
    /// <param name="terms">The terms of the request</param>
    /// <returns>The answer as JSON</returns>
    private string Answer(string[] terms)
    {
        if (StartsWith(terms, "status"))
            return Fixture.Text("JsonRpc/status.json");
        if (Matches(terms, "playerpref", null, "?"))
            return @"{""result"":{""_p2"":" + JsonSerializer.Serialize(this._provider) + "}}";
        if (Matches(terms, "playerpref", null, null))
        {
            this._provider = terms[2];
            return @"{""result"":{}}";
        }
        if (StartsWith(terms, "favorites", "exists"))
            return @"{""result"":{""exists"":1,""index"":""1""}}";
        if (StartsWith(terms, "favorites", "items", null, null))
            return @"{""result"":{""count"":6,""loop_loop"":[{""id"":""6a1f02c4.0"",""name"":""Sere"",""hasitems"":1,""isaudio"":0},{""id"":""6a1f02c4.1"",""name"":""Notturno"",""type"":""audio"",""image"":""music/00909545/cover"",""hasitems"":0,""isaudio"":1},{""id"":""6a1f02c4.2"",""name"":""Mix"",""type"":""playlist"",""hasitems"":1,""isaudio"":1},{""id"":""6a1f02c4.3"",""name"":""Vuoto"",""type"":""text"",""hasitems"":0,""isaudio"":0},{""id"":""6a1f02c4.4"",""name"":""Porto"",""type"":""playlist"",""url"":""db:album.title=Porto&contributor.name=Astra"",""hasitems"":1,""isaudio"":1},{""id"":""6a1f02c4.5"",""name"":""Altro"",""type"":""playlist"",""url"":""db:album.title=Altro"",""hasitems"":1,""isaudio"":1}]}}";
        if (StartsWith(terms, "apps"))
            return @"{""result"":{""count"":1,""appss_loop"":[{""cmd"":""qobuz"",""name"":""Qobuz"",""icon"":""plugins/Qobuz/html/images/icon.png"",""type"":""xmlbrowser""}]}}";
        if (StartsWith(terms, "radios"))
            return @"{""result"":{""count"":2,""radioss_loop"":[{""cmd"":""local"",""name"":""Local Radio"",""type"":""xmlbrowser""},{""cmd"":""search"",""name"":""Search TuneIn"",""type"":""xmlbrowser_search""}]}}";
        if (Matches(terms, "qobuz", "items", null, null) || Matches(terms, "qobuz", "items", null, null, "want_url:1"))
            return @"{""result"":{""count"":2,""loop_loop"":[{""id"":""q1.0"",""name"":""Search"",""type"":""search"",""hasitems"":1},{""id"":""q1.1"",""name"":""New releases"",""type"":""link"",""hasitems"":1}]}}";
        if (Matches(terms, "local", "items", null, null, "item_id:3", "want_url:1"))
            return @"{""result"":{""count"":1,""loop_loop"":[{""id"":""3.0"",""name"":""Radio Uno"",""type"":""audio"",""isaudio"":1,""hasitems"":0}]}}";
        if (Matches(terms, "getstring", null))
            return @"{""result"":{""MY_MUSIC"":""La mia musica"",""ALBUMS"":""Album"",""PLUGIN_QOBUZ_RELEASES"":""Uscite""}}";
        if (Matches(terms, "globalsearch", "items", null, null, "search:porto"))
            return @"{""result"":{""count"":2,""loop_loop"":[{""id"":""ab_porto.0"",""name"":""La mia musica"",""hasitems"":1},{""id"":""ab_porto.1"",""name"":""Qobuz"",""hasitems"":1}]}}";
        if (Matches(terms, "globalsearch", "items", null, null, "item_id:ab_porto.1"))
            return @"{""result"":{""count"":2,""loop_loop"":[{""id"":""ab_porto.1.0"",""name"":""Uscite"",""hasitems"":1},{""id"":""ab_porto.1.1"",""name"":""Tutto"",""hasitems"":1}]}}";
        if (Matches(terms, "globalsearch", "items", null, null, "item_id:ab_porto.1.0"))
            return @"{""result"":{""count"":1,""loop_loop"":[{""id"":""ab_porto.1.0.0"",""name"":""Porto\nAstra (2019)"",""type"":""playlist"",""hasitems"":1,""isaudio"":1}]}}";
        if (Matches(terms, "artists", "0", "0", "tags:ZZ"))
            return @"{""result"":{""indexList"":[[""#"",1],[""A"",3],[""M"",""2""]]}}";
        if (Matches(terms, "albums", "0", "0", "sort:artistalbum", "tags:ZZ"))
            return @"{""result"":{""indexList"":[[1,2],[""!"",1],[""A"",3],[""C"",""4""],[""Z"",1],[""~"",2]]}}";
        if (Matches(terms, "albums", "0", "0", "sort:yearalbum", "tags:ZZ"))
            return @"{""result"":{""indexList"":[[1987,2],[2019,1]]}}";
        if (Matches(terms, "genres", "0", "0", "tags:ZZ"))
            return @"{""result"":{}}";
        if (Matches(terms, "artists", "0", "1", "artist_id:4"))
            return @"{""result"":{""count"":1,""artists_loop"":[{""id"":4,""artist"":""Astra""}]}}";
        if (Matches(terms, "artists", "0", "1", null))
            return @"{""result"":{""count"":0}}";
        if (StartsWith(terms, "artists"))
            return @"{""result"":{""count"":2,""artists_loop"":[{""id"":4,""artist"":""Astra""},{""id"":""6"",""artist"":""Mare""}]}}";
        if (StartsWith(terms, "genres"))
            return @"{""result"":{""count"":1,""genres_loop"":[{""id"":3,""genre"":""Jazz""}]}}";
        if (StartsWith(terms, "albums", "0", "1", "album_id:2"))
            return @"{""result"":{""count"":1,""albums_loop"":[{""id"":2,""album"":""Porto"",""artist"":""Astra"",""artist_id"":4,""year"":0,""artwork_track_id"":""00909545""}]}}";
        if (StartsWith(terms, "albums"))
            return @"{""result"":{""count"":1,""albums_loop"":[{""id"":2,""album"":""Porto"",""artist"":""Astra"",""year"":""2019"",""artwork_track_id"":""00909545""}]}}";
        if (StartsWith(terms, "playlists", "new", "name:Notte"))
            return @"{""result"":{""overwritten_playlist_id"":17}}";
        if (StartsWith(terms, "playlists", "new"))
            return @"{""result"":{""playlist_id"":21}}";
        if ((StartsWith(terms, "tracks") || StartsWith(terms, "playlists", "tracks")) && terms[terms.Length - 1] == "tags:u")
            return @"{""result"":{""count"":2,""titles_loop"":[{""id"":12,""url"":""file:///musica/uno.flac""},{""id"":13,""url"":""file:///musica/due.flac""}],""playlisttracks_loop"":[{""id"":12,""url"":""file:///musica/uno.flac""},{""id"":13,""url"":""file:///musica/due.flac""}]}}";
        if (Matches(terms, "tracks", "0", "200", "album_id:2", "tags:doTIuDq"))
            return @"{""result"":{""count"":3,""titles_loop"":[{""id"":21,""title"":""Uno"",""duration"":""241.373"",""type"":""flc"",""samplerate"":""96000"",""samplesize"":""24"",""url"":""file:///music/Astra/Porto%20(2019)/CD1/01%20Uno.flac"",""addedTime"":""1700000500"",""disccount"":""2""},{""id"":22,""title"":""Due"",""duration"":198.5,""type"":""flc"",""samplerate"":96000,""samplesize"":24,""url"":""file:///music/Astra/Porto%20(2019)/CD1/02%20Due.flac"",""addedTime"":1700000000,""disccount"":2},{""id"":23,""title"":""Tre"",""duration"":302,""type"":""flc"",""samplerate"":96000,""samplesize"":24,""url"":""file:///music/Astra/Porto%20(2019)/CD2/01%20Tre.flac"",""addedTime"":1700000900,""disccount"":2}]}}";
        if (Matches(terms, "tracks", "0", "200", "album_id:5", "tags:doTIuDq"))
            return @"{""result"":{""count"":2,""titles_loop"":[{""id"":31,""title"":""Quattro"",""duration"":180,""type"":""flc"",""samplerate"":44100,""samplesize"":16,""url"":""qobuz://31.flac""},{""id"":32,""title"":""Cinque"",""duration"":220,""type"":""flc"",""samplerate"":96000,""samplesize"":24,""url"":""qobuz://32.flac""}]}}";
        if (StartsWith(terms, "tracks"))
            return @"{""result"":{""count"":2,""titles_loop"":[{""id"":12,""title"":""Uno"",""artist"":""Astra"",""album"":""Porto"",""album_id"":2,""artist_id"":4,""duration"":30,""tracknum"":""1"",""disc"":""2"",""disccount"":""2"",""coverid"":""00909545""},{""id"":13,""title"":""Due"",""duration"":41.5,""disc"":""1"",""disccount"":""1""}]}}";
        if (StartsWith(terms, "playlists", "tracks", null, "0"))
            return @"{""result"":{""count"":3,""playlisttracks_loop"":[{""id"":12}]}}";
        if (StartsWith(terms, "playlists", "tracks"))
            return @"{""result"":{""count"":3,""__playlistTitle"":""Notte"",""playlisttracks_loop"":[{""playlist index"":0,""id"":13,""title"":""Due"",""artist"":""Astra"",""album"":""Porto""}]}}";
        if (StartsWith(terms, "playlists", null, null) && terms.Length >= 4 && terms[terms.Length - 1] == "tags:u")
            return @"{""result"":{""count"":2,""playlists_loop"":[{""id"":17,""playlist"":""Notte""},{""id"":""18"",""playlist"":""Alba""}]}}";
        return @"{""result"":{}}";
    }

    /// <summary>
    /// The terms of the last request that satisfy <paramref name="match"/>, once the fake server received it
    /// </summary>
    /// <param name="match">The condition on the terms</param>
    /// <returns>The terms</returns>
    private async Task<string[]> SentAsync(Func<string[], bool> match)
    {
        string[]? found = null;
        await UntilAsync(() =>
        {
            lock (this._requests)
            {
                found = this._requests.Select(request => request.Terms).LastOrDefault(match);
            }
            return found is not null;
        });
        return found!;
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> holds, failing after <see cref="s_patience"/>
    /// </summary>
    /// <param name="condition">The condition, checked every 20 ms</param>
    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(s_patience);
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }

    /// <summary>
    /// Whether <paramref name="terms"/> start with <paramref name="prefix"/>
    /// </summary>
    /// <param name="terms">The terms of a request</param>
    /// <param name="prefix">The first terms, <see langword="null"/> for any term</param>
    /// <returns><see langword="true"/> when the terms are at least as many as the prefix and match it</returns>
    private static bool StartsWith(string[] terms, params string?[] prefix)
    {
        if (terms.Length < prefix.Length)
            return false;

        for (int index = 0; index < prefix.Length; index++)
        {
            if (prefix[index] is not null && terms[index] != prefix[index])
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="terms"/> are exactly <paramref name="pattern"/>
    /// </summary>
    /// <param name="terms">The terms of a request</param>
    /// <param name="pattern">The terms, <see langword="null"/> for any term</param>
    /// <returns><see langword="true"/> when the terms are as many as the pattern and match it</returns>
    private static bool Matches(string[] terms, params string?[] pattern)
    {
        return terms.Length == pattern.Length && StartsWith(terms, pattern);
    }

    #endregion

    #region Nested types

    /// <summary>
    /// A JSON-RPC request received by the fake server
    /// </summary>
    /// <param name="Player">The player of the request</param>
    /// <param name="Terms">The terms of the request</param>
    private sealed record SentRequest(string Player, string[] Terms);

    /// <summary>
    /// The references of a queue item
    /// </summary>
    /// <param name="Ref">The reference of the track</param>
    /// <param name="AlbumRef">The reference of its album</param>
    /// <param name="ArtistRef">The reference of its artist</param>
    private sealed record ItemRefs(string? Ref, string? AlbumRef, string? ArtistRef);

    /// <summary>
    /// What a test checks of a catalog item
    /// </summary>
    /// <param name="Kind">The kind of the item</param>
    /// <param name="Playable">Whether it plays</param>
    /// <param name="AlbumRef">The reference of the album it stands for</param>
    private sealed record CatalogLine(CatalogKind Kind, bool Playable, string? AlbumRef);

    #endregion
}
