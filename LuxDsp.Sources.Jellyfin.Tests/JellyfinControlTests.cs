// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;

namespace LuxDsp.Sources.Jellyfin.Tests;

/// <summary>
/// The control of a Jellyfin server, from the clients to the requests
/// </summary>
public sealed class JellyfinControlTests
{
    #region Constants

    /// <summary>
    /// The libraries of the server: three of music and one of films
    /// </summary>
    private const string Views =
        """
        {"Items":[{"Id":"one","Name":"One","CollectionType":"music"},
        {"Id":"two","Name":"Two","CollectionType":"music"},{"Id":"three","Name":"Three","CollectionType":"music"},
        {"Id":"films","Name":"Films","CollectionType":"movies"}],"TotalRecordCount":4}
        """;

    #endregion

    #region Public methods

    /// <summary>
    /// The token goes out in the header, and never in an address or in what the settings print
    /// </summary>
    [Fact]
    public async Task TheTokenGoesOutInTheHeader()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        await server.Control.GetAlbumsAsync(0, 10, null, null, CancellationToken.None);
        Assert.Contains(server.Requests, request => request.Path == "GET socket");
        Assert.All(server.Requests, request =>
        {
            Assert.Contains($"Token=\"{FakeJellyfin.Token}\"", $"{request.Headers.Authorization}");
            Assert.DoesNotContain(request.Query, parameter => $"{parameter.Value}".Contains(FakeJellyfin.Token));
        });
        Assert.DoesNotContain(FakeJellyfin.Token, server.Settings.ToString());
    }

    /// <summary>
    /// A certificate that this machine does not recognise passes only when it is the one the user accepted
    /// </summary>
    [Fact]
    public Task OnlyTheAcceptedCertificatePasses() => CertificateCheck.RunAsync(
        JellyfinSourceProvider.SourceKind,
        """{"ProductName":"Jellyfin Server","Version":"12.4.0","Items":[]}""",
        (address, accepted) => JellyfinAccess.ReadMusicFoldersAsync(
            new JellyfinServer(address, accepted, "device"),
            new JellyfinLogin("user", "lux", "token"),
            CancellationToken.None));

    /// <summary>
    /// A server too old is told apart from one that is not there, and is not connected to
    /// </summary>
    [Fact]
    public async Task AnOldServerIsRefused()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers["GET System/Info/Public"] = _ => """{"ProductName":"Jellyfin Server","Version":"10.11.6"}""";
        ControlException error = await Assert.ThrowsAsync<ControlException>(() => JellyfinAccess.ReadMusicFoldersAsync(
            server.Settings.Server, server.Settings.Login, CancellationToken.None));
        Assert.Equal("jellyfin_version_unsupported", error.Code);

        await using ISource old = new JellyfinSourceProvider(NullLogger.Instance).Start(server.Settings);
        IPlayerControl control = ((IControlSource)old).Control!;
        await FakeJellyfin.UntilAsync(() => control.State.Current.Value == ControlState.Unreachable);
    }

    /// <summary>
    /// A proxy that has nothing at the address while the server restarts makes it unreachable, and the control connects
    /// once the server is back; only the request of a code tells that the code expired
    /// </summary>
    [Fact]
    public async Task AProxyWithoutTheServerIsWaitedFor()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Refusal = _ => 404;
        Func<Task>[] asked =
        [
            () => JellyfinAccess.ReadMusicFoldersAsync(
                server.Settings.Server, server.Settings.Login, CancellationToken.None),
            () => JellyfinAccess.IsQuickConnectApprovedAsync(server.Settings.Server, "s", CancellationToken.None),
        ];
        foreach (Func<Task> ask in asked)
            Assert.Equal("jellyfin_unreachable", (await Assert.ThrowsAsync<ControlException>(ask)).Code);

        int before = server.Requests.Count;
        await using ISource source = new JellyfinSourceProvider(NullLogger.Instance).Start(server.Settings);
        await FakeJellyfin.UntilAsync(() => server.Requests.Count > before);
        server.Refusal = request => request.Path == "GET QuickConnect/Connect" ? 404 : null;
        IPlayerControl control = ((IControlSource)source).Control!;
        await FakeJellyfin.UntilAsync(() => control.State.Current.Value == ControlState.Connected);
        Assert.Equal("jellyfin_code_expired", (await Assert.ThrowsAsync<ControlException>(asked[1])).Code);
    }

    /// <summary>
    /// A token revoked on the server and a disabled user both ask for a new login, and the server is not asked again
    /// </summary>
    /// <param name="status">The status the server refuses the requests with</param>
    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task ARefusedTokenAsksForALogin(int status)
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Refusal = request => request.Path == "GET System/Info/Public" ? null : status;
        await using ISource refused = new JellyfinSourceProvider(NullLogger.Instance).Start(server.Settings);
        IPlayerControl control = ((IControlSource)refused).Control!;
        await FakeJellyfin.UntilAsync(() => control.State.Current.Value == ControlState.CredentialsRejected);
        Assert.False(await server.IsAskedAgainAsync());
    }

    /// <summary>
    /// The server refuses a list of a library it no longer has: the others are shown all the same, and without any of
    /// them the libraries that are not chosen stay hidden
    /// </summary>
    [Fact]
    public async Task ALibraryThatIsGoneLeavesTheOthers()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync("gone", "two");
        await server.WaitAsync();
        server.Answers["GET UserViews"] = _ => Views;
        server.Answers["GET Items"] = request => FakeJellyfin.List(
            request, 3, index => $$"""{"Id":"{{FakeJellyfin.Id(index)}}","Name":"{{index}}"}""");
        Page<Album> page = await server.Control.GetAlbumsAsync(0, 10, null, null, CancellationToken.None);
        Assert.Equal(3, page.Total);
        Assert.Equal(["two"], server.Of("GET Items").Select(request => $"{request.Query["parentId"]}"));

        await using FakeJellyfin none = await FakeJellyfin.StartAsync("gone");
        await none.WaitAsync();
        none.Answers["GET UserViews"] = _ => Views;
        await none.Control.GetAlbumsAsync(0, 10, null, null, CancellationToken.None);
        Assert.Equal(["gone"], none.Of("GET Items").Select(request => $"{request.Query["parentId"]}"));
    }

    /// <summary>
    /// The server gives a list of one library or of all: the pages of the chosen ones are those of a single sorted
    /// list, and reading one far in the list does not read those before it
    /// </summary>
    [Fact]
    public async Task ThePagesOfMoreLibrariesAreOfOneList()
    {
        // Titles that repeat in a library and in both
        int[] one = [.. Enumerable.Range(0, 3000).Select(index => index / 3)];
        int[] two = [.. Enumerable.Range(0, 500).Select(index => index * 2)];
        await using FakeJellyfin server = await FakeJellyfin.StartAsync("one", "two");
        await server.WaitAsync();
        server.Answers["GET UserViews"] = _ => Views;
        server.Answers["GET Items"] = request =>
        {
            bool first = request.Query["parentId"] == "one";
            int[] titles = first ? one : two;
            return FakeJellyfin.List(request, titles.Length, index =>
            {
                string id = FakeJellyfin.Id(first ? index : 10000 + index);
                return $$"""{"Id":"{{id}}","Name":"{{titles[index]:D5}}","SortName":"{{titles[index]:D5}}"}""";
            });
        };
        Page<Album> far = await server.Control.GetAlbumsAsync(2000, 50, null, null, CancellationToken.None);
        Assert.InRange(
            server.Of("GET Items").Sum(request => int.Parse(
                request.Query["limit"]!, CultureInfo.InvariantCulture)),
            1,
            400);

        List<Album> all = new List<Album>();
        while (all.Count < 3500)
        {
            Page<Album> page = await server.Control.GetAlbumsAsync(all.Count, 130, null, null, CancellationToken.None);
            Assert.Equal(3500, page.Total);
            all.AddRange(page.Items);
        }
        Assert.Equal(one.Concat(two).Order().Select(title => $"{title:D5}"), all.Select(album => album.Title));
        Assert.Equal(3500, all.Select(album => album.Ref).Distinct().Count());
        Assert.Equal(all.Skip(2000).Take(50), far.Items);
    }

    /// <summary>
    /// The letters come from the counts of the server, and are read again once it tells that the library changed
    /// </summary>
    [Fact]
    public async Task TheLettersHoldUntilTheLibraryChanges()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        // 2 albums before A, 5 of B, 1 after Z
        server.Answers["GET Items"] = request => FakeJellyfin.List(
            request,
            $"{request.Query["nameLessThan"]}" switch { "" => 8, "a" or "b" => 2, _ => 7 },
            index => $$"""{"Id":"{{FakeJellyfin.Id(index)}}"}""");
        IReadOnlyList<IndexLetter> letters =
            await server.Control.GetAlbumIndexAsync(LibrarySort.Name, CancellationToken.None);
        Assert.Equal(('B', 2), (letters[1].Letter, letters[1].Offset));
        int read = server.Of("GET Items").Count;
        await server.Control.GetAlbumIndexAsync(LibrarySort.Name, CancellationToken.None);
        Assert.Equal(read, server.Of("GET Items").Count);

        await server.TellAsync("""{"MessageType":"LibraryChanged","Data":{}}""");
        using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (server.Of("GET Items").Count == read)
            await server.Control.GetAlbumIndexAsync(LibrarySort.Name, limit.Token);
    }

    /// <summary>
    /// The server cuts what a search finds by the size of the page and counts only that: the total is the same on every
    /// page all the same
    /// </summary>
    [Fact]
    public async Task ASearchTellsTheSameTotalOnEveryPage()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers["GET Items"] = request =>
        {
            if (request.Query["ids"].Count > 0)
            {
                // The items come in an order of the server
                string[] ids = [.. $"{request.Query["ids"]}".Split(',').Order()];
                return FakeJellyfin.List(
                    request, ids.Length, index => $$"""{"Id":"{{ids[index]}}","Name":"{{ids[index]}}"}""");
            }
            int limit = int.Parse(request.Query["limit"]!, CultureInfo.InvariantCulture);
            return FakeJellyfin.List(
                request, Math.Min(250, limit * 3), index => $$"""{"Id":"{{FakeJellyfin.Id(250 - index)}}"}""");
        };
        foreach (int offset in new int[] { 0, 240 })
        {
            Page<Track> page = await server.Control.SearchTracksAsync(
                "p", "text", offset, 20, CancellationToken.None);
            Assert.Equal(250, page.Total);
            Assert.Equal(
                Enumerable.Range(offset, 20).Where(index => index < 250).Select(index => FakeJellyfin.Id(250 - index)),
                page.Items.Select(track => track.Title));
        }
    }

    /// <summary>
    /// The server takes what is heard with the position, and tells the favorites added with other programs
    /// </summary>
    [Fact]
    public async Task ThePlayedTrackIsToldAndItsFavoriteFollowed()
    {
        string id = FakeJellyfin.Id(7);
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers[$"GET Items/{id}"] = _ => $$"""{"Id":"{{id}}","Name":"Song","RunTimeTicks":600000000}""";
        await server.HearAsync(new ItemPlay($"track:{id}", ItemAction.PlayNow), 0, 1, 35);
        await FakeJellyfin.UntilAsync(() => server.Of("POST Sessions/Playing/Progress").Count > 0);
        Assert.Contains($"\"ItemId\":\"{id}\"", Assert.Single(server.Of("POST Sessions/Playing")).Body);
        Assert.Contains("\"PositionTicks\":350000000", server.Of("POST Sessions/Playing/Progress")[^1].Body);

        await server.Control.ExecuteAsync("p", new PlayerCommand.Pause(), CancellationToken.None);
        await FakeJellyfin.UntilAsync(() => server.Of("POST Sessions/Playing/Progress")[^1].Body.Contains(
            "\"IsPaused\":true"));

        await server.TellAsync(
            $$$"""
            {"MessageType":"UserDataChanged","Data":{"UserDataList":[{"ItemId":"{{{id}}}","IsFavorite":true}]}}
            """);
        await FakeJellyfin.UntilAsync(() => server.Control.Snapshot("p")!.NowPlaying!.Favorite == true);
    }

    /// <summary>
    /// A track is asked for as it is on the server, and the heart of a player is a favorite of the user
    /// </summary>
    [Fact]
    public async Task ATrackComesAsItIsAndTakesTheHeart()
    {
        string id = FakeJellyfin.Id(7);
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers[$"GET Items/{id}"] = _ => $$"""{"Id":"{{id}}","Name":"Song","RunTimeTicks":600000000}""";
        await server.AskFileAsync($"track:{id}");
        Assert.Equal("true", Assert.Single(server.Of($"GET Audio/{id}/stream")).Query["static"]);

        await server.Control.ExecuteAsync("p", new PlayerCommand.AddFavorite(), CancellationToken.None);
        Assert.Single(server.Of($"POST UserFavoriteItems/{id}"));
        Assert.True(server.Control.Snapshot("p")!.NowPlaying!.Favorite);
        await server.Control.ExecuteAsync("p", new PlayerCommand.RemoveFavorite(), CancellationToken.None);
        Assert.Single(server.Of($"DELETE UserFavoriteItems/{id}"));
        Assert.False(server.Control.Snapshot("p")!.NowPlaying!.Favorite);
    }

    /// <summary>
    /// A new playlist takes the tracks of the queue and is the user's
    /// </summary>
    [Fact]
    public async Task TheQueueIsSavedAsAPlaylist()
    {
        string id = FakeJellyfin.Id(7);
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers[$"GET Items/{id}"] = _ => $$"""{"Id":"{{id}}","Name":"Song","RunTimeTicks":600000000}""";
        server.Answers["POST Playlists"] = _ => $$"""{"Id":"{{FakeJellyfin.Id(5)}}"}""";
        await server.PlayAsync(new ItemPlay($"track:{id}", ItemAction.PlayNow));
        await server.Control.ExecuteAsync("p", new PlayerCommand.SaveQueue("Mine"), CancellationToken.None);
        Assert.Equal(
            $$"""{"Name":"Mine","Ids":["{{id}}"],"MediaType":"Audio","IsPublic":false}""",
            Assert.Single(server.Of("POST Playlists")).Body);

        Playlist created = await server.Control.CreatePlaylistAsync("Empty", CancellationToken.None);
        Assert.Equal(($"playlist:{FakeJellyfin.Id(5)}", "Empty"), (created.Ref, created.Name));
    }

    /// <summary>
    /// A track of a playlist is named by its id when it moves or goes, and the tracks added by theirs
    /// </summary>
    [Fact]
    public async Task APlaylistIsChanged()
    {
        string list = FakeJellyfin.Id(5);
        string added = FakeJellyfin.Id(7);
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers[$"GET Items/{added}"] = _ => $$"""{"Id":"{{added}}","Name":"Song"}""";
        server.Answers[$"GET Playlists/{list}/Items"] = request => FakeJellyfin.List(
            request, 3, index => $$"""{"Id":"{{FakeJellyfin.Id(index)}}"}""");
        PlaylistEdit[] edits =
        [
            new PlaylistEdit.Rename("Other") { PlaylistRef = $"playlist:{list}" },
            new PlaylistEdit.MoveTrack(2, 0) { PlaylistRef = $"playlist:{list}" },
            new PlaylistEdit.RemoveTrack(1) { PlaylistRef = $"playlist:{list}" },
            new PlaylistEdit.AddTracks($"track:{added}") { PlaylistRef = $"playlist:{list}" },
        ];
        foreach (PlaylistEdit edit in edits)
            await server.Control.EditPlaylistAsync(edit, CancellationToken.None);
        Assert.Equal(
            [
                $"POST Playlists/{list} {{\"Name\":\"Other\"}}",
                $"POST Playlists/{list}/Items/{FakeJellyfin.Id(2)}/Move/0 ",
                $"DELETE Playlists/{list}/Items {FakeJellyfin.Id(1)}",
                $"POST Playlists/{list}/Items {added}",
            ],
            server.Requests.Where(request => !request.Path.StartsWith("GET")).Select(request =>
                $"{request.Path} {request.Query["entryIds"]}{request.Query["ids"]}{request.Body}"));
    }

    /// <summary>
    /// The server deletes any item with its files: only a playlist the user can change is asked for
    /// </summary>
    [Fact]
    public async Task OnlyAPlaylistOfTheUserIsDeleted()
    {
        string album = FakeJellyfin.Id(1);
        string own = FakeJellyfin.Id(2);
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Refusal = request => request.Path == $"GET Playlists/{album}/Users/user" ? 404 : null;
        server.Answers[$"GET Playlists/{own}/Users/user"] = _ => """{"CanEdit":true}""";
        Task DeleteAsync(string id) => server.Control.EditPlaylistAsync(
            new PlaylistEdit.Delete { PlaylistRef = $"playlist:{id}" }, CancellationToken.None);
        ControlException error = await Assert.ThrowsAsync<ControlException>(() => DeleteAsync(album));
        Assert.Equal(ControlErrorKind.NotFound, error.Kind);
        await DeleteAsync(own);
        Assert.Equal(
            [$"DELETE Items/{own}"],
            server.Requests.Select(request => request.Path).Where(path => path.StartsWith("DELETE")));
    }

    /// <summary>
    /// The server refuses what the user has no permission for with the status of a refused token: the server stays
    /// available as long as it takes the token
    /// </summary>
    /// <param name="token">Whether the server still takes the token</param>
    /// <param name="kind">The failure</param>
    [Theory]
    [InlineData(true, ControlErrorKind.Failed)]
    [InlineData(false, ControlErrorKind.Unavailable)]
    public async Task AMissingPermissionIsNotARefusedToken(bool token, ControlErrorKind kind)
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Refusal = request => request.Path == "GET Items" || (request.Path == "GET Users/Me" && !token)
            ? 401
            : null;
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => server.Control.GetAlbumsAsync(0, 10, null, null, CancellationToken.None));
        Assert.Equal(kind, error.Kind);
    }

    /// <summary>
    /// The server tells the genres of music only from a library of music: those of all of them are asked for one by
    /// one, and a genre of more libraries is there once
    /// </summary>
    [Fact]
    public async Task TheGenresAreThoseOfTheMusicLibraries()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Answers["GET UserViews"] = _ => Views;
        server.Answers["GET Genres"] = request =>
        {
            string[] names = request.Query["parentId"] == "one" ? ["Jazz", "Rock"] : ["Blues", "Rock"];
            return FakeJellyfin.List(
                request,
                names.Length,
                index => $$"""{"Id":"{{names[index]}}","Name":"{{names[index]}}","SortName":"{{names[index]}}"}""");
        };
        Page<Genre> genres = await server.Control.GetGenresAsync(0, 10, null, null, CancellationToken.None);
        Assert.Equal(["Blues", "Jazz", "Rock"], genres.Items.Select(genre => genre.Name));
        Assert.Equal(
            ["one", "three", "two"], server.Of("GET Genres").Select(request => $"{request.Query["parentId"]}").Order());
    }

    /// <summary>
    /// The albums played last are read again at each request, also when they come from some of the libraries and one of
    /// them has its first play, and the tracks they are taken from without what is not shown
    /// </summary>
    [Fact]
    public async Task TheAlbumsPlayedLastAreOfTheMoment()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync("one", "two");
        await server.WaitAsync();
        server.Answers["GET UserViews"] = _ => Views;
        string last = "one";
        server.Answers["GET Items"] = request =>
        {
            if (request.Query["ids"].Count > 0)
            {
                string[] ids = $"{request.Query["ids"]}".Split(',');
                return FakeJellyfin.List(
                    request, ids.Length, index => $$"""{"Id":"{{ids[index]}}","Name":"{{ids[index]}}"}""");
            }
            string library = $"{request.Query["parentId"]}";
            int day = library == last ? 2 : 1;
            return FakeJellyfin.List(request, library == "one" || last == "two" ? 1 : 0, _ =>
                $$$"""
                {"Id":"{{{library}}}","AlbumId":"{{{library}}}","UserData":
                {"ItemId":"{{{library}}}","LastPlayedDate":"2026-01-0{{{day}}}T00:00:00Z"} }
                """);
        };
        foreach (string[] albums in new string[][] { ["one"], ["two", "one"] })
        {
            last = albums[0];
            Page<Album> played = await server.Control.GetRecentlyPlayedAsync(0, 10, CancellationToken.None);
            Assert.Equal(albums, played.Items.Select(album => album.Title));
        }
        Assert.All(server.Of("GET Items").Where(request => request.Query["isPlayed"] == "true"), request =>
            Assert.Equal(("false", "DateCreated"), ($"{request.Query["enableImages"]}", $"{request.Query["fields"]}")));
    }

    /// <summary>
    /// An administrator can turn Quick Connect off while a code waits: it is told as at the start
    /// </summary>
    [Fact]
    public async Task QuickConnectCanBeTurnedOffDuringTheWait()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        server.Refusal = request => request.Path.Contains("QuickConnect") ? 401 : null;
        Func<Task>[] asked =
        [
            () => JellyfinAccess.StartQuickConnectAsync(server.Settings.Server, CancellationToken.None),
            () => JellyfinAccess.IsQuickConnectApprovedAsync(server.Settings.Server, "s", CancellationToken.None),
        ];
        foreach (Func<Task> ask in asked)
            Assert.Equal("jellyfin_quick_connect_off", (await Assert.ThrowsAsync<ControlException>(ask)).Code);
    }

    /// <summary>
    /// A message larger than any the server sends ends the session, and the next one opens
    /// </summary>
    [Fact]
    public async Task AMessageTooLargeEndsTheSession()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        Task sent = server.TellAsync($"{{\"MessageType\":\"{new string('a', 16 * 1024 * 1024)}\"}}");
        await FakeJellyfin.UntilAsync(() => server.Of("GET socket").Count == 2);
        // The control may drop the socket before the message is all sent
        await Task.WhenAny(sent);
    }

    /// <summary>
    /// A reference goes in the path of a request: one that is not an id of the server never leaves
    /// </summary>
    [Fact]
    public async Task AReferenceThatIsNoIdIsNotSent()
    {
        await using FakeJellyfin server = await FakeJellyfin.StartAsync();
        await server.WaitAsync();
        int sent = server.Requests.Count;
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => server.Control.GetAlbumAsync("album:../Users", 0, 1, CancellationToken.None));
        Assert.Equal(ControlErrorKind.NotFound, error.Kind);
        Assert.Equal(sent, server.Requests.Count);
    }

    /// <summary>
    /// The servers that answer on the network are listed once each, without what is not an address to connect to
    /// </summary>
    [Fact]
    public async Task TheServersOfTheNetworkAreFound()
    {
        const string Server = """{"Address":"http://127.0.0.1:8096","Id":"a","Name":"Attic"}""";
        Assert.Equal(
            [new FoundServer("a", "Attic", new Uri("http://127.0.0.1:8096"))],
            await SearchCheck.RunAsync(
                JellyfinAccess.Search,
                "Who is JellyfinServer?",
                Server,
                Server,
                """{"Address":"file:///etc","Id":"b","Name":"Other"}""",
                "not a server"));
    }

    #endregion
}
