// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Tests;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
        Assert.Equal("opensubsonic_credentials_refused", refused.Message);

        OpenSubsonicSourceSettings nobody = server.Settings with { Address = new Uri("http://127.0.0.1:1") };
        ControlException away = await Assert.ThrowsAsync<ControlException>(
            () => OpenSubsonicSourceProvider.ReadMusicFoldersAsync(nobody, CancellationToken.None));
        Assert.Equal("opensubsonic_unreachable", away.Message);
    }

    /// <summary>
    /// A certificate that this machine does not recognise passes only when it is the one the user accepted
    /// </summary>
    [Fact]
    public async Task OnlyTheAcceptedCertificatePasses()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new CertificateRequest(
            "CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
        await using LoopbackServer web = await LoopbackServer.StartAsync(
            context => context.Response.WriteAsync("""{"subsonic-response":{"status":"ok"}}"""), certificate);
        OpenSubsonicSourceSettings settings =
            new OpenSubsonicSourceSettings(web.Address, new Credentials("lux", "pässword"), null, []);

        foreach (string? accepted in new string?[] { null, new string('A', 64) })
        {
            ControlException error = await Assert.ThrowsAsync<ControlException>(
                () => OpenSubsonicSourceProvider.ReadMusicFoldersAsync(
                    settings with { AcceptedCertificate = accepted }, CancellationToken.None));
            Assert.Equal("opensubsonic_certificate_refused", error.Message);
            CertificateRefusedException refused = Assert.IsType<CertificateRefusedException>(error.GetBaseException());
            Assert.Equal(CertificateFingerprint.Of(certificate), refused.Fingerprint);
        }

        await OpenSubsonicSourceProvider.ReadMusicFoldersAsync(
            settings with { AcceptedCertificate = CertificateFingerprint.Of(certificate) }, CancellationToken.None);
    }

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
    /// A station whose address is a playlist plays the address inside; the playlist of an HLS stream does not play
    /// </summary>
    /// <param name="path">The path of the address of the station</param>
    /// <param name="playlist">What the server answers there</param>
    /// <param name="plays">Whether the audio plays</param>
    [Theory]
    [InlineData("/audio", "", true)]
    [InlineData("/list.m3u", "#EXTM3U\r\n#EXTINF:-1,Radio\r\n\r\naudio\r\nother\r\n", true)]
    [InlineData("/list.PLS?id=1", "[playlist]\nNumberOfEntries=1\nfile1=/audio\nTitle1=Radio\n", true)]
    [InlineData("/list.m3u", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\naudio\n", false)]
    [InlineData("/list.pls", "[playlist]\nNumberOfEntries=0\n", false)]
    public async Task AStationPlaysTheAddressOfItsPlaylist(string path, string playlist, bool plays)
    {
        await using LoopbackServer radio = await LoopbackServer.StartAsync(context =>
        {
            bool audio = context.Request.Path == "/audio";
            context.Response.ContentType = audio ? "audio/mpeg" : "audio/x-mpegurl";
            return context.Response.WriteAsync(audio ? "sound" : playlist);
        });
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getInternetRadioStations"] = _ =>
            $$"""
            "internetRadioStations":{"internetRadioStation":[
                {"id":"r","name":"Radio","streamUrl":"{{new Uri(radio.Address, path)}}"}]}
            """;
        Session session = await server.ConnectAsync();
        await server.Control.PlayAsync("p", new ItemPlay("station:r", ItemAction.PlayNow), CancellationToken.None);
        SessionCommand? command;
        do
            command = await session.Commands.NextAsync(CancellationToken.None);
        while (command is not SessionCommand.Start);

        ITrackFile file = Assert.IsType<FileOrigin>(((SessionCommand.Start)command).Track.Origin).File;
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
    /// A track of a playlist moves by writing the list again, repeated tracks included, and a name already taken is
    /// refused, since the server would make a second playlist of it
    /// </summary>
    [Fact]
    public async Task APlaylistIsWrittenAgainInItsNewOrder()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getPlaylists"] = _ => """ "playlists":{"playlist":[{"id":"1","name":"Mine"}]} """;
        server.Answers["getPlaylist"] = _ =>
            """ "playlist":{"id":"1","name":"Mine","entry":[{"id":"x"},{"id":"y"},{"id":"x"},{"id":"z"}]} """;
        await server.Control.EditPlaylistAsync(
            new PlaylistEdit.MoveTrack(3, 1) { PlaylistRef = "playlist:1" }, CancellationToken.None);
        Assert.Equal("x,z,y,x", $"{server.Of("createPlaylist")[0].Form["songId"]}");

        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => server.Control.CreatePlaylistAsync("Mine", CancellationToken.None));
        Assert.Equal(ControlErrorKind.Failed, error.Kind);
        Assert.Single(server.Of("createPlaylist"));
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
    /// A track counts as played once half of it was heard: before, the server only knows that it is playing
    /// </summary>
    [Fact]
    public async Task ATrackCountsAsPlayedOnceHalfOfItWasHeard()
    {
        await using FakeSubsonic server = await FakeSubsonic.StartAsync();
        await server.WaitAsync();
        server.Answers["getSong"] = _ =>
            """ "song":{"id":"x","title":"X","duration":60,"starred":"2026-01-01T00:00:00Z"} """;
        Session session = await server.ConnectAsync();
        await server.Control.PlayAsync("p", new ItemPlay("track:x", ItemAction.PlayNow), CancellationToken.None);
        while (await session.Commands.NextAsync(CancellationToken.None) is not SessionCommand.Start)
        {
        }
        // The start is carried out once the engine asks for the command after it
        using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<SessionCommand?> next = session.Commands.NextAsync(limit.Token).AsTask();
        session.Reports.Send(new SessionEvent(SessionEventKind.Started), new PlaybackReport());
        foreach (uint seconds in new uint[] { 12, 24, 36, 48 })
        {
            session.Reports.Send(
                new SessionEvent(SessionEventKind.Status),
                new PlaybackReport { HeardMs = seconds * 1000, ElapsedMs = seconds * 1000 });
        }

        while (server.Of("scrobble").Count < 2)
            await Task.Delay(5, limit.Token);
        Assert.Equal(["false", "true"], server.Of("scrobble").Select(request => $"{request.Form["submission"]}"));
        Assert.True(server.Control.Snapshot("p")!.NowPlaying!.Favorite);
        Assert.False(next.IsCompleted);
    }

    #endregion
}
