// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Control;
using LuxDsp.Sources;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The control of LMS players against a fake server that answers with the captures of LMS: the players and the state of
/// a followed player, the format of the albums, the other albums of an artist, the shuffled playing of an album, the
/// clearing of the queue, the radio and the volume sent to LMS
/// </summary>
public sealed class LmsPlayerControlTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player Studio of the fixtures
    /// </summary>
    private const string Studio = "02:00:00:00:00:01";

    /// <summary>
    /// The LuxDSP player that is Studio
    /// </summary>
    private const string StudioPlayer = "studio";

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
    /// The sources of Don't Stop The Music the control keeps
    /// </summary>
    private readonly MemoryRadioSources _radioSources = new MemoryRadioSources();

    /// <summary>
    /// The terms of the requests to the fake server, in their order
    /// </summary>
    private readonly ConcurrentQueue<string[]> _requests = new ConcurrentQueue<string[]>();

    /// <summary>
    /// The answers a test gives in place of those of <see cref="Answer"/>, by the first term of the request;
    /// <see langword="null"/> fails the request
    /// </summary>
    private readonly ConcurrentDictionary<string, Func<string[], string?>> _answers =
        new ConcurrentDictionary<string, Func<string[], string?>>();

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The control under test
    /// </summary>
    private LmsPlayerControl _control = null!;

    /// <summary>
    /// The link of the LuxDSP player that is Studio
    /// </summary>
    private IPlayerLink _studio = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server and the control with Studio as a LuxDSP player, and waits until the control lists it
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(null);
        this._lms.Cometd = this._cometd.HandleAsync;
        this._lms.JsonRpc = async context =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
            string[] terms = body.RootElement.GetProperty("params")[1].EnumerateArray().Select(term => term.ToString()).ToArray();
            this._requests.Enqueue(terms);
            context.Response.ContentType = "application/json";
            string? answer = this._answers.GetValueOrDefault(terms[0], Answer)(terms);
            if (answer is null)
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            else
                await context.Response.WriteAsync(answer);
        };
        this._control = new LmsPlayerControl(this._lms.Server, this._radioSources, NullLogger.Instance);
        this._studio = this._control.Attach(new PlayerIdentity(StudioPlayer, "Studio", new MacAddress([0x02, 0, 0, 0, 0, 0x01]), false));
        await UntilAsync(() => this._control.Players.Current.Value.Count == 1);
    }

    /// <summary>
    /// Stops the control, then the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        this._studio.Dispose();
        await this._control.DisposeAsync();
        await this._lms.DisposeAsync();
    }

    /// <summary>
    /// The players and the state of the connection come from the server status, which lists only the LuxDSP players
    /// </summary>
    [Fact]
    public void PlayersAndStateComeFromTheServerStatus()
    {
        Assert.Equal(ControlState.Connected, this._control.State.Current.Value);
        Assert.Equal(new PlayerEntry[] { new PlayerEntry(Studio, "Studio", true, StudioPlayer) }, this._control.Players.Current.Value);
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
            return current is not null && current.Queue.RemainingSeconds is not null && current.NowPlaying is not null;
        });

        PlayerSnapshot snapshot = this._control.Snapshot(Studio)!;
        Assert.Equal("Studio", snapshot.Player.Name);
        Assert.Equal(PlayState.Loading, snapshot.Player.State);
        Assert.True(snapshot.Player.Shuffle);
        Assert.Equal(RepeatMode.All, snapshot.Player.Repeat);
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
    /// A filtered page of the albums searches LMS without waiting for the formats; the formats read apart are those of
    /// the first tracks, each read once, and the pages after carry them
    /// </summary>
    [Fact]
    public async Task AlbumFormatsComeApartFromTheFirstTracks()
    {
        Page<Album> before = await this._control.GetAlbumsAsync(0, 2, LibrarySort.Year, "porto", CancellationToken.None);
        Assert.DoesNotContain(this._requests, terms => terms[0] == "tracks");

        IReadOnlyList<AlbumFormat> formats = await this._control.GetAlbumFormatsAsync(["album_id:3", "album_id:4"], CancellationToken.None);
        await this._control.GetAlbumFormatsAsync(["album_id:3", "album_id:4"], CancellationToken.None);
        Page<Album> after = await this._control.GetAlbumsAsync(0, 2, LibrarySort.Year, "porto", CancellationToken.None);

        Assert.All(before.Items, album => Assert.Null(album.Codec));
        Assert.Contains(new string[] { "albums", "0", "2", "sort:yearalbum", "search:porto", "tags:alyjKS" }, this._requests);
        Assert.Equal(
            new AlbumFormat[] { new AlbumFormat("album_id:3", "FLAC", 96000, 24, false), new AlbumFormat("album_id:4", "MP3", 44100, null, false) },
            formats);
        Assert.Equal(
            new string[][]
            {
                new string[] { "tracks", "0", "1", "album_id:3", "sort:tracknum", "tags:TIo" },
                new string[] { "tracks", "0", "1", "album_id:4", "sort:tracknum", "tags:TIo" },
            },
            this._requests.Where(terms => terms[0] == "tracks").OrderBy(terms => terms[3], StringComparer.Ordinal));
        Assert.Equal(new string?[] { "FLAC", "MP3" }, after.Items.Select(album => album.Codec));
    }

    /// <summary>
    /// The other albums of the artist of an album are those it is the album artist of, compilations out, by title, and
    /// leave the album out
    /// </summary>
    [Fact]
    public async Task ArtistAlbumsLeaveOutAppearancesAndTheAlbum()
    {
        ArtistDetail detail = await this._control.GetArtistAlbumsAsync("album_id:3", 0, 20, CancellationToken.None);

        Assert.Equal("artist_id:7", detail.Artist.Ref);
        Assert.Equal(new string[] { "album_id:4" }, detail.Albums.Items.Select(album => album.Ref));
        Assert.Equal(1, detail.Albums.Total);
        Assert.Contains(new string[] { "albums", "0", "200", "artist_id:7", "role_id:ALBUMARTIST", "compilation:0", "sort:album", "tags:alyjKS" }, this._requests);
    }

    /// <summary>
    /// The other albums of an artist with more than LMS gives at a time are read to the end, and none is missing
    /// </summary>
    [Fact]
    public async Task EveryAlbumOfAnArtistIsReached()
    {
        const int Albums = 450;
        this._answers["albums"] = terms =>
        {
            if (!terms.Contains("artist_id:7"))
                return Answer(terms);

            int offset = int.Parse(terms[1], CultureInfo.InvariantCulture);
            int count = Math.Min(int.Parse(terms[2], CultureInfo.InvariantCulture), Albums - offset);
            IEnumerable<string> albums = Enumerable.Range(offset, count).Select(id => $@"{{""id"":{id},""album"":""{id}""}}");
            return $@"{{""result"":{{""count"":{Albums},""albums_loop"":[{string.Join(',', albums)}]}}}}";
        };

        ArtistDetail detail = await this._control.GetArtistAlbumsAsync("album_id:3", 190, 50, CancellationToken.None);

        Assert.Equal(Enumerable.Range(191, 50).Select(id => $"album_id:{id}"), detail.Albums.Items.Select(album => album.Ref));
        Assert.Equal(Albums - 1, detail.Albums.Total);
    }

    /// <summary>
    /// A favorite that stands for an album of the library finds it without reading any format
    /// </summary>
    [Fact]
    public async Task FavoriteAlbumReadsNoFormat()
    {
        Page<CatalogItem> favorites = await this._control.GetFavoritesAsync(Studio, 0, 10, CancellationToken.None);

        Assert.Equal("album_id:3", Assert.Single(favorites.Items).Album!.Ref);
        Assert.DoesNotContain(this._requests, terms => terms[0] == "tracks");
    }

    /// <summary>
    /// An album plays shuffled with the shuffle of the player turned on before the album loads
    /// </summary>
    [Fact]
    public async Task ShuffledAlbumTurnsShuffleOnBeforeLoading()
    {
        PlayResult result = await this._control.PlayAsync(Studio, new ItemPlay("album_id:3", ItemAction.PlayShuffled), CancellationToken.None);

        Assert.Equal(ActionOutcome.NowPlaying, result.Outcome);
        Assert.Equal(
            new string[][] { new string[] { "playlist", "shuffle", "1" }, new string[] { "playlistcontrol", "cmd:load", "album_id:3" } },
            this._requests.Where(terms => terms[0] is "playlist" or "playlistcontrol"));
    }

    /// <summary>
    /// The name of the file of another playlist is taken, for a new one and for a renamed one, and a playlist keeps a
    /// name of its own file. LMS tries each name once, and the operation that follows tries it no more.
    /// </summary>
    [Fact]
    public async Task ThePlaylistWithTheFileOfANameStays()
    {
        foreach (string? renamed in new string?[] { null, "playlist_id:12" })
        {
            ControlException taken = await Assert.ThrowsAsync<ControlException>(
                () => this._control.CheckPlaylistNameAsync("Rock/Pop", renamed, CancellationToken.None));
            Assert.Equal(ControlErrorKind.PlaylistExists, taken.Kind);
        }
        await this._control.CheckPlaylistNameAsync("Rock/Pop", "playlist_id:11", CancellationToken.None);
        Assert.Equal(3, this._requests.Count(IsTry));

        await this._control.ExecuteAsync(Studio, new PlayerCommand.SaveQueue("New"), CancellationToken.None);
        PlaylistEdit rename = new PlaylistEdit.Rename("Rock/Pop") { PlaylistRef = "playlist_id:11" };
        await this._control.EditPlaylistAsync(rename, CancellationToken.None);
        Assert.Equal(3, this._requests.Count(IsTry));

        static bool IsTry(string[] terms) => terms.Contains("dry_run:1");
    }

    /// <summary>
    /// Clearing the queue deletes the tracks after the current one and then the ones before it, from the last back, and
    /// keeps the current track
    /// </summary>
    [Fact]
    public async Task ClearingDeletesEveryTrackButTheCurrentOne()
    {
        await this._control.ExecuteAsync(Studio, new PlayerCommand.ClearQueue(), CancellationToken.None);

        Assert.Equal(
            new string[][] { new string[] { "playlist", "delete", "2" }, new string[] { "playlist", "delete", "0" } },
            this._requests.Where(terms => terms[0] == "playlist"));
    }

    /// <summary>
    /// A track that ends while the queue is cleared goes too: only the one playing at the end stays
    /// </summary>
    [Fact]
    public async Task ClearingDeletesTheTrackThatEndsMeanwhile()
    {
        this._answers["status"] = terms =>
        {
            int current = this._requests.Any(sent => sent.SequenceEqual(["playlist", "delete", "3"])) ? 2 : 1;
            return $@"{{""result"":{{""playlist_tracks"":4,""playlist_cur_index"":{current}}}}}";
        };

        await this._control.ExecuteAsync(Studio, new PlayerCommand.ClearQueue(), CancellationToken.None);

        Assert.Equal(
            new string[][]
            {
                new string[] { "playlist", "delete", "3" }, new string[] { "playlist", "delete", "1" },
                new string[] { "playlist", "delete", "0" },
            },
            this._requests.Where(terms => terms[0] == "playlist"));
    }

    /// <summary>
    /// The radio stays as last read while LMS does not tell its source
    /// </summary>
    [Fact]
    public async Task TheRadioStaysOnWhenItsSourceIsNotRead()
    {
        this._answers["playerpref"] = _ => Fixture.Text("JsonRpc/dontstopthemusic_provider.json");
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() => this._control.Snapshot(Studio)?.Player.Radio == RadioState.On);

        // The favorite of the track after is read once the source of the radio was
        this._answers["playerpref"] = _ => null;
        this._answers["favorites"] = _ => @"{""result"":{""exists"":1}}";
        this._cometd.Push("00000001", "Cometd/playerstatus_event.json", "Cometd/favorites_event.json");
        await UntilAsync(() => this._control.Snapshot(Studio)?.NowPlaying?.Favorite == true);

        Assert.Equal(RadioState.On, this._control.Snapshot(Studio)!.Player.Radio);
    }

    /// <summary>
    /// A volume taken on the device goes to LMS, which sends it back; the failure of one not taken ends with the next
    /// one taken
    /// </summary>
    [Fact]
    public async Task AVolumeOfTheDeviceGoesToLms()
    {
        Assert.Equal(1, this._studio.Send(1));
        await UntilAsync(() => this._requests.Any(terms => terms.SequenceEqual(["mixer", "volume", "1"])));
        Assert.Null(this._studio.Failure.Current.Value);

        this._answers["mixer"] = _ => null;
        Assert.Equal(2, this._studio.Send(2));
        await UntilAsync(() => this._studio.Failure.Current.Value == "lms_volume_not_sent");

        this._answers.Clear();
        Assert.Equal(1, this._studio.Send(1));
        await UntilAsync(() => this._studio.Failure.Current.Value is null);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The answer of the fake server to a request: the captured status for a status, the first album with its artist,
    /// two albums for the other albums and their first tracks, the artist, a favorite of the first album, two playlists
    /// with the first in the file of <c>Rock/Pop</c>, an empty result otherwise
    /// </summary>
    /// <param name="terms">The terms of the request</param>
    /// <returns>The answer as JSON</returns>
    private static string Answer(string[] terms)
    {
        return terms.FirstOrDefault() switch
        {
            "status" => Fixture.Text("JsonRpc/status.json"),
            "albums" when terms.Contains("album_id:3") => @"{""result"":{""count"":1,""albums_loop"":[{""id"":3,""album"":""Porto"",""artist_id"":7}]}}",
            "albums" => @"{""result"":{""count"":2,""albums_loop"":[{""id"":3,""album"":""Porto""},{""id"":4,""album"":""Porto vecchio""}]}}",
            "tracks" when terms.Contains("album_id:3") => @"{""result"":{""count"":9,""titles_loop"":[{""id"":5,""title"":""Mareggiata"",""type"":""flc"",""samplerate"":""96000"",""samplesize"":""24""}]}}",
            "tracks" => @"{""result"":{""count"":7,""titles_loop"":[{""id"":8,""title"":""Molo"",""type"":""mp3"",""samplerate"":""44100""}]}}",
            "artists" => @"{""result"":{""count"":1,""artists_loop"":[{""id"":7,""artist"":""Mareggiata""}]}}",
            "favorites" => @"{""result"":{""count"":1,""loop_loop"":[{""id"":""0"",""name"":""Porto"",""isaudio"":1,""url"":""db:album.title=Porto""}]}}",
            "playlists" when terms.Contains("dry_run:1") && terms.Contains("newname:Rock/Pop") => @"{""result"":{""overwritten_playlist_id"":11}}",
            "playlists" when terms[1] == "0" => @"{""result"":{""count"":2,""playlists_loop"":[{""id"":11,""playlist"":""Rock Pop""},{""id"":12,""playlist"":""Jazz""}]}}",
            _ => @"{""result"":{}}",
        };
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

    #endregion

    #region Nested classes

    /// <summary>
    /// The references of a queue item
    /// </summary>
    /// <param name="Ref">The reference of the track</param>
    /// <param name="AlbumRef">The reference of its album</param>
    /// <param name="ArtistRef">The reference of its artist</param>
    private sealed record ItemRefs(string? Ref, string? AlbumRef, string? ArtistRef);

    #endregion
}
