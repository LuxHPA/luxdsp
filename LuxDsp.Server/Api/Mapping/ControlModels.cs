// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The control of the music server and its players between the control and the API models
/// </summary>
public static class ControlModels
{
    #region Static fields

    /// <summary>
    /// The transport commands, in the order the model lists them
    /// </summary>
    private static readonly TransportFlag[] s_transport =
    [
        new TransportFlag(PlayerCommands.Play, M.TransportCommand.Play),
        new TransportFlag(PlayerCommands.Pause, M.TransportCommand.Pause),
        new TransportFlag(PlayerCommands.Stop, M.TransportCommand.Stop),
        new TransportFlag(PlayerCommands.Next, M.TransportCommand.Next),
        new TransportFlag(PlayerCommands.Previous, M.TransportCommand.Previous),
        new TransportFlag(PlayerCommands.Seek, M.TransportCommand.Seek),
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// Maps <paramref name="control"/> to its API model
    /// </summary>
    /// <param name="control">The value to map</param>
    /// <param name="musicServerName">The name of the music server, as the interfaces show it</param>
    /// <returns>The API model</returns>
    public static M.ControlInfo ToModel(this IPlayerControl control, string musicServerName) =>
        new M.ControlInfo(
            musicServerName,
            EnumModels.Map<ControlState, M.ControlState>(control.State.Current.Value),
            control.Capabilities.ZoneName,
            control.Capabilities.EditableQueue,
            control.Capabilities.ArtistImage,
            control.Capabilities.Sorts.ToModel(),
            new M.LibraryIndexes(control.Capabilities.Indexes.Artists, control.Capabilities.Indexes.Albums, control.Capabilities.Indexes.Genres),
            new M.LibraryFilters(
                control.Capabilities.Filters.Artists,
                control.Capabilities.Filters.Albums,
                control.Capabilities.Filters.Tracks,
                control.Capabilities.Filters.Genres,
                control.Capabilities.Filters.Playlists),
            control.Capabilities.ShufflePlay,
            control.Capabilities.AlbumFormats,
            control.Capabilities.Waveforms,
            control.Capabilities.Services,
            control.Capabilities.Radio);

    /// <summary>
    /// Maps <paramref name="sorts"/> to its API model
    /// </summary>
    /// <param name="sorts">The value to map</param>
    /// <returns>The API model</returns>
    public static M.LibrarySorts ToModel(this LibrarySorts sorts) =>
        new M.LibrarySorts(
            [.. sorts.Artists.Select(EnumModels.Map<LibrarySort, M.LibrarySort>)],
            [.. sorts.Albums.Select(EnumModels.Map<LibrarySort, M.LibrarySort>)],
            [.. sorts.Tracks.Select(EnumModels.Map<LibrarySort, M.LibrarySort>)],
            [.. sorts.Genres.Select(EnumModels.Map<LibrarySort, M.LibrarySort>)],
            [.. sorts.Playlists.Select(EnumModels.Map<LibrarySort, M.LibrarySort>)]);

    /// <summary>
    /// Maps <paramref name="letters"/> to its API model
    /// </summary>
    /// <param name="letters">The value to map</param>
    /// <returns>The API model</returns>
    public static List<M.IndexLetter> ToModel(this IReadOnlyList<IndexLetter> letters) =>
        [.. letters.Select(letter => new M.IndexLetter(letter.Letter.ToString(), letter.Offset))];

    /// <summary>
    /// Maps <paramref name="formats"/> to its API model
    /// </summary>
    /// <param name="formats">The value to map</param>
    /// <returns>The API model</returns>
    public static List<M.AlbumFormat> ToModel(this IReadOnlyList<AlbumFormat> formats) =>
        [.. formats.Select(format => new M.AlbumFormat(format.Ref, format.Codec, format.SampleRate, format.BitDepth, format.MixedFormats))];

    /// <summary>
    /// Maps <paramref name="player"/> to its API model
    /// </summary>
    /// <param name="player">The value to map</param>
    /// <returns>The API model</returns>
    public static M.PlayerEntry ToModel(this PlayerEntry player) =>
        new M.PlayerEntry(
            player.Id,
            player.Name,
            player.Playing,
            player.LuxDspPlayerId);

    /// <summary>
    /// Maps <paramref name="snapshot"/> to its API model
    /// </summary>
    /// <param name="snapshot">The value to map</param>
    /// <param name="waveform">The envelope of the track, when the player is a LuxDSP player that measures it</param>
    /// <param name="fixedVolume">
    /// Whether the player is a LuxDSP player with a fixed volume, which the volume of the music server does not move
    /// </param>
    /// <returns>The API model</returns>
    public static M.PlayerSnapshot ToModel(this PlayerSnapshot snapshot, M.Waveform? waveform, bool fixedVolume) =>
        new M.PlayerSnapshot(
            new M.ControlPlayer(
                snapshot.Player.Id,
                snapshot.Player.Name,
                EnumModels.Map<PlayState, M.PlayState>(snapshot.Player.State),
                [.. s_transport.Where(entry => snapshot.Player.Commands.HasFlag(entry.Command)).Select(entry => entry.Model)],
                snapshot.Player.Shuffle,
                EnumModels.Map<RepeatMode, M.RepeatMode>(snapshot.Player.Repeat),
                EnumModels.Map<RadioState, M.RadioState>(snapshot.Player.Radio),
                fixedVolume
                    ? new M.PlayerVolume(M.VolumeKind.Fixed, null, null, false)
                    : new M.PlayerVolume(
                        EnumModels.Map<VolumeKind, M.VolumeKind>(snapshot.Player.Volume.Kind),
                        snapshot.Player.Volume.Value,
                        snapshot.Player.Volume.Scale is IReadOnlyList<double?> scale ? [.. scale] : null,
                        snapshot.Player.Volume.Muted)),
            snapshot.NowPlaying is NowPlaying track
                ? new M.NowPlaying(
                    track.Line1,
                    track.Line2,
                    track.Line3,
                    track.Duration,
                    track.Position,
                    track.ImageKey,
                    track.ArtistImageKey,
                    track.Favorite,
                    track.Ref,
                    track.AlbumRef,
                    track.ArtistRef,
                    track.StartsRadio)
                : null,
            new M.QueueSummary(
                snapshot.Queue.Count, snapshot.Queue.CurrentIndex, snapshot.Queue.RemainingSeconds, snapshot.Queue.Version),
            waveform,
            snapshot.Failed is FailedTrack failed ? new M.FailedTrack(failed.Id, failed.Title) : null);

    /// <summary>
    /// Maps <paramref name="page"/> to its API model
    /// </summary>
    /// <param name="page">The value to map</param>
    /// <returns>The API model</returns>
    public static M.QueuePage ToModel(this QueuePage page) =>
        new M.QueuePage(
            page.Offset,
            page.Count,
            page.Version,
            [
                .. page.Items.Select(item => new M.QueueItem(
                    item.Id,
                    item.Line1,
                    item.Line2,
                    item.Line3,
                    item.Duration,
                    item.ImageKey,
                    item.Ref,
                    item.AlbumRef,
                    item.ArtistRef,
                    item.StartsRadio)),
            ]);

    /// <summary>
    /// Maps <paramref name="artist"/> to its API model
    /// </summary>
    /// <param name="artist">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Artist ToModel(this Artist artist) => new M.Artist(artist.Ref, artist.Name, artist.ImageKey, artist.StartsRadio, artist.FromService);

    /// <summary>
    /// Maps <paramref name="album"/> to its API model
    /// </summary>
    /// <param name="album">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Album ToModel(this Album album) =>
        new M.Album(
            album.Ref,
            album.Title,
            album.Artist,
            album.Year,
            album.ImageKey,
            album.StartsRadio,
            album.FromService,
            album.ArtistRef,
            album.Codec,
            album.SampleRate,
            album.BitDepth,
            album.MixedFormats);

    /// <summary>
    /// Maps <paramref name="track"/> to its API model
    /// </summary>
    /// <param name="track">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Track ToModel(this Track track) =>
        new M.Track(
            track.Ref,
            track.Title,
            track.Artist,
            track.Album,
            track.Duration,
            track.Number,
            track.Disc,
            track.ImageKey,
            track.StartsRadio,
            track.AlbumRef,
            track.ArtistRef,
            track.FromService);

    /// <summary>
    /// Maps <paramref name="genre"/> to its API model
    /// </summary>
    /// <param name="genre">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Genre ToModel(this Genre genre) => new M.Genre(genre.Ref, genre.Name, genre.StartsRadio);

    /// <summary>
    /// Maps <paramref name="playlist"/> to its API model
    /// </summary>
    /// <param name="playlist">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Playlist ToModel(this Playlist playlist) =>
        new M.Playlist(playlist.Ref, playlist.Name, playlist.TrackCount, playlist.ImageKey, playlist.Editable, playlist.StartsRadio, playlist.FromService);

    /// <summary>
    /// Maps <paramref name="item"/> to its API model
    /// </summary>
    /// <param name="item">The value to map</param>
    /// <returns>The API model</returns>
    public static M.CatalogItem ToModel(this CatalogItem item) =>
        new M.CatalogItem(
            item.Ref,
            EnumModels.Map<CatalogKind, M.CatalogKind>(item.Kind),
            item.Title,
            item.Subtitle,
            item.ImageKey,
            item.Playable,
            item.Queues,
            item.Album?.ToModel());

    /// <summary>
    /// Maps <paramref name="service"/> to its API model
    /// </summary>
    /// <param name="service">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Service ToModel(this Service service) => new M.Service(service.Ref, service.Name);

    /// <summary>
    /// Maps <paramref name="detail"/> to its API model
    /// </summary>
    /// <param name="detail">The value to map</param>
    /// <returns>The API model</returns>
    public static M.CatalogDetail ToModel(this CatalogDetail detail) => new M.CatalogDetail(detail.Items.ToModel(ToModel));

    /// <summary>
    /// Maps <paramref name="folder"/> to its API model
    /// </summary>
    /// <param name="folder">The value to map</param>
    /// <returns>The API model</returns>
    public static M.CatalogFolder ToModel(this CatalogFolder folder) =>
        new M.CatalogFolder(folder.Playable, folder.Queues, folder.Items.ToModel(ToModel));

    /// <summary>
    /// Maps <paramref name="page"/> to its API model
    /// </summary>
    /// <param name="page">The value to map</param>
    /// <param name="map">Maps an item of the page</param>
    /// <typeparam name="T">The type of the items of the page</typeparam>
    /// <typeparam name="TModel">The type of the API items</typeparam>
    /// <returns>The API model</returns>
    public static M.Page<TModel> ToModel<T, TModel>(this Page<T> page, Func<T, TModel> map) =>
        new M.Page<TModel>(page.Offset, page.Total, [.. page.Items.Select(map)]);

    /// <summary>
    /// Maps <paramref name="detail"/> to its API model
    /// </summary>
    /// <param name="detail">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ArtistDetail ToModel(this ArtistDetail detail) =>
        new M.ArtistDetail(detail.Artist.ToModel(), detail.Albums.ToModel(ToModel));

    /// <summary>
    /// Maps <paramref name="detail"/> to its API model
    /// </summary>
    /// <param name="detail">The value to map</param>
    /// <returns>The API model</returns>
    public static M.AlbumDetail ToModel(this AlbumDetail detail) =>
        new M.AlbumDetail(detail.Album.ToModel(), detail.Tracks.ToModel(ToModel));

    /// <summary>
    /// Maps <paramref name="info"/> to its API model
    /// </summary>
    /// <param name="info">The value to map</param>
    /// <returns>The API model</returns>
    public static M.AlbumInfo ToModel(this AlbumInfo info) =>
        new M.AlbumInfo(
            info.Year, info.Duration, info.Tracks, info.Discs, info.Codec, info.SampleRate, info.BitDepth, info.MixedFormats,
            info.Added, info.Path, info.DynamicRange);

    /// <summary>
    /// Maps <paramref name="detail"/> to its API model
    /// </summary>
    /// <param name="detail">The value to map</param>
    /// <returns>The API model</returns>
    public static M.GenreDetail ToModel(this GenreDetail detail) =>
        new M.GenreDetail(detail.Genre.ToModel(), detail.Albums.ToModel(ToModel));

    /// <summary>
    /// Maps <paramref name="detail"/> to its API model
    /// </summary>
    /// <param name="detail">The value to map</param>
    /// <returns>The API model</returns>
    public static M.PlaylistDetail ToModel(this PlaylistDetail detail) =>
        new M.PlaylistDetail(detail.Playlist.ToModel(), detail.Tracks.ToModel(ToModel));

    /// <summary>
    /// Maps the API model <paramref name="play"/> to its engine value
    /// </summary>
    /// <param name="play">The value to map</param>
    /// <returns>The engine value</returns>
    public static ItemPlay ToDomain(this M.ItemPlay play) =>
        new ItemPlay(play.Ref, EnumModels.Map<M.ItemAction, ItemAction>(play.Action), play.From);

    /// <summary>
    /// Maps the API model <paramref name="command"/> to its engine value
    /// </summary>
    /// <param name="command">The value to map</param>
    /// <returns>The engine value</returns>
    public static PlayerCommand ToDomain(this M.PlayerCommand command) => command switch
    {
        M.PlayerCommand.Play => new PlayerCommand.Play(),
        M.PlayerCommand.Pause => new PlayerCommand.Pause(),
        M.PlayerCommand.Stop => new PlayerCommand.Stop(),
        M.PlayerCommand.Next => new PlayerCommand.Next(),
        M.PlayerCommand.Previous => new PlayerCommand.Previous(),
        M.PlayerCommand.Seek seek => new PlayerCommand.Seek(seek.Seconds),
        M.PlayerCommand.SetShuffle shuffle => new PlayerCommand.SetShuffle(shuffle.On),
        M.PlayerCommand.SetRepeat repeat => new PlayerCommand.SetRepeat(EnumModels.Map<M.RepeatMode, RepeatMode>(repeat.Mode)),
        M.PlayerCommand.SetRadio radio => new PlayerCommand.SetRadio(radio.On),
        M.PlayerCommand.SetVolume volume => new PlayerCommand.SetVolume(volume.Value),
        M.PlayerCommand.StepVolume step => new PlayerCommand.StepVolume(step.Steps),
        M.PlayerCommand.SetMute mute => new PlayerCommand.SetMute(mute.Muted),
        M.PlayerCommand.PlayFromQueue from => new PlayerCommand.PlayFromQueue(from.ItemId),
        M.PlayerCommand.MoveInQueue move => new PlayerCommand.MoveInQueue(move.From, move.To),
        M.PlayerCommand.RemoveFromQueue remove => new PlayerCommand.RemoveFromQueue(remove.Index),
        M.PlayerCommand.ClearQueue => new PlayerCommand.ClearQueue(),
        M.PlayerCommand.SaveQueue save => new PlayerCommand.SaveQueue(save.Name),
        M.PlayerCommand.AddFavorite => new PlayerCommand.AddFavorite(),
        M.PlayerCommand.RemoveFavorite => new PlayerCommand.RemoveFavorite(),
        _ => throw ApiError.BadField("command"),
    };

    /// <summary>
    /// Maps the API model <paramref name="edit"/> to its engine value
    /// </summary>
    /// <param name="edit">The value to map</param>
    /// <param name="playlistRef">The playlist the edit applies to</param>
    /// <returns>The engine value</returns>
    public static PlaylistEdit ToDomain(this M.PlaylistEdit edit, string playlistRef) => edit switch
    {
        M.PlaylistEdit.Rename rename => new PlaylistEdit.Rename(rename.Name) { PlaylistRef = playlistRef },
        M.PlaylistEdit.Delete => new PlaylistEdit.Delete { PlaylistRef = playlistRef },
        M.PlaylistEdit.MoveTrack move => new PlaylistEdit.MoveTrack(move.From, move.To) { PlaylistRef = playlistRef },
        M.PlaylistEdit.RemoveTrack remove => new PlaylistEdit.RemoveTrack(remove.Index) { PlaylistRef = playlistRef },
        M.PlaylistEdit.AddTracks add => new PlaylistEdit.AddTracks(add.Ref) { PlaylistRef = playlistRef },
        _ => throw ApiError.BadField("change"),
    };

    #endregion

    #region Nested classes

    /// <summary>
    /// The flag of a transport command of the control, with the command of the API
    /// </summary>
    /// <param name="Command">The command of the control</param>
    /// <param name="Model">The command of the API</param>
    private sealed record TransportFlag(PlayerCommands Command, M.TransportCommand Model);

    #endregion
}
