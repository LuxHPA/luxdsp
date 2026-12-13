using Microsoft.AspNetCore.Http;
using System.Net;
using System.Text;
using System.Text.Json;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The JSON-RPC client of LMS against a fake server: the requests it composes and the answers it reads
/// </summary>
public sealed class LmsRpcClientTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player of the requests
    /// </summary>
    private const string Player = "02:00:00:00:00:01";

    #endregion

    #region Static fields

    /// <summary>
    /// The credentials of the fake server, with a non-ASCII character and a colon in the password
    /// </summary>
    private static readonly Credentials s_credentials = new Credentials("lux", "pässword:1");

    #endregion

    #region Fields

    /// <summary>
    /// The requests received by the fake server: authorization, content type and body
    /// </summary>
    private readonly List<ReceivedRequest> _requests = new List<ReceivedRequest>();

    /// <summary>
    /// The HTTP client of the clients under test
    /// </summary>
    private readonly HttpClient _http = new HttpClient();

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The answer of the fake server to every request
    /// </summary>
    private string _answer = @"{""id"":1,""method"":""slim.request"",""params"":[],""result"":{}}";

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server, which records each request and answers with <see cref="_answer"/>
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(s_credentials);
        this._lms.JsonRpc = async context =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
            lock (this._requests)
            {
                this._requests.Add(new ReceivedRequest(context.Request.Headers.Authorization, context.Request.ContentType, body.RootElement.Clone()));
            }
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(this._answer);
        };
    }

    /// <summary>
    /// Releases the HTTP client and stops the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        this._http.Dispose();
        await this._lms.DisposeAsync();
    }

    /// <summary>
    /// A request is a <c>slim.request</c> in JSON with the player, the terms and basic authentication
    /// </summary>
    [Fact]
    public async Task RequestIsSlimRequestWithBasicAuth()
    {
        this._answer = Fixture.Text("JsonRpc/status.json");

        await this.Client().GetStatusAsync(Player, 0, 3);

        ReceivedRequest request = Assert.Single(this._requests);
        JsonElement body = request.Body;
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("lux:pässword:1"))}", request.Authorization);
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal(JsonValueKind.Number, body.GetProperty("id").ValueKind);
        Assert.Equal("slim.request", body.GetProperty("method").GetString());
        Assert.Equal(Player, body.GetProperty("params")[0].GetString());
        Assert.Equal(new string[] { "status", "0", "3", "tags:acdelsKNtuxy" }, body.GetProperty("params")[1].EnumerateArray().Select(term => term.GetString()!).ToArray());
    }

    /// <summary>
    /// A server without credentials receives requests without authorization
    /// </summary>
    [Fact]
    public async Task WithoutCredentialsNoAuthorizationIsSent()
    {
        await new LmsRpcClient(this._lms.Server with { Credentials = null }, this._http).PlayAsync(Player);

        Assert.Null(Assert.Single(this._requests).Authorization);
    }

    /// <summary>
    /// Credentials the server refuses fail the request with the status 401
    /// </summary>
    [Fact]
    public async Task RefusedCredentialsFailWith401()
    {
        this._lms.JsonRpc = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"Lyrion Music Server\"";
            return Task.CompletedTask;
        };

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => this.Client().PlayAsync(Player));

        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    /// <summary>
    /// Each command is sent to its player, or to the server, with the terms of the LMS CLI
    /// </summary>
    /// <param name="command">The name of the case in <see cref="Commands"/></param>
    /// <param name="playerId">The player the request is for, empty for the server</param>
    /// <param name="terms">The terms of the request</param>
    [Theory]
    [MemberData(nameof(Commands))]
    public async Task CommandsAreComposedAsTerms(string command, string playerId, string[] terms)
    {
        LmsRpcClient client = this.Client();
        Task request;
        switch (command)
        {
            case "pause":
                request = client.PauseAsync(Player, true);
                break;
            case "resume":
                request = client.PauseAsync(Player, false);
                break;
            case "stop":
                request = client.StopAsync(Player);
                break;
            case "index":
                request = client.PlayIndexAsync(Player, 4);
                break;
            case "next":
                request = client.NextAsync(Player);
                break;
            case "previous":
                request = client.PreviousAsync(Player);
                break;
            case "seek":
                request = client.SeekAsync(Player, 73.5);
                break;
            case "shuffle":
                request = client.SetShuffleAsync(Player, LmsShuffle.Songs);
                break;
            case "repeat":
                request = client.SetRepeatAsync(Player, LmsRepeat.All);
                break;
            case "volume":
                request = client.SetVolumeAsync(Player, 42);
                break;
            case "volume up":
                request = client.ChangeVolumeAsync(Player, 2.5);
                break;
            case "volume down":
                request = client.ChangeVolumeAsync(Player, -5);
                break;
            case "mute":
                request = client.SetMutingAsync(Player, true);
                break;
            case "move":
                request = client.MoveInQueueAsync(Player, 3, 0);
                break;
            case "delete":
                request = client.DeleteFromQueueAsync(Player, 2);
                break;
            case "clear":
                request = client.ClearQueueAsync(Player);
                break;
            case "save":
                request = client.SaveQueueAsync(Player, "Sera: estate");
                break;
            case "load":
                request = client.PlaylistControlAsync(Player, LmsPlaylistControl.Load, Selection("album_id", "77"));
                break;
            case "insert":
                request = client.PlaylistControlAsync(Player, LmsPlaylistControl.Insert, Selection("track_id", "4013"));
                break;
            case "add":
                request = client.PlaylistControlAsync(Player, LmsPlaylistControl.Add, Selection("playlist_id", "9"));
                break;
            case "menu":
                request = client.GetMenuAsync(Player, "globalsearch", new string[] { "search:città aperta" }, 0, 50);
                break;
            case "menu item":
                request = client.PlayMenuItemAsync(Player, "favorites", LmsPlaylistControl.Insert, "2.1", false);
                break;
            case "menu item following":
                request = client.PlayMenuItemAsync(Player, "globalsearch", LmsPlaylistControl.Load, "fc61eba6_Ton.0.1.3", true);
                break;
            case "strings":
                request = client.GetStringsAsync(new string[] { "MY_MUSIC", "ARTISTS" });
                break;
            case "apps":
                request = client.GetAppsAsync(0, 50);
                break;
            case "radios":
                request = client.GetRadiosAsync();
                break;
            case "playlists":
                request = client.GetPlaylistsAsync(0, 50, new string[] { "search:sera" }, "ux");
                break;
            case "playlist tracks":
                request = client.GetPlaylistTracksAsync("9", 0, 50, "acdlt");
                break;
            case "playlist new":
                request = client.CreatePlaylistAsync("Sera: estate");
                break;
            case "playlist add":
                request = client.AddPlaylistTrackAsync("9", "file:///musica/sera.flac");
                break;
            case "playlist rename":
                request = client.RenamePlaylistAsync("9", "Notte");
                break;
            case "playlist delete":
                request = client.DeletePlaylistAsync("9");
                break;
            case "playlist move":
                request = client.MovePlaylistTrackAsync("9", 4, 1);
                break;
            case "playlist remove":
                request = client.DeletePlaylistTrackAsync("9", 4);
                break;
            case "favorite add":
                request = client.AddFavoriteAsync("qobuz://90210.flac", "Notturno");
                break;
            case "favorite delete":
                request = client.DeleteFavoriteAsync("2.1");
                break;
            case "favorite exists":
                request = client.FindFavoriteAsync("4013");
                break;
            case "artists":
                request = client.GetArtistsAsync(0, 50, new string[] { "artist_id:4" });
                break;
            case "albums":
                request = client.GetAlbumsAsync(0, 50, new string[] { "genre_id:3" }, "alyjK");
                break;
            case "tracks":
                request = client.GetTracksAsync(0, 50, new string[] { "album_id:2", "sort:tracknum" }, "adltcK");
                break;
            case "genres":
                request = client.GetGenresAsync(0, 50, Array.Empty<string>());
                break;
            case "provider":
                request = client.GetDontStopTheMusicProviderAsync(Player);
                break;
            case "provider set":
                request = client.SetDontStopTheMusicProviderAsync(Player, "PLUGIN_RANDOM_TRACK");
                break;
            case "provider off":
                request = client.SetDontStopTheMusicProviderAsync(Player, null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
        await request;

        JsonElement body = Assert.Single(this._requests).Body;
        Assert.Equal(playerId, body.GetProperty("params")[0].GetString());
        Assert.Equal(terms, body.GetProperty("params")[1].EnumerateArray().Select(term => term.GetString()!).ToArray());
    }

    /// <summary>
    /// The status of a player is read with its fields and its playlist
    /// </summary>
    [Fact]
    public async Task StatusIsRead()
    {
        this._answer = Fixture.Text("JsonRpc/status.json");

        LmsPlayerStatus status = await this.Client().GetStatusAsync(Player, 0, 3);

        Assert.Equal("Studio", status.PlayerName);
        Assert.True(status.PlayerConnected);
        Assert.True(status.Power);
        Assert.Equal(LmsPlayMode.Play, status.Mode);
        Assert.True(status.WaitingToPlay);
        Assert.Equal(0, status.Time);
        Assert.Equal(24.5, status.Duration);
        Assert.True(status.CanSeek);
        Assert.Equal(35, status.MixerVolume);
        Assert.Equal(LmsRepeat.All, status.Repeat);
        Assert.Equal(LmsShuffle.Songs, status.Shuffle);
        Assert.Equal(1, status.PlaylistCurrentIndex);
        Assert.Equal(1796426023.46259, status.PlaylistTimestamp);
        Assert.Equal(3, status.PlaylistTracks);
        Assert.True(status.DigitalVolumeControl);
        Assert.NotNull(status.Playlist);
        Assert.Equal(3, status.Playlist.Count);

        LmsTrack first = status.Playlist[0];
        Assert.Equal(0, first.PlaylistIndex);
        Assert.Equal("4", first.Id);
        Assert.Equal("Intro", first.Title);
        Assert.Equal("Città Aperta", first.Artist);
        Assert.Equal("4", first.ArtistId);
        Assert.Equal("3", first.AlbumId);
        Assert.Equal(9.3, first.Duration);
        Assert.Equal("a1669444", first.CoverId);
        Assert.Equal("1", first.TrackNumber);
        Assert.False(first.Remote);

        Assert.Equal("2", status.Playlist[1].TrackNumber);
        LmsTrack last = status.Playlist[2];
        Assert.Equal("6", last.Id);
        Assert.Equal("Ensemble Lago", last.Artist);
        Assert.Equal("4", last.AlbumId);
        Assert.Null(last.CoverId);
    }

    /// <summary>
    /// Mode, repeat, shuffle and track count are read when LMS sends them as strings
    /// </summary>
    [Fact]
    public async Task ModesAreReadAsNumbersOrStrings()
    {
        this._answer = @"{""id"":1,""method"":""slim.request"",""params"":[],""result"":{""mode"":""stop"",""playlist repeat"":""1"",""playlist shuffle"":""2"",""playlist_tracks"":""0""}}";

        LmsPlayerStatus status = await this.Client().GetStatusAsync(Player, null, 1);

        Assert.Equal(LmsPlayMode.Stop, status.Mode);
        Assert.Equal(LmsRepeat.Song, status.Repeat);
        Assert.Equal(LmsShuffle.Albums, status.Shuffle);
        Assert.Equal(0, status.PlaylistTracks);
        Assert.Null(status.Playlist);
    }

    /// <summary>
    /// The source of Don't Stop The Music is read, and is absent when off, unset or empty
    /// </summary>
    [Fact]
    public async Task DontStopTheMusicProviderIsRead()
    {
        this._answer = Fixture.Text("JsonRpc/dontstopthemusic_provider.json");
        Assert.Equal("PLUGIN_RANDOM_TRACK", await this.Client().GetDontStopTheMusicProviderAsync(Player));

        this._answer = Fixture.Text("JsonRpc/dontstopthemusic_off.json");
        Assert.Null(await this.Client().GetDontStopTheMusicProviderAsync(Player));

        this._answer = Fixture.Text("JsonRpc/dontstopthemusic_unset.json");
        Assert.Null(await this.Client().GetDontStopTheMusicProviderAsync(Player));

        this._answer = @"{""id"":8,""method"":""slim.request"",""params"":[],""result"":{""_p2"":0}}";
        Assert.Null(await this.Client().GetDontStopTheMusicProviderAsync(Player));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A client of the fake server
    /// </summary>
    /// <returns>The client, with the HTTP client of the test</returns>
    private LmsRpcClient Client()
    {
        return new LmsRpcClient(this._lms.Server, this._http);
    }

    /// <summary>
    /// A selection of <c>playlistcontrol</c> made of one term
    /// </summary>
    /// <param name="key">The key of the term, such as <c>album_id</c></param>
    /// <param name="value">The value of the term</param>
    /// <returns>The selection</returns>
    private static KeyValuePair<string, string>[] Selection(string key, string value)
    {
        return new KeyValuePair<string, string>[] { new KeyValuePair<string, string>(key, value) };
    }

    #endregion

    #region Properties

    /// <summary>
    /// The cases of <see cref="CommandsAreComposedAsTerms"/>: name, player and terms sent
    /// </summary>
    public static TheoryData<string, string, string[]> Commands => new TheoryData<string, string, string[]>
    {
        { "pause", Player, new string[] { "pause", "1" } },
        { "resume", Player, new string[] { "pause", "0" } },
        { "stop", Player, new string[] { "stop" } },
        { "index", Player, new string[] { "playlist", "index", "4" } },
        { "next", Player, new string[] { "playlist", "index", "+1" } },
        { "previous", Player, new string[] { "playlist", "index", "-1" } },
        { "seek", Player, new string[] { "time", "73.5" } },
        { "shuffle", Player, new string[] { "playlist", "shuffle", "1" } },
        { "repeat", Player, new string[] { "playlist", "repeat", "2" } },
        { "volume", Player, new string[] { "mixer", "volume", "42" } },
        { "volume up", Player, new string[] { "mixer", "volume", "+2.5" } },
        { "volume down", Player, new string[] { "mixer", "volume", "-5" } },
        { "mute", Player, new string[] { "mixer", "muting", "1" } },
        { "move", Player, new string[] { "playlist", "move", "3", "0" } },
        { "delete", Player, new string[] { "playlist", "delete", "2" } },
        { "clear", Player, new string[] { "playlist", "clear" } },
        { "save", Player, new string[] { "playlist", "save", "Sera: estate" } },
        { "load", Player, new string[] { "playlistcontrol", "cmd:load", "album_id:77" } },
        { "insert", Player, new string[] { "playlistcontrol", "cmd:insert", "track_id:4013" } },
        { "add", Player, new string[] { "playlistcontrol", "cmd:add", "playlist_id:9" } },
        { "menu", Player, new string[] { "globalsearch", "items", "0", "50", "search:città aperta" } },
        { "menu item", Player, new string[] { "favorites", "playlist", "insert", "item_id:2.1" } },
        { "menu item following", Player, new string[] { "globalsearch", "playlist", "play", "item_id:fc61eba6_Ton.0.1.3", "touchToPlay:1" } },
        { "strings", "", new string[] { "getstring", "MY_MUSIC,ARTISTS" } },
        { "apps", "", new string[] { "apps", "0", "50" } },
        { "radios", "", new string[] { "radios", "0", "200" } },
        { "playlists", "", new string[] { "playlists", "0", "50", "search:sera", "tags:ux" } },
        { "playlist tracks", "", new string[] { "playlists", "tracks", "0", "50", "playlist_id:9", "tags:acdlt" } },
        { "playlist new", "", new string[] { "playlists", "new", "name:Sera: estate" } },
        { "playlist add", "", new string[] { "playlists", "edit", "cmd:add", "playlist_id:9", "url:file:///musica/sera.flac" } },
        { "playlist rename", "", new string[] { "playlists", "rename", "playlist_id:9", "newname:Notte" } },
        { "playlist delete", "", new string[] { "playlists", "delete", "playlist_id:9" } },
        { "playlist move", "", new string[] { "playlists", "edit", "cmd:move", "playlist_id:9", "index:4", "toindex:1" } },
        { "playlist remove", "", new string[] { "playlists", "edit", "cmd:delete", "playlist_id:9", "index:4" } },
        { "favorite add", "", new string[] { "favorites", "add", "url:qobuz://90210.flac", "title:Notturno", "type:audio" } },
        { "favorite delete", "", new string[] { "favorites", "delete", "item_id:2.1" } },
        { "favorite exists", "", new string[] { "favorites", "exists", "4013" } },
        { "artists", "", new string[] { "artists", "0", "50", "artist_id:4" } },
        { "albums", "", new string[] { "albums", "0", "50", "genre_id:3", "tags:alyjK" } },
        { "tracks", "", new string[] { "tracks", "0", "50", "album_id:2", "sort:tracknum", "tags:adltcK" } },
        { "genres", "", new string[] { "genres", "0", "50" } },
        { "provider", Player, new string[] { "playerpref", "plugin.dontstopthemusic:provider", "?" } },
        { "provider set", Player, new string[] { "playerpref", "plugin.dontstopthemusic:provider", "PLUGIN_RANDOM_TRACK" } },
        { "provider off", Player, new string[] { "playerpref", "plugin.dontstopthemusic:provider", "0" } },
    };

    #endregion

    #region Nested types

    /// <summary>
    /// A request received by the fake server
    /// </summary>
    /// <param name="Authorization">The authorization header</param>
    /// <param name="ContentType">The content type</param>
    /// <param name="Body">The body</param>
    private sealed record ReceivedRequest(string? Authorization, string? ContentType, JsonElement Body);

    #endregion
}
