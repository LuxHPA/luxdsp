// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Live;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxHPA.Api.Json;
using LuxHPA.Common;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The player section: the control of the music server, its players, their commands, queues, searches, favorites,
/// online services, internet radio and folders of catalogs, the library, the saved playlists and the images. Every
/// route answers <c>409 control_inactive</c> while the source has no control
/// </summary>
public static class PlayerControlEndpoints
{
    #region Constants

    /// <summary>
    /// The items of a queue or of a list of the library a page holds at most, and when no count is given
    /// </summary>
    private const int Page = 200;

    /// <summary>
    /// The smallest side in pixels an image is scaled to
    /// </summary>
    private const int MinImagePixels = 32;

    /// <summary>
    /// The largest side in pixels an image is scaled to
    /// </summary>
    private const int MaxImagePixels = 2048;

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for the first state of a player LuxDSP was not following
    /// </summary>
    private static readonly TimeSpan s_firstSnapshot = TimeSpan.FromSeconds(5);

    #endregion

    #region Public methods

    /// <summary>
    /// Maps the routes of the control of the music server
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        MapPlayers(session);
        MapSearches(session);
        MapLibrary(session);
        MapCatalogs(session);
        MapLibraryDetails(session);
        MapPlaylistEditing(session);
        session.MapGetAndHead("/images/{key}", GetImageAsync);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Maps the control, its players, their state, queue and commands
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    private static void MapPlayers(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/player", (SourceHost sources) =>
        {
            IPlayerControl control = Active(sources);
            string musicServerName = sources.MusicServerName ?? throw new ApiError(StatusCodes.Status409Conflict, "control_inactive");
            return TypedResults.Json(control.ToModel(musicServerName), ApiJsonContext.Relaxed.ControlInfo);
        });

        session.MapGetAndHead("/player/players", (SourceHost sources) =>
            TypedResults.Json(
                [.. Active(sources).Players.Current.Value.Select(ControlModels.ToModel)],
                ApiJsonContext.Relaxed.ListPlayerEntry));

        session.MapGetAndHead("/player/{id}", GetSnapshotAsync);

        session.MapGetAndHead("/player/{id}/queue", async (string id, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetQueueAsync(id, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.QueuePage));

        session.MapPost("/player/{id}/command", async (string id, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            PlayerCommand command = (await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlayerCommand)).ToDomain();
            if (command is PlayerCommand.SaveQueue save)
                await LibraryLists.CheckFreeAsync(control, save.Name, null, http.RequestAborted);
            await control.ExecuteAsync(id, command, http.RequestAborted);
            return TypedResults.NoContent();
        });

        session.MapPost("/player/{id}/play", async (string id, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            M.ItemPlay play = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.ItemPlay);
            PlayResult result = await control.PlayAsync(id, play.ToDomain(), http.RequestAborted);
            return TypedResults.Json(
                new M.ItemPlayResult(EnumModels.Map<ActionOutcome, M.ActionOutcome>(result.Outcome)),
                ApiJsonContext.Relaxed.ItemPlayResult);
        });
    }

    /// <summary>
    /// Maps the searches of a player
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    private static void MapSearches(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/player/{id}/search/artists", async (string id, string? text, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).SearchArtistsAsync(id, SearchText(text), Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageArtist));

        session.MapGetAndHead("/player/{id}/search/albums", async (string id, string? text, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).SearchAlbumsAsync(id, SearchText(text), Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageAlbum));

        session.MapGetAndHead("/player/{id}/search/tracks", async (string id, string? text, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).SearchTracksAsync(id, SearchText(text), Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageTrack));

        session.MapGetAndHead("/player/{id}/search/playlists", async (string id, string? text, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).SearchPlaylistsAsync(id, SearchText(text), Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PagePlaylist));

        session.MapGetAndHead("/player/{id}/search/genres", async (string id, string? text, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).SearchGenresAsync(id, SearchText(text), Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageGenre));
    }

    /// <summary>
    /// Maps the lists of the library, their indexes, the new music and the recently played albums
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    private static void MapLibrary(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/library/artists", async (int? offset, int? count, string? sort, string? filter, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetArtistsAsync(
                    Offset(offset),
                    Count(count),
                    Sort(sort, control.Capabilities.Sorts.Artists),
                    Filter(filter, control.Capabilities.Filters.Artists),
                    http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageArtist);
        });

        session.MapGetAndHead("/library/albums", async (int? offset, int? count, string? sort, string? filter, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetAlbumsAsync(
                    Offset(offset),
                    Count(count),
                    Sort(sort, control.Capabilities.Sorts.Albums),
                    Filter(filter, control.Capabilities.Filters.Albums),
                    http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageAlbum);
        });

        session.MapGetAndHead("/library/tracks", async (int? offset, int? count, string? sort, string? filter, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetTracksAsync(
                    Offset(offset),
                    Count(count),
                    Sort(sort, control.Capabilities.Sorts.Tracks),
                    Filter(filter, control.Capabilities.Filters.Tracks),
                    http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageTrack);
        });

        session.MapGetAndHead("/library/genres", async (int? offset, int? count, string? sort, string? filter, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetGenresAsync(
                    Offset(offset),
                    Count(count),
                    Sort(sort, control.Capabilities.Sorts.Genres),
                    Filter(filter, control.Capabilities.Filters.Genres),
                    http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageGenre);
        });

        session.MapGetAndHead("/library/playlists", async (int? offset, int? count, string? sort, string? filter, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetPlaylistsAsync(
                    Offset(offset),
                    Count(count),
                    Sort(sort, control.Capabilities.Sorts.Playlists),
                    Filter(filter, control.Capabilities.Filters.Playlists),
                    http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PagePlaylist);
        });

        // The formats of albums of a page, comma separated, a page of them at most
        session.MapGetAndHead("/library/albums/formats", async (string? refs, SourceHost sources, HttpContext http) =>
        {
            string[] albumRefs = (refs ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (albumRefs.Length == 0 || albumRefs.Length > Page)
                throw ApiError.BadField("refs");

            return TypedResults.Json(
                (await Active(sources).GetAlbumFormatsAsync(albumRefs, http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.ListAlbumFormat);
        });

        // Where each initial letter starts in a list, in the order its pages are read in; a list the music server does
        // not index answers 422 not_supported
        session.MapGetAndHead("/library/artists/index", async (string? sort, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetArtistIndexAsync(Sort(sort, control.Capabilities.Sorts.Artists), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.ListIndexLetter);
        });

        session.MapGetAndHead("/library/albums/index", async (string? sort, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetAlbumIndexAsync(Sort(sort, control.Capabilities.Sorts.Albums), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.ListIndexLetter);
        });

        session.MapGetAndHead("/library/genres/index", async (string? sort, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            return TypedResults.Json(
                (await control.GetGenreIndexAsync(Sort(sort, control.Capabilities.Sorts.Genres), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.ListIndexLetter);
        });

        session.MapGetAndHead("/library/new-music", async (int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetNewMusicAsync(Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageAlbum));

        session.MapGetAndHead("/library/recently-played", async (int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetRecentlyPlayedAsync(Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageAlbum));
    }

    /// <summary>
    /// Maps the favorites, the folders, the online services and the internet radio of a player
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    private static void MapCatalogs(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/player/{id}/favorites", async (string id, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetFavoritesAsync(id, Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageCatalogItem));

        session.MapGetAndHead("/player/{id}/favorite-albums", async (string id, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetFavoriteAlbumsAsync(id, Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageAlbum));

        session.MapGetAndHead("/player/{id}/folders/{ref}", async (string id, string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetFolderAsync(id, @ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.CatalogFolder));

        session.MapGetAndHead("/player/{id}/services", async (string id, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetServicesAsync(id, Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageService));

        session.MapGetAndHead("/player/{id}/services/{ref}", async (string id, string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetServiceAsync(id, @ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.CatalogDetail));

        session.MapGetAndHead("/player/{id}/radio", async (string id, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetRadioAsync(id, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.CatalogDetail));
    }

    /// <summary>
    /// Maps the artists, albums, genres and playlists of the library with their contents
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    private static void MapLibraryDetails(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/library/artists/{ref}", async (string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetArtistAsync(@ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.ArtistDetail));

        session.MapGetAndHead("/library/albums/{ref}", async (string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetAlbumAsync(@ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.AlbumDetail));

        session.MapGetAndHead("/library/albums/{ref}/artist-albums", async (string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetArtistAlbumsAsync(@ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.ArtistDetail));

        session.MapGetAndHead("/library/albums/{ref}/similar", async (string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetSimilarAlbumsAsync(@ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(ControlModels.ToModel),
                ApiJsonContext.Relaxed.PageAlbum));

        session.MapGetAndHead("/library/albums/{ref}/info", async (string @ref, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetAlbumInfoAsync(@ref, http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.AlbumInfo));

        session.MapGetAndHead("/library/genres/{ref}", async (string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetGenreAsync(@ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.GenreDetail));

        session.MapGetAndHead("/library/playlists/{ref}", async (string @ref, int? offset, int? count, SourceHost sources, HttpContext http) =>
            TypedResults.Json(
                (await Active(sources).GetPlaylistAsync(@ref, Offset(offset), Count(count), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.PlaylistDetail));
    }

    /// <summary>
    /// Maps the creation and the editing of the saved playlists
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    private static void MapPlaylistEditing(RouteGroupBuilder session)
    {
        session.MapPost("/playlists", async (SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            M.NewPlaylist playlist = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.NewPlaylist);
            if (string.IsNullOrWhiteSpace(playlist.Name))
                throw ApiError.BadField("name");
            string name = playlist.Name.Trim();
            await LibraryLists.CheckFreeAsync(control, name, null, http.RequestAborted);
            return TypedResults.Json((await control.CreatePlaylistAsync(name, http.RequestAborted)).ToModel(), ApiJsonContext.Relaxed.Playlist);
        });

        session.MapPost("/playlists/{id}/edit", async (string id, SourceHost sources, HttpContext http) =>
        {
            IPlayerControl control = Active(sources);
            PlaylistEdit edit = (await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlaylistEdit)).ToDomain(id);
            if (edit is PlaylistEdit.Rename rename)
                await LibraryLists.CheckFreeAsync(control, rename.Name, id, http.RequestAborted);
            await control.EditPlaylistAsync(edit, http.RequestAborted);
            return TypedResults.NoContent();
        });
    }

    /// <summary>
    /// The state of a player of the control; a player the hub is not following has it with the first status the
    /// music server sends for it
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="sources">The source of the server</param>
    /// <param name="players">Gives the player what LuxDSP knows of it</param>
    /// <param name="http">The request</param>
    /// <returns>The state of the player</returns>
    private static async Task<IResult> GetSnapshotAsync(
        string id, SourceHost sources, PlayerFeed players, HttpContext http)
    {
        IPlayerControl control = Active(sources);
        if (!control.Players.Current.Value.Any(player => player.Id == id))
            throw ApiError.NotFound("player");
        using IDisposable follow = control.Follow(id);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        timeout.CancelAfter(s_firstSnapshot);
        PlayerSnapshot? snapshot;
        try
        {
            while ((snapshot = control.Snapshot(id)) is null)
                await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (http.RequestAborted.IsCancellationRequested)
                throw;
            throw ApiError.Unavailable("control_unavailable");
        }
        return TypedResults.Json(players.ModelOf(control, snapshot), ApiJsonContext.Relaxed.PlayerSnapshot);
    }

    /// <summary>
    /// An image of the control scaled to <paramref name="size"/>. The images are the same for the life of their key:
    /// a client keeps them for a day, and a copy it holds is confirmed by its ETag
    /// </summary>
    /// <param name="key">The key of the image</param>
    /// <param name="size">The side of the square the image fits, in pixels</param>
    /// <param name="sources">The source of the server</param>
    /// <param name="apis">The sources, which name the music server the images belong to</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="images">The images kept in the data directory</param>
    /// <param name="http">The request</param>
    /// <returns>The image, or 304 for the copy the client holds</returns>
    private static async Task<IResult> GetImageAsync(
        string key, int? size, SourceHost sources, SourceApis apis, SettingsStore settings, ImageCache images, HttpContext http)
    {
        IPlayerControl control = Active(sources);
        if (size is null)
            throw ApiError.BadField("size");
        SourceSettings source = settings.Current.Source ?? throw new ApiError(StatusCodes.Status409Conflict, "control_inactive");
        ControlImage image = await images.GetAsync(
            apis.MusicServer(source), control, key,
            Math.Clamp(size.Value, MinImagePixels, MaxImagePixels), http.RequestAborted);
        string tag = $"\"{Support.Sha256Hex(image.Content).Substring(0, 32)}\"";
        http.Response.Headers.CacheControl = "private, max-age=86400";
        http.Response.Headers.ETag = tag;
        if (http.Request.Headers.IfNoneMatch == tag)
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(image.Content, image.ContentType);
    }

    /// <summary>
    /// The index of the first item of a page, from the query
    /// </summary>
    /// <param name="offset">The offset the query gives, if any</param>
    /// <returns>The index, zero when none is given</returns>
    private static int Offset(int? offset) => Math.Max(0, offset ?? 0);

    /// <summary>
    /// The items of a page, from the query: <see cref="Page"/> at most and when none is given
    /// </summary>
    /// <param name="count">The count the query gives, if any</param>
    /// <returns>The items of the page</returns>
    private static int Count(int? count) => Math.Clamp(count ?? Page, 0, Page);

    /// <summary>
    /// The order of a list of the library, from the query: one of the orders the list takes, by its name in the API;
    /// none for the first one. An unknown name is refused, an order the list does not take answers
    /// <c>422 not_supported</c>
    /// </summary>
    /// <param name="sort">The order the query gives, if any</param>
    /// <param name="offered">The orders the list takes</param>
    /// <returns>The order, or <see langword="null"/> for the first one</returns>
    private static LibrarySort? Sort(string? sort, IReadOnlyList<LibrarySort> offered)
    {
        M.LibrarySort model;
        LibrarySort asked;

        if (string.IsNullOrEmpty(sort))
            return null;
        if (!SnakeCaseEnumConverter<M.LibrarySort>.TryParse(sort, out model))
            throw ApiError.BadField("sort");

        asked = EnumModels.Map<M.LibrarySort, LibrarySort>(model);
        if (!offered.Contains(asked))
            throw ApiError.Unprocessable("not_supported");
        return asked;
    }

    /// <summary>
    /// The filter of a list of the library, from the query, trimmed; none without text. A filter of a list that takes
    /// none answers <c>422 not_supported</c>
    /// </summary>
    /// <param name="filter">The filter the query gives, if any</param>
    /// <param name="offered">Whether the list takes a filter</param>
    /// <returns>The filter, or <see langword="null"/> for all the items</returns>
    private static string? Filter(string? filter, bool offered)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return null;
        if (!offered)
            throw ApiError.Unprocessable("not_supported");
        return filter.Trim();
    }

    /// <summary>
    /// The words of a search, from the query; a search without any is refused
    /// </summary>
    /// <param name="text">The text the query gives, if any</param>
    /// <returns>The words, trimmed</returns>
    private static string SearchText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw ApiError.BadField("text");
        return text.Trim();
    }

    /// <summary>
    /// The control of the music server, or the refusal <c>409 control_inactive</c> without one
    /// </summary>
    /// <param name="sources">The source of the server</param>
    /// <returns>The control</returns>
    private static IPlayerControl Active(SourceHost sources) =>
        sources.Control ?? throw new ApiError(StatusCodes.Status409Conflict, "control_inactive");

    #endregion
}
