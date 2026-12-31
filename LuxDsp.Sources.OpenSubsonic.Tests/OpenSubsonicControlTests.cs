// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;
using System.Text;

namespace LuxDsp.Sources.OpenSubsonic.Tests;

/// <summary>
/// The control of an OpenSubsonic server, from the clients to the requests
/// </summary>
public sealed class OpenSubsonicControlTests
{
    #region Constants

    /// <summary>
    /// An artist whose second album is in a music library that is not chosen
    /// </summary>
    private const string ArtistWithTwoAlbums =
        """
        "artist":{"id":"r","name":"Artist","album":[{"id":"a1","name":"One"},{"id":"a2","name":"Two"}]}
        """;

    #endregion

    #region Public methods

    /// <summary>
    /// The password goes out only as a token with a salt of its own at each request, in the body and never in the
    /// address
    /// </summary>
    [Fact]
    public async Task ThePasswordGoesOutAsAToken()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        await Assert.ThrowsAsync<ControlException>(
            () => server.Control.GetAlbumAsync("album:1", 0, 1, CancellationToken.None));
        Assert.All(server.Requests, request =>
        {
            string salted = "pässword" + request.Form["s"];
            Assert.Equal(Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(salted))), request.Form["t"]);
            Assert.Equal("", request.Query);
        });
        Assert.Equal(
            server.Requests.Count, server.Requests.Select(request => $"{request.Form["s"]}").Distinct().Count());
    }

    /// <summary>
    /// The server tells its refusals in the body of a successful answer: each keeps its meaning
    /// </summary>
    /// <param name="code">The code of the error</param>
    /// <param name="kind">The failure of a request</param>
    [Theory]
    [InlineData(40, ControlErrorKind.Unavailable)]
    [InlineData(70, ControlErrorKind.NotFound)]
    [InlineData(0, ControlErrorKind.Failed)]
    public async Task ARefusalKeepsItsMeaning(int code, ControlErrorKind kind)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Failure = $"\"code\":{code},\"message\":\"no\"";
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => server.Control.GetAlbumAsync("album:1", 0, 1, CancellationToken.None));
        Assert.Equal(kind, error.Kind);
    }

    /// <summary>
    /// A server that refuses the password is not asked again, while any other failure is tried again
    /// </summary>
    /// <param name="code">The error of the server</param>
    /// <param name="state">The state of the control</param>
    /// <param name="again">Whether the server is asked again</param>
    [Theory]
    [InlineData(40, ControlState.CredentialsRejected, false)]
    [InlineData(0, ControlState.Unreachable, true)]
    public async Task ARefusedPasswordEndsTheConnection(int code, ControlState state, bool again)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Requests.Clear();
        server.Failure = $"\"code\":{code},\"message\":\"no\"";
        await using ISource refused = new OpenSubsonicSourceProvider(NullLogger.Instance).Start(server.Settings);
        IPlayerControl control = ((IControlSource)refused).Control!;
        await FakeSubsonic.UntilAsync(() => !server.Requests.IsEmpty && control.State.Current.Value == state);
        // The next session would begin after a second
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(again, server.Requests.Count > 1);
        Assert.Equal(state, control.State.Current.Value);
    }

    /// <summary>
    /// The settings page tells a wrong password from a server that is not there
    /// </summary>
    [Fact]
    public async Task TheListOfTheLibrariesTellsWhyItFailed()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        server.Answers["getMusicFolders"] = _ =>
            """ "musicFolders":{"musicFolder":[{"id":1,"name":"One"},{"id":"2"}]} """;
        Assert.Equal(
            [new MusicFolder("1", "One"), new MusicFolder("2", "2")],
            await OpenSubsonicSourceProvider.ReadMusicFoldersAsync(server.Settings, CancellationToken.None));

        server.Failure = "\"code\":40,\"message\":\"no\"";
        ControlException refused = await Assert.ThrowsAsync<ControlException>(
            () => OpenSubsonicSourceProvider.ReadMusicFoldersAsync(server.Settings, CancellationToken.None));
        Assert.Equal("opensubsonic_credentials_refused", refused.Code);

        server.Failure = "\"code\":41,\"message\":\"no\"";
        ControlException unsupported = await Assert.ThrowsAsync<ControlException>(
            () => OpenSubsonicSourceProvider.ReadMusicFoldersAsync(server.Settings, CancellationToken.None));
        Assert.Equal("opensubsonic_login_unsupported", unsupported.Code);

        OpenSubsonicSourceSettings nobody = new OpenSubsonicSourceSettings(
            new Uri("http://127.0.0.1:1"), server.Settings.Credentials, null, []);
        ControlException away = await Assert.ThrowsAsync<ControlException>(
            () => OpenSubsonicSourceProvider.ReadMusicFoldersAsync(nobody, CancellationToken.None));
        Assert.Equal("opensubsonic_unreachable", away.Code);
    }

    /// <summary>
    /// A certificate that this machine does not recognise passes only when it is the one the user accepted
    /// </summary>
    [Fact]
    public Task OnlyTheAcceptedCertificatePasses() => CertificateCheck.RunAsync(
        OpenSubsonicSourceProvider.SourceKind,
        """{"subsonic-response":{"status":"ok"}}""",
        (address, accepted) => OpenSubsonicSourceProvider.ReadMusicFoldersAsync(
            new OpenSubsonicSourceSettings(address, new Credentials("lux", "pässword"), accepted, []),
            CancellationToken.None));

    /// <summary>
    /// The server does not tell how many songs a search finds: each page has the total all the same
    /// </summary>
    /// <param name="total">The songs found</param>
    /// <param name="offset">The index of the first song of the page</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(7, 0)]
    [InlineData(10, 0)]
    [InlineData(510, 0)]
    [InlineData(511, 0)]
    [InlineData(12345, 0)]
    [InlineData(12345, 12340)]
    [InlineData(12345, 20000)]
    public async Task ASearchTellsItsTotal(int total, int offset)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["search3"] = request =>
            $$"""
            "searchResult3":{"song":[{{FakeSubsonic.Page(
                total, request.Form["songOffset"], request.Form["songCount"], index => $$"""{"id":"{{index}}"}""")}}]}
            """;
        Page<Track> page = await server.Control.SearchTracksAsync("p", "text", offset, 10, CancellationToken.None);
        Assert.Equal(total, page.Total);
        Assert.Equal(Math.Clamp(total - offset, 0, 10), page.Items.Count);
        Assert.InRange(server.Of("search3").Count, 1, 14);
    }

    /// <summary>
    /// The pages of a list of albums have its total whether the server tells it or not
    /// </summary>
    /// <param name="told">Whether the server tells the total</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AListOfAlbumsTellsItsTotal(bool told)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Total = told ? 1234 : null;
        server.Answers["getAlbumList2"] = request =>
            $$"""
            "albumList2":{"album":[{{FakeSubsonic.Page(
                1234, request.Form["offset"], request.Form["size"], index => $$"""{"id":"{{index}}"}""")}}]}
            """;
        foreach (int offset in new int[] { 0, 10, 1230 })
        {
            Page<Album> page = await server.Control.GetAlbumsAsync(offset, 10, null, null, CancellationToken.None);
            Assert.Equal(1234, page.Total);
        }
        Assert.InRange(server.Of("getAlbumList2").Count, 3, told ? 3 : 10);
    }

    /// <summary>
    /// With chosen libraries the genres are those of their albums, also from a server that tells no total
    /// </summary>
    [Fact]
    public async Task OnlyTheGenresOfTheChosenLibrariesShow()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync("2");
        await server.WaitAsync();
        server.Answers["getGenres"] = _ =>
            """ "genres":{"genre":[{"value":"Jazz","songCount":3},{"value":"Rock","songCount":5}]} """;
        server.Answers["getAlbumList2"] = request =>
            $$"""
            "albumList2":{"album":[{{FakeSubsonic.Page(
                request.Form["genre"] == "Rock" ? 3 : 0, "0", request.Form["size"], _ => """{"id":"a"}""")}}]}
            """;
        Page<Genre> genres = await server.Control.GetGenresAsync(0, 10, null, null, CancellationToken.None);
        Assert.Equal("Rock", Assert.Single(genres.Items).Name);
    }

    /// <summary>
    /// The artists start their letters where the server puts them, whatever their names begin with
    /// </summary>
    [Fact]
    public async Task TheArtistsHaveTheLettersOfTheServer()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getArtists"] = _ =>
            """
            "artists":{"index":[
                {"name":"#","artist":[{"id":"1","name":"2Pac"}]},
                {"name":"B","artist":[{"id":"2","name":"The Beatles"},{"id":"3","name":"Björk"}]},
                {"name":"C","artist":[{"id":"4","name":"The Cure"}]}]}
            """;
        Assert.Equal(
            [new IndexLetter('#', 0), new IndexLetter('B', 1), new IndexLetter('C', 3)],
            await server.Control.GetArtistIndexAsync(null, CancellationToken.None));
    }

    /// <summary>
    /// What was read holds until a scan changes the library, also on a server that tells only the items it scanned
    /// </summary>
    /// <param name="scanning">Whether the next poll finds a scan running, which the one after finds ended</param>
    /// <param name="count">The items scanned at the next poll, 10 at the first</param>
    /// <param name="lastScan">The end of the last scan at the next poll, not told at the first</param>
    /// <param name="read">How many times the artists are read</param>
    [Theory]
    [InlineData(false, 10, null, 1)]
    [InlineData(false, 11, null, 2)]
    [InlineData(false, 10, "2026-01-01T00:00:00Z", 2)]
    [InlineData(true, 10, null, 3)]
    public async Task AScanForgetsWhatWasRead(bool scanning, long count, string? lastScan, int read)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        using OpenSubsonicClient client = new OpenSubsonicClient(server.Settings);
        OpenSubsonicLibrary library = new OpenSubsonicLibrary(
            client, new ServerCalls("Fake", new Watch<ControlState>(ControlState.Connected)), []);
        SubsonicScanStatus next = new SubsonicScanStatus { Scanning = scanning, Count = count, LastScan = lastScan };
        SubsonicScanStatus first = new SubsonicScanStatus { Count = 10 };
        foreach (SubsonicScanStatus status in new SubsonicScanStatus[] { first, next, next with { Scanning = false } })
        {
            await library.TakeScanAsync(status, CancellationToken.None);
            await library.GetArtistsAsync(0, 10, null, null, CancellationToken.None);
        }
        Assert.Equal(read, server.Of("getArtists").Count);
    }

    /// <summary>
    /// The letters of the albums are found without reading the whole list, and are read again once the server scanned
    /// its files
    /// </summary>
    [Fact]
    public async Task TheAlbumsHaveTheirLetters()
    {
        // 700 albums before A, 2,000 of B, 1 of C, 1,299 of Y, and one after Z, which belongs to the last letter
        static char First(int index) =>
            index < 700 ? '1' : index < 2700 ? 'b' : index < 2701 ? 'c' : index < 4000 ? 'y' : '東';
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Total = 4001;
        server.Answers["getAlbumList2"] = request =>
            $$"""
            "albumList2":{"album":[{{FakeSubsonic.Page(
                4001,
                request.Form["offset"],
                request.Form["size"],
                index => $$"""{"id":"{{index}}","name":"The","sortName":"{{First(index)}}"}""")}}]}
            """;
        IReadOnlyList<IndexLetter> letters = await server.Control.GetAlbumIndexAsync(null, CancellationToken.None);
        Assert.Equal(
            [
                new IndexLetter('#', 0),
                new IndexLetter('B', 700),
                new IndexLetter('C', 2700),
                new IndexLetter('Y', 2701),
            ],
            letters);
        Assert.InRange(server.Of("getAlbumList2").Sum(request => int.Parse($"{request.Form["size"]}")), 1, 1600);
    }

    /// <summary>
    /// With chosen music libraries the lists ask for them, and an artist keeps the albums that are in them
    /// </summary>
    [Fact]
    public async Task OnlyTheChosenLibrariesShow()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync("2", "5");
        await server.WaitAsync();
        server.Answers["getArtist"] = _ => ArtistWithTwoAlbums;
        server.Answers["search3"] = _ => """ "searchResult3":{"album":[{"id":"a2"},{"id":"other"}]} """;
        ArtistDetail artist = await server.Control.GetArtistAsync("artist:r", 0, 10, CancellationToken.None);
        Assert.Equal("Two", Assert.Single(artist.Albums.Items).Title);
        server.Answers["search3"] = _ => "\"searchResult3\":{}";
        artist = await server.Control.GetArtistAsync("artist:r", 0, 10, CancellationToken.None);
        Assert.Equal(["One", "Two"], artist.Albums.Items.Select(album => album.Title));
        await server.Control.GetNewMusicAsync(0, 10, CancellationToken.None);
        Assert.Equal("2,5", $"{server.Of("search3")[0].Form["musicFolderId"]}");
        Assert.Equal("2,5", $"{server.Of("getAlbumList2")[0].Form["musicFolderId"]}");
    }

    /// <summary>
    /// The server refuses a list restricted to a library it no longer has: the lists ask for the chosen ones left, and
    /// never for all of them
    /// </summary>
    /// <param name="present">The library the server has</param>
    /// <param name="asked">The libraries the lists ask for</param>
    [Theory]
    [InlineData("5", "5")]
    [InlineData("7", "2,5")]
    public async Task ARemovedLibraryLeavesTheOthers(string present, string asked)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync(["2", "5"], [present]);
        await server.WaitAsync();
        await server.Control.GetNewMusicAsync(0, 10, CancellationToken.None);
        Assert.Equal(asked, $"{server.Of("getAlbumList2")[0].Form["musicFolderId"]}");
    }

    /// <summary>
    /// A station whose address is a playlist plays the address inside; the playlist of an HLS stream and an answer
    /// far larger than a playlist do not play
    /// </summary>
    /// <param name="path">The path of the address of the station</param>
    /// <param name="playlist">What the server answers there; <see langword="null"/> for sound without an end</param>
    /// <param name="plays">Whether the audio plays</param>
    [Theory]
    [InlineData("/audio", "", true)]
    [InlineData("/list.m3u", "#EXTM3U\r\n#EXTINF:-1,Radio\r\n\r\naudio\r\nother\r\n", true)]
    [InlineData("/list.PLS?id=1", "[playlist]\nNumberOfEntries=1\nfile1=/audio\nTitle1=Radio\n", true)]
    [InlineData("/list.m3u", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\naudio\n", false)]
    [InlineData("/list.m3u8", "#EXTM3U\n#EXTINF:-1,Radio\n/audio\n", true)]
    [InlineData("/list.m3u8", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=128000\naudio.m3u8\n", false)]
    [InlineData("/list.pls", "[playlist]\nNumberOfEntries=0\n", false)]
    [InlineData("/list.pls", null, false)]
    public async Task AStationPlaysTheAddressOfItsPlaylist(string path, string? playlist, bool plays)
    {
        await using LoopbackServer radio = await LoopbackServer.StartAsync(async context =>
        {
            bool audio = context.Request.Path == "/audio";
            context.Response.ContentType = audio ? "audio/mpeg" : "audio/x-mpegurl";
            while (playlist is null)
                await context.Response.WriteAsync("File1=/audio\n", context.RequestAborted);
            await context.Response.WriteAsync(audio ? "sound" : playlist);
        });
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getInternetRadioStations"] = _ =>
            $$"""
            "internetRadioStations":{"internetRadioStation":[
                {"id":"r","name":"Radio","streamUrl":"{{new Uri(radio.Address, path)}}"}]}
            """;
        ITrackFile file = (await server.PlayAsync(new ItemPlay("station:r", ItemAction.PlayNow))).File;
        if (!plays)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => file.OpenAsync(0, CancellationToken.None));
            return;
        }

        await using Stream sound = (await file.OpenAsync(0, CancellationToken.None)).Audio;
        using StreamReader reader = new StreamReader(sound);
        Assert.Equal("sound", await reader.ReadToEndAsync());
    }

    /// <summary>
    /// The file comes as it is on the server, which would convert it for a program that does not say so
    /// </summary>
    [Fact]
    public async Task TheFileOfATrackIsNotConverted()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getSong"] = _ => """ "song":{"id":"7","title":"Song","duration":60} """;
        await server.AskFileAsync("track:7");
        IFormCollection asked = Assert.Single(server.Of("stream")).Form;
        Assert.Equal(("7", "raw"), ($"{asked["id"]}", $"{asked["format"]}"));
    }

    /// <summary>
    /// A song that moves takes only the part of the playlist from the first place that changes to the end: the server
    /// removes it and adds it again in its new order, and keeps the songs it does not show, such as those whose file is
    /// missing
    /// </summary>
    /// <param name="from">The index of the song</param>
    /// <param name="to">The index it moves to</param>
    /// <param name="removed">The indexes removed</param>
    /// <param name="added">The songs added</param>
    [Theory]
    [InlineData(3, 1, "1,2,3", "z,y,x")]
    [InlineData(1, 2, "1,2,3", "x,y,z")]
    [InlineData(0, 3, "0,1,2,3", "y,x,z,x")]
    public async Task ASongMovesWithThePartOfThePlaylistAfterIt(int from, int to, string removed, string added)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getPlaylist"] = _ =>
            """ "playlist":{"id":"1","name":"Mine","entry":[{"id":"x"},{"id":"y"},{"id":"x"},{"id":"z"}]} """;
        await server.Control.EditPlaylistAsync(
            new PlaylistEdit.MoveTrack(from, to) { PlaylistRef = "playlist:1" }, CancellationToken.None);
        IFormCollection written = Assert.Single(server.Of("updatePlaylist")).Form;
        Assert.Equal(
            ("1", removed, added),
            ($"{written["playlistId"]}", $"{written["songIndexToRemove"]}", $"{written["songIdToAdd"]}"));
        Assert.Empty(server.Of("createPlaylist"));
    }

    /// <summary>
    /// A playlist read while it changes may be the one before the change, and is read again after it
    /// </summary>
    [Fact]
    public async Task APlaylistReadDuringAChangeIsReadAgain()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        using SemaphoreSlim answered = new SemaphoreSlim(0);
        server.Answers["getPlaylists"] = _ => """ "playlists":{"playlist":[{"id":"1","changed":"now"}]} """;
        server.Answers["getPlaylist"] = _ =>
        {
            answered.Wait(TimeSpan.FromSeconds(5));
            return """ "playlist":{"id":"1","changed":"now","entry":[{"id":"x"}]} """;
        };
        Task<PlaylistDetail> before = server.Control.GetPlaylistAsync("playlist:1", 0, 10, CancellationToken.None);
        await FakeSubsonic.UntilAsync(() => server.Of("getPlaylist").Count == 1);
        await server.Control.EditPlaylistAsync(
            new PlaylistEdit.RemoveTrack(0) { PlaylistRef = "playlist:1" }, CancellationToken.None);
        answered.Release(2);
        await before;
        await server.Control.GetPlaylistAsync("playlist:1", 0, 10, CancellationToken.None);
        Assert.Equal(2, server.Of("getPlaylist").Count);
    }

    /// <summary>
    /// A playlist is read again after a change, also when the server tells the same time of it
    /// </summary>
    [Fact]
    public async Task AChangedPlaylistIsReadAgain()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getPlaylists"] = _ => """ "playlists":{"playlist":[{"id":"1","changed":"now"}]} """;
        server.Answers["getPlaylist"] = _ => """ "playlist":{"id":"1","changed":"now","entry":[{"id":"x"}]} """;
        await server.Control.GetPlaylistAsync("playlist:1", 0, 10, CancellationToken.None);
        await server.Control.EditPlaylistAsync(
            new PlaylistEdit.RemoveTrack(0) { PlaylistRef = "playlist:1" }, CancellationToken.None);
        await server.Control.GetPlaylistAsync("playlist:1", 0, 10, CancellationToken.None);
        Assert.Equal(2, server.Of("getPlaylist").Count);
    }

    /// <summary>
    /// The name of a playlist is refused to a new one and to another one, and stays free for the playlist that has it
    /// </summary>
    [Fact]
    public async Task ANameBelongsToOnePlaylist()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getPlaylists"] = _ =>
            """ "playlists":{"playlist":[{"id":"1","name":"Mine"},{"id":"2","name":"Other"}]} """;
        foreach (string? renamed in new string?[] { null, "playlist:2" })
        {
            ControlException error = await Assert.ThrowsAsync<ControlException>(
                () => server.Control.CheckPlaylistNameAsync("Mine", renamed, CancellationToken.None));
            Assert.Equal(ControlErrorKind.PlaylistExists, error.Kind);
        }

        await server.Control.CheckPlaylistNameAsync("Mine", "playlist:1", CancellationToken.None);
        await server.Control.CheckPlaylistNameAsync("New", null, CancellationToken.None);
    }

    /// <summary>
    /// A filter finds the names whatever the case and the accents of either
    /// </summary>
    /// <param name="filter">The filter</param>
    [Theory]
    [InlineData("bjork")]
    [InlineData("BJÖRK")]
    [InlineData("björk")]
    public async Task AFilterIgnoresTheAccents(string filter)
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getPlaylists"] = _ =>
            """
            "playlists":{"playlist":[
                {"id":"1","name":"Best of Björk"},{"id":"2","name":"Bjork live"},{"id":"3","name":"Mine"}]}
            """;
        Page<Playlist> found = await server.Control.GetPlaylistsAsync(0, 10, null, filter, CancellationToken.None);
        Assert.Equal(["Best of Björk", "Bjork live"], found.Items.Select(playlist => playlist.Name));
    }

    /// <summary>
    /// The queue is saved with its songs only, the stations left out; without songs no playlist is created
    /// </summary>
    [Fact]
    public async Task OnlyTheSongsOfTheQueueAreSaved()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getInternetRadioStations"] = _ =>
            """
            "internetRadioStations":{"internetRadioStation":[
                {"id":"r","name":"Radio","streamUrl":"http://127.0.0.1/audio"}]}
            """;
        server.Answers["getSong"] = _ => """ "song":{"id":"x","title":"X"} """;
        server.Answers["createPlaylist"] = _ => """ "playlist":{"id":"1","name":"Mine"} """;
        await server.ConnectAsync();
        await server.Control.PlayAsync("p", new ItemPlay("station:r", ItemAction.PlayNow), CancellationToken.None);
        PlayerCommand save = new PlayerCommand.SaveQueue("Mine");
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => server.Control.ExecuteAsync("p", save, CancellationToken.None));
        Assert.Equal(ControlErrorKind.NotSupported, error.Kind);
        Assert.Empty(server.Of("createPlaylist"));

        await server.Control.PlayAsync("p", new ItemPlay("track:x", ItemAction.AddToQueue), CancellationToken.None);
        await server.Control.ExecuteAsync("p", save, CancellationToken.None);
        Assert.Equal("x", $"{Assert.Single(server.Of("createPlaylist")).Form["songId"]}");
    }

    /// <summary>
    /// A track counts as played once half of it was heard: before, the server only knows that it is playing. A server
    /// that failed to take it is told again.
    /// </summary>
    [Fact]
    public async Task ATrackCountsAsPlayedOnceHalfOfItWasHeard()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getSong"] = _ =>
            """ "song":{"id":"x","title":"X","duration":60,"starred":"2026-01-01T00:00:00Z"} """;
        int submitted = 0;
        server.Answers["scrobble"] = request =>
            request.Form["submission"] == "true" && ++submitted == 1 ? throw new IOException() : "\"done\":true";
        Session session = await server.HearAsync(new ItemPlay("track:x", ItemAction.PlayNow), 12, 24);
        // The progresses are told in order: once the favorite is read, those that follow leave the start behind
        await FakeSubsonic.UntilAsync(() => server.Control.Snapshot("p")!.NowPlaying!.Favorite == true);
        await Task.Delay(100);
        Assert.Equal(["false"], Submissions());
        server.Heard(session, 36, 48, 59);
        await FakeSubsonic.UntilAsync(() => server.Of("scrobble").Count == 3);
        await Task.Delay(100);
        Assert.Equal(["false", "true", "true"], Submissions());

        IEnumerable<string> Submissions() => server.Of("scrobble").Select(request => $"{request.Form["submission"]}");
    }

    #endregion
}
