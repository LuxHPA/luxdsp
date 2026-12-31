// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;

namespace LuxDsp.Sources.Plex.Tests;

/// <summary>
/// The control of a Plex server, from the clients to the requests
/// </summary>
public sealed class PlexControlTests
{
    #region Public methods

    /// <summary>
    /// The tokens go out in the header, and never in an address, in what the settings print or in the question who the
    /// server is
    /// </summary>
    [Fact]
    public async Task TheTokenGoesOutInTheHeader()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET library/metadata/7"] = request => FakePlex.List(request, 1, _ => FakePlex.Track(7));
        await server.AskFileAsync("track:7");
        Assert.Single(server.Of("GET library/parts/7/file.flac"));
        Assert.All(server.Requests, request =>
        {
            Assert.Equal(
                request.Path == "GET identity" ? "" : FakePlex.ServerToken, $"{request.Headers["X-Plex-Token"]}");
            Assert.DoesNotContain(request.Query, parameter => $"{parameter.Value}".Contains("token"));
        });
        Assert.DoesNotContain("token", server.Settings.ToString());
    }

    /// <summary>
    /// A refused token is asked again to the account, once for all the requests; when the account has no other, a new
    /// login is needed and the server is not asked again
    /// </summary>
    [Fact]
    public async Task ARefusedTokenIsRenewedOnce()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Refusal = request =>
            request.Path == FakePlex.Resources || request.Headers["X-Plex-Token"] == "new" ? null : 401;
        server.Answers[FakePlex.Resources] = _ => $"[{FakePlex.Device(FakePlex.Id, "new")}]";
        await Task.WhenAll(Enumerable.Range(0, 4).Select(
            _ => server.Control.GetPlaylistsAsync(0, 10, null, null, CancellationToken.None)));
        RestRequest asked = Assert.Single(server.Of(FakePlex.Resources));
        Assert.Equal(FakePlex.AccountToken, asked.Headers["X-Plex-Token"]);

        server.Refusal = request => request.Path == "GET identity" ? null : 401;
        await using ISource refused = server.StartSource();
        IPlayerControl control = ((IControlSource)refused).Control!;
        await FakePlex.UntilAsync(() => control.State.Current.Value == ControlState.CredentialsRejected);
        Assert.False(await server.IsAskedAgainAsync());
    }

    /// <summary>
    /// A token refused while <c>plex.tv</c> does not answer may still be renewed: the server is asked again
    /// </summary>
    [Fact]
    public async Task ATokenRefusedWithoutPlexTvIsTriedAgain()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Requests.Clear();
        server.Refusal = request => request.Path switch
        {
            "GET identity" => null,
            FakePlex.Resources => 503,
            _ => 401,
        };
        await using ISource refused = server.StartSource();
        IPlayerControl control = ((IControlSource)refused).Control!;
        await FakePlex.UntilAsync(() =>
            server.Of(FakePlex.Resources).Count > 0 && control.State.Current.Value == ControlState.Unreachable);
        Assert.True(await server.IsAskedAgainAsync());
        Assert.Equal(ControlState.Unreachable, control.State.Current.Value);
    }

    /// <summary>
    /// Another server at the address is not taken for the one of the settings, whose ids would name other items, and is
    /// not given the token
    /// </summary>
    [Fact]
    public async Task AnotherServerAtTheAddressIsRefused()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET identity"] = _ => FakePlex.Identity("1.43.6", "other");
        int asked = server.Of("GET library/sections").Count;
        await using ISource other = server.StartSource();
        await FakePlex.UntilAsync(() => server.Of("GET identity").Count >= 3);
        Assert.Equal(asked, server.Of("GET library/sections").Count);
        Assert.All(server.Of("GET identity"), request =>
            Assert.DoesNotContain("X-Plex-Token", request.Headers.Keys, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A server of the account is reached at the first of its addresses that answers as it, looked for from the first
    /// at each session, and an address with another server is not given the token
    /// </summary>
    [Fact]
    public async Task TheServerIsReachedAtItsNextAddress()
    {
        await using FakePlex home = await FakePlex.StartAsync();
        await using FakePlex away = await FakePlex.StartAsync();
        await home.WaitAsync();
        await away.WaitAsync();
        home.Answers["GET identity"] = _ => FakePlex.Identity("1.43.6", "other");
        away.Refusal = _ => 503;
        home.Requests.Clear();
        away.Requests.Clear();
        PlexSourceSettings settings = home.Settings with
        {
            Server = home.Settings.Server with { OtherAddresses = [away.Address] },
        };
        await using ISource source =
            new PlexSourceProvider(NullLogger.Instance, home.PlexTvAddresses).Start(settings);
        IPlayerControl control = ((IControlSource)source).Control!;
        await FakePlex.UntilAsync(() => away.Of("GET identity").Count >= 1);
        away.Refusal = _ => null;
        await FakePlex.UntilAsync(() => control.State.Current.Value == ControlState.Connected);
        Assert.True(home.Of("GET identity").Count >= 2);

        await control.GetPlaylistsAsync(0, 10, null, null, CancellationToken.None);
        Assert.Single(away.Of("GET playlists"));
        Assert.All(home.Requests, request => Assert.DoesNotContain("X-Plex-Token", request.Headers.Keys));
    }

    /// <summary>
    /// The server refuses a list of a library it no longer has: the others are shown all the same, and without any of
    /// them the libraries that are not chosen stay hidden
    /// </summary>
    /// <param name="chosen">The ids of the libraries chosen</param>
    /// <param name="read">The id of the one that is read</param>
    [Theory]
    [InlineData("9,2", "2")]
    [InlineData("9", "9")]
    public async Task ALibraryThatIsGoneLeavesTheOthers(string chosen, string read)
    {
        await using FakePlex server = await FakePlex.StartAsync(chosen.Split(','));
        await server.WaitAsync();
        await server.Control.GetAlbumsAsync(0, 10, null, null, CancellationToken.None);
        Assert.Equal(
            [$"GET library/sections/{read}/all"],
            server.Requests.Select(request => request.Path).Where(path => path.EndsWith("/all")));
    }

    /// <summary>
    /// The pages of more libraries are those of a single list in the order of the server, which only it knows, and
    /// reading one far in the list does not read those before it
    /// </summary>
    [Fact]
    public async Task ThePagesOfMoreLibrariesAreOfOneList()
    {
        // The server sorts the ids by an order that nothing in the items tells
        static int Rank(int id) => id * 7919 % 10007;
        int[] sorted = [.. Enumerable.Range(1, 3500).OrderBy(Rank)];
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        for (int library = 1; library <= 2; library++)
        {
            int[] own = [.. sorted.Where(id => (id % 7 == 0) == (library == 2))];
            server.Answers[$"GET library/sections/{library}/all"] = request => FakePlex.List(
                request, own.Length, index => $$"""{"ratingKey":"{{own[index]}}","title":"T"}""");
        }
        server.Answers["GET library/all"] = request =>
        {
            int[] ids =
            [
                .. $"{request.Query["id"]}".Split(',')
                    .Select(id => int.Parse(id, CultureInfo.InvariantCulture))
                    .OrderBy(Rank),
            ];
            return FakePlex.List(request, ids.Length, index => $$"""{"ratingKey":"{{ids[index]}}","title":"T"}""");
        };
        Page<Album> far = await server.Control.GetAlbumsAsync(2000, 50, null, null, CancellationToken.None);
        Assert.InRange(
            server.Requests.Where(request => request.Path.Contains("/sections/")).Sum(request => int.Parse(
                $"0{request.Query["X-Plex-Container-Size"]}", CultureInfo.InvariantCulture)),
            1,
            400);

        List<Album> all = new List<Album>();
        while (all.Count < 3500)
        {
            Page<Album> page = await server.Control.GetAlbumsAsync(all.Count, 130, null, null, CancellationToken.None);
            Assert.Equal(3500, page.Total);
            all.AddRange(page.Items);
        }
        Assert.Equal(sorted.Select(id => $"album:{id}"), all.Select(album => album.Ref));
        Assert.Equal(all.Skip(2000).Take(50), far.Items);

        Page<Album> large = await server.Control.GetAlbumsAsync(1000, 700, null, null, CancellationToken.None);
        Assert.Equal(all.Skip(1000).Take(700), large.Items);
        // The ids go in the address of the request, which proxies limit
        Assert.All(server.Of("GET library/all"), request =>
            Assert.InRange($"{request.Query["id"]}".Split(',').Length, 1, 500));
    }

    /// <summary>
    /// The letters add up the libraries, and a letter the server sorts among the names of another counts with it
    /// </summary>
    [Fact]
    public async Task TheLettersAreThoseOfTheSortedNames()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET library/sections/1/firstCharacter"] = _ => FakePlex.Container(
            """
            "Directory":[{"key":"%23","title":"#","size":2},{"key":"L","title":"L","size":3},
            {"key":"M","title":"M","size":1},{"key":"x","title":"Ł","size":1},{"key":"y","title":"М","size":1}]
            """);
        server.Answers["GET library/sections/2/firstCharacter"] = _ => FakePlex.Container(
            """
            "Directory":[{"key":"A","title":"A","size":4},{"key":"M","title":"M","size":1}]
            """);
        Assert.Equal(
            [new IndexLetter('#', 0), new IndexLetter('A', 2), new IndexLetter('L', 6), new IndexLetter('M', 10)],
            await server.Control.GetAlbumIndexAsync(LibrarySort.Name, CancellationToken.None));
    }

    /// <summary>
    /// A track moves after the one that will come before it, and to the first place after none
    /// </summary>
    /// <param name="from">The index of the track</param>
    /// <param name="to">The index it moves to</param>
    /// <param name="after">The entry it goes after</param>
    [Theory]
    [InlineData(0, 2, "102")]
    [InlineData(3, 1, "100")]
    [InlineData(3, 0, "")]
    public async Task ATrackOfAPlaylistMovesAfterAnother(int from, int to, string after)
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET playlists/5/items"] = request => FakePlex.List(
            request, 4, index => FakePlex.Track(index, $"\"playlistItemID\":{100 + index},"));
        await server.Control.EditPlaylistAsync(
            new PlaylistEdit.MoveTrack(from, to) { PlaylistRef = "playlist:5" }, CancellationToken.None);
        RestRequest moved = Assert.Single(server.Of($"PUT playlists/5/items/{100 + from}/move"));
        Assert.Equal(after, $"{moved.Query["after"]}");
    }

    /// <summary>
    /// The server takes what is heard with the position; the heart follows the rating given with other programs, and
    /// is on only at its top
    /// </summary>
    [Fact]
    public async Task ThePlayedTrackIsToldAndItsFavoriteFollowed()
    {
        int rating = 10;
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET library/metadata/7"] = request => FakePlex.List(
            request, 1, _ => FakePlex.Track(7, $"\"userRating\":{rating},"));
        Session session = await server.HearAsync(new ItemPlay("track:7", ItemAction.PlayNow), 0, 1, 15);
        await FakePlex.UntilAsync(() => server.Of("POST :/timeline").Count == 2);
        Assert.Equal(
            [("playing", "0"), ("playing", "15000")],
            server.Of("POST :/timeline").Select(request => ($"{request.Query["state"]}", $"{request.Query["time"]}")));
        Assert.True(server.Control.Snapshot("p")!.NowPlaying!.Favorite);

        rating = 8;
        server.Heard(session, 30);
        await FakePlex.UntilAsync(() => server.Control.Snapshot("p")!.NowPlaying!.Favorite == false);

        await server.Control.ExecuteAsync("p", new PlayerCommand.Pause(), CancellationToken.None);
        await FakePlex.UntilAsync(() => server.Of("POST :/timeline")[^1].Query["state"] == "paused");
        await server.Control.ExecuteAsync("p", new PlayerCommand.Stop(), CancellationToken.None);
        await FakePlex.UntilAsync(() => server.Of("POST :/timeline")[^1].Query["state"] == "stopped");
    }

    /// <summary>
    /// The heart is the top rating: taking it off clears that one, and leaves a lower one given with other programs
    /// </summary>
    /// <param name="rating">The rating when the heart is taken off</param>
    /// <param name="sent">The ratings sent for the heart put on and taken off</param>
    [Theory]
    [InlineData(10, "10 -1")]
    [InlineData(8, "10")]
    public async Task TheHeartTakenOffLeavesALowerRating(int rating, string sent)
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET library/metadata/7"] = request => FakePlex.List(
            request, 1, _ => FakePlex.Track(7, $"\"userRating\":{rating},"));
        await server.PlayAsync(new ItemPlay("track:7", ItemAction.PlayNow));
        await server.Control.ExecuteAsync("p", new PlayerCommand.AddFavorite(), CancellationToken.None);
        await server.Control.ExecuteAsync("p", new PlayerCommand.RemoveFavorite(), CancellationToken.None);
        Assert.Equal(sent, string.Join(' ', server.Of("PUT :/rate").Select(request => request.Query["rating"])));
        Assert.False(server.Control.Snapshot("p")!.NowPlaying!.Favorite);
    }

    /// <summary>
    /// A track of a playlist is removed by its entry, which tells it from the others of the same track
    /// </summary>
    [Fact]
    public async Task ATrackOfAPlaylistIsRemovedByItsEntry()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET playlists/5/items"] = request => FakePlex.List(
            request, 3, index => FakePlex.Track(7, $"\"playlistItemID\":{100 + index},"));
        Task RemoveAsync(int index) => server.Control.EditPlaylistAsync(
            new PlaylistEdit.RemoveTrack(index) { PlaylistRef = "playlist:5" }, CancellationToken.None);
        await RemoveAsync(1);
        Assert.Equal(
            ControlErrorKind.NotFound, (await Assert.ThrowsAsync<ControlException>(() => RemoveAsync(3))).Kind);
        Assert.Equal(
            ["DELETE playlists/5/items/101"],
            server.Requests.Select(request => request.Path).Where(path => path.StartsWith("DELETE")));
    }

    /// <summary>
    /// A playlist longer than the address of a request can name is created with the first tracks, and takes the others
    /// after them
    /// </summary>
    [Fact]
    public async Task ALongPlaylistIsWrittenInParts()
    {
        int[] ids = [.. Enumerable.Range(1, 1200)];
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET library/metadata/7/children"] = request => FakePlex.List(
            request, ids.Length, index => FakePlex.Track(ids[index]));
        server.Answers["GET library/metadata/7"] = request => FakePlex.List(request, 1, _ => FakePlex.Track(7));
        server.Answers["POST playlists"] = _ =>
            FakePlex.Container("\"Metadata\":[{\"ratingKey\":\"5\",\"title\":\"Mine\"}]");
        await server.ConnectAsync();
        await server.Control.PlayAsync("p", new ItemPlay("album:7", ItemAction.PlayNow), CancellationToken.None);
        await server.Control.ExecuteAsync("p", new PlayerCommand.SaveQueue("Mine"), CancellationToken.None);
        string[][] written =
        [
            .. server.Of("POST playlists").Concat(server.Of("PUT playlists/5/items"))
                .Select(request => $"{request.Query["uri"]}".Split('/')[^1].Split(',')),
        ];
        Assert.Equal([500, 500, 200], written.Select(part => part.Length));
        Assert.Equal(ids.Select(id => $"{id}"), written.SelectMany(part => part));
    }

    /// <summary>
    /// A server that answers a new playlist without it did not create it
    /// </summary>
    [Fact]
    public async Task APlaylistTheServerDoesNotGiveBackIsAFailure()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => server.Control.CreatePlaylistAsync("Mine", CancellationToken.None));
        Assert.Equal(ControlErrorKind.Failed, error.Kind);
    }

    /// <summary>
    /// A radio is the station the server makes; where it makes none, the tracks that sound like the first, and without
    /// them tracks of the libraries at random
    /// </summary>
    /// <param name="station">The tracks of the station, separated by commas</param>
    /// <param name="near">The tracks that sound like the first, separated by commas</param>
    /// <param name="queued">The tracks of the queue after the first</param>
    [Theory]
    [InlineData("7,8,9", "10", new[] { 8, 9 })]
    [InlineData("7", "7,10", new[] { 10 })]
    [InlineData("", "", new[] { 11, 12 })]
    public async Task ARadioIsTheBestTheServerHas(string station, string near, int[] queued)
    {
        static string Tracks(string ids) => FakePlex.Container(
            $"\"Metadata\":[{string.Join(',', ids.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(id => FakePlex.Track(int.Parse(id, CultureInfo.InvariantCulture))))}]");
        await using FakePlex server = await FakePlex.StartAsync("1");
        await server.WaitAsync();
        server.Answers["GET library/metadata/7"] = request => FakePlex.List(request, 1, _ => FakePlex.Track(7));
        server.Answers["POST playQueues"] = _ => Tracks(station);
        server.Answers["GET library/metadata/7/nearest"] = _ => Tracks(near);
        server.Answers["GET library/sections/1/all"] = request => FakePlex.List(
            request, 2, index => FakePlex.Track(11 + index));
        await server.ConnectAsync();
        await server.Control.PlayAsync("p", new ItemPlay("track:7", ItemAction.StartRadio), CancellationToken.None);
        QueuePage queue = await server.Control.GetQueueAsync("p", 0, 10, CancellationToken.None);
        Assert.Equal("track:7", queue.Items[0].Ref);
        Assert.Equal(
            queued.Select(id => $"track:{id}"), queue.Items.Skip(1).Select(item => item.Ref!).Order());
    }

    /// <summary>
    /// A server without Plex Pass has no similar albums, which holds until the library changes; one that fails is asked
    /// again
    /// </summary>
    /// <param name="status">The status of the refusal</param>
    /// <param name="offered">Whether the refusal tells that the server does not offer them</param>
    [Theory]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(500, false)]
    public async Task OnlyAServerWithoutPlexPassHasNoSimilarAlbums(int status, bool offered)
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        server.Answers["GET library/metadata/7"] = request => FakePlex.List(request, 1, _ => FakePlex.Track(7));
        server.Refusal = request => request.Path.EndsWith("/nearest") ? status : null;
        Task<Page<Album>> Read() => server.Control.GetSimilarAlbumsAsync("album:7", 0, 10, CancellationToken.None);
        if (offered)
            Assert.Empty((await Read()).Items);
        else
            await Assert.ThrowsAsync<ControlException>(Read);

        server.Refusal = _ => null;
        server.Answers["GET library/metadata/7/nearest"] = _ => FakePlex.Container(
            "\"Metadata\":[{\"ratingKey\":\"8\",\"title\":\"Near\",\"parentRatingKey\":\"9\"}]");
        Assert.Equal(offered ? 0 : 1, (await Read()).Total);
    }

    /// <summary>
    /// An answer without the item asked for is an item the server does not have
    /// </summary>
    [Fact]
    public async Task AnEmptyAnswerIsAnItemThatIsGone()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        Func<Task>[] asked =
        [
            () => server.Control.GetAlbumAsync("album:7", 0, 1, CancellationToken.None),
            () => server.Control.GetPlaylistAsync("playlist:7", 0, 1, CancellationToken.None),
        ];
        foreach (Func<Task> ask in asked)
            Assert.Equal(ControlErrorKind.NotFound, (await Assert.ThrowsAsync<ControlException>(ask)).Kind);
    }

    /// <summary>
    /// A reference goes in the path of a request, and an image in an address the server fetches: one that is not of the
    /// library never leaves
    /// </summary>
    [Fact]
    public async Task WhatIsNotOfTheLibraryIsNotSent()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await server.WaitAsync();
        int sent = server.Requests.Count;
        Assert.Equal(ControlErrorKind.NotFound, (await Assert.ThrowsAsync<ControlException>(
            () => server.Control.GetAlbumAsync("album:../prefs", 0, 1, CancellationToken.None))).Kind);
        Assert.Equal(ControlErrorKind.NotFound, (await Assert.ThrowsAsync<ControlException>(
            () => server.Control.GetImageAsync(TextKey.Of("http://host/"), 1, CancellationToken.None))).Kind);
        Assert.Equal(sent, server.Requests.Count);
    }

    #endregion
}
