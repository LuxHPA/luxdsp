// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// A LuxDSP player as the music server lists it: an LMS player, or the Roon zone of a LuxDSP player
/// </summary>
/// <param name="Id">The id of the player on the music server</param>
/// <param name="Name">The name of the player</param>
/// <param name="Playing">Whether the player plays</param>
/// <param name="LuxDspPlayerId">The id of the LuxDSP player this player of the music server is, as LuxDSP lists its
/// players</param>
public sealed record PlayerEntry(string Id, string Name, bool Playing, string LuxDspPlayerId);

/// <summary>
/// What the followed player shows: its state, the current track and the summary of its queue
/// </summary>
/// <param name="Player">The state of the player</param>
/// <param name="NowPlaying">The current track, when there is one</param>
/// <param name="Queue">The summary of the queue</param>
/// <param name="Failed">The last track that could not play, for a player whose queue LuxDSP keeps</param>
public sealed record PlayerSnapshot(
    ControlPlayer Player, NowPlaying? NowPlaying, QueueSummary Queue, FailedTrack? Failed = null);

/// <summary>
/// The last track a player could not play
/// </summary>
/// <param name="Id">Grows at each failure: a new value is a new failure, also of the same track</param>
/// <param name="Title">The title of the track</param>
public sealed record FailedTrack(ulong Id, string Title);

/// <summary>
/// The state of a player
/// </summary>
/// <param name="Id">The id of the player on the music server</param>
/// <param name="Name">The name of the player</param>
/// <param name="State">Playing, paused, loading or stopped</param>
/// <param name="Commands">The transport commands the player takes now</param>
/// <param name="Shuffle">Whether the queue plays shuffled</param>
/// <param name="Repeat">The repeat mode</param>
/// <param name="Radio">The radio that continues when the queue ends</param>
/// <param name="Volume">The volume</param>
public sealed record ControlPlayer(
    string Id,
    string Name,
    PlayState State,
    PlayerCommands Commands,
    bool Shuffle,
    RepeatMode Repeat,
    RadioState Radio,
    PlayerVolume Volume);

/// <summary>
/// What a player does
/// </summary>
public enum PlayState
{
    /// <summary>
    /// Playing
    /// </summary>
    Playing,

    /// <summary>
    /// Paused
    /// </summary>
    Paused,

    /// <summary>
    /// Asked to play, waiting for the audio to start
    /// </summary>
    Loading,

    /// <summary>
    /// Stopped
    /// </summary>
    Stopped,
}

/// <summary>
/// The transport commands a player takes now
/// </summary>
[Flags]
public enum PlayerCommands
{
    /// <summary>
    /// None
    /// </summary>
    None = 0,

    /// <summary>
    /// Starts playing
    /// </summary>
    Play = 1,

    /// <summary>
    /// Pauses
    /// </summary>
    Pause = 2,

    /// <summary>
    /// Stops
    /// </summary>
    Stop = 4,

    /// <summary>
    /// Goes to the next track
    /// </summary>
    Next = 8,

    /// <summary>
    /// Goes to the start of the track or to the previous one
    /// </summary>
    Previous = 16,

    /// <summary>
    /// Moves within the current track
    /// </summary>
    Seek = 32,
}

/// <summary>
/// The repeat mode of a player
/// </summary>
public enum RepeatMode
{
    /// <summary>
    /// No repeat
    /// </summary>
    Off,

    /// <summary>
    /// The current track repeats
    /// </summary>
    One,

    /// <summary>
    /// The whole queue repeats
    /// </summary>
    All,
}

/// <summary>
/// The radio that continues playing similar music when the queue ends
/// </summary>
public enum RadioState
{
    /// <summary>
    /// On
    /// </summary>
    On,

    /// <summary>
    /// Off
    /// </summary>
    Off,

    /// <summary>
    /// The music server has no source for it
    /// </summary>
    Unavailable,
}

/// <summary>
/// The volume of a player, in dB
/// </summary>
/// <param name="Kind">Absolute on a scale, by steps only, or fixed</param>
/// <param name="Value">
/// The level in dB, one of <paramref name="Scale"/>, with <see cref="VolumeKind.Absolute"/>; <see langword="null"/> is
/// silence
/// </param>
/// <param name="Scale">
/// The levels in dB the volume takes, from the lowest position of the control of the music server to the highest, with
/// <see cref="VolumeKind.Absolute"/>; <see langword="null"/> is silence. Each level appears once.
/// </param>
/// <param name="Muted">Whether the player is muted</param>
public sealed record PlayerVolume(VolumeKind Kind, double? Value, IReadOnlyList<double?>? Scale, bool Muted);

/// <summary>
/// How the volume of a player changes
/// </summary>
public enum VolumeKind
{
    /// <summary>
    /// To a value of its scale
    /// </summary>
    Absolute,

    /// <summary>
    /// Only up or down by steps, without a value
    /// </summary>
    Incremental,

    /// <summary>
    /// Not at all
    /// </summary>
    Fixed,
}

/// <summary>
/// The current track of a player
/// </summary>
/// <param name="Line1">The first line, the title</param>
/// <param name="Line2">The second line, the artist</param>
/// <param name="Line3">The third line, the album</param>
/// <param name="Duration">The duration in seconds, when the track has one</param>
/// <param name="Position">The position in seconds when the snapshot was taken</param>
/// <param name="ImageKey">The key of the cover for <see cref="IMusicLibrary.GetImageAsync"/></param>
/// <param name="ArtistImageKey">The key of an image of the artist</param>
/// <param name="Favorite">Whether the track is among the favorites; <see langword="null"/> when it cannot be one</param>
/// <param name="Ref">The reference of the track for <see cref="IPlayerControl.PlayAsync"/>, where the music server tells it</param>
/// <param name="AlbumRef">
/// The reference of the album for <see cref="IMusicLibrary.GetAlbumAsync"/>, where the music server tells it
/// </param>
/// <param name="ArtistRef">
/// The reference of the artist for <see cref="IMusicLibrary.GetArtistAsync"/>, where the music server tells it
/// </param>
/// <param name="StartsRadio">The track takes <see cref="ItemAction.StartRadio"/> with <paramref name="Ref"/></param>
public sealed record NowPlaying(
    string Line1,
    string? Line2,
    string? Line3,
    double? Duration,
    double? Position,
    string? ImageKey,
    string? ArtistImageKey,
    bool? Favorite,
    string? Ref,
    string? AlbumRef,
    string? ArtistRef,
    bool StartsRadio);

/// <summary>
/// The summary of the queue of a player; its items come a page at a time
/// </summary>
/// <param name="Count">The number of items</param>
/// <param name="CurrentIndex">The index of the current item</param>
/// <param name="RemainingSeconds">The playing time left in the queue, from the position of the current item</param>
/// <param name="Version">Changes whenever the items change</param>
public sealed record QueueSummary(int Count, int? CurrentIndex, double? RemainingSeconds, string Version);

/// <summary>
/// A page of the queue of a player
/// </summary>
/// <param name="Offset">The index of the first item</param>
/// <param name="Count">The number of items of the queue</param>
/// <param name="Version">The version of the queue the items belong to</param>
/// <param name="Items">The items</param>
public sealed record QueuePage(int Offset, int Count, string Version, IReadOnlyList<QueueItem> Items);

/// <summary>
/// An item of a queue
/// </summary>
/// <param name="Id">The id that plays the queue from the item</param>
/// <param name="Line1">The first line, the title</param>
/// <param name="Line2">The second line, the artist</param>
/// <param name="Line3">The third line, the album</param>
/// <param name="Duration">The duration in seconds</param>
/// <param name="ImageKey">The key of the cover</param>
/// <param name="Ref">The reference of the track for <see cref="IPlayerControl.PlayAsync"/>, where the music server tells it</param>
/// <param name="AlbumRef">
/// The reference of the album for <see cref="IMusicLibrary.GetAlbumAsync"/>, where the music server tells it
/// </param>
/// <param name="ArtistRef">
/// The reference of the artist for <see cref="IMusicLibrary.GetArtistAsync"/>, where the music server tells it
/// </param>
/// <param name="StartsRadio">The track takes <see cref="ItemAction.StartRadio"/> with <paramref name="Ref"/></param>
public sealed record QueueItem(
    string Id,
    string Line1,
    string? Line2,
    string? Line3,
    double? Duration,
    string? ImageKey,
    string? Ref = null,
    string? AlbumRef = null,
    string? ArtistRef = null,
    bool StartsRadio = false);

/// <summary>
/// What a control offers beyond the common player, from which the interface decides what to show
/// </summary>
/// <param name="EditableQueue">The queue can be reordered, its items removed and every item but the current one cleared</param>
/// <param name="ArtistImage">The current track has an image of the artist</param>
/// <param name="ZoneName">The music server gives the player a name of its own</param>
/// <param name="Sorts">The orders each list of the library takes</param>
/// <param name="Indexes">The lists of the library that tell where each initial letter starts</param>
/// <param name="Filters">The lists of the library that take a filter</param>
/// <param name="ShufflePlay">
/// An artist, an album, a genre or a saved playlist of the library takes <see cref="ItemAction.PlayShuffled"/>
/// </param>
/// <param name="AlbumFormats">
/// The pages of albums carry the format only of the albums whose format the control already read; the others take it
/// from <see cref="IMusicLibrary.GetAlbumFormatsAsync"/>
/// </param>
/// <param name="Waveforms">
/// The control tells the identity, the duration and the position of the track of a LuxDSP player, which place the
/// envelope LuxDSP measures
/// </param>
/// <param name="Services">The music server has online services, from <see cref="IMusicLibrary.GetServicesAsync"/></param>
/// <param name="Radio">The music server has a radio, from <see cref="IMusicLibrary.GetRadioAsync"/></param>
public sealed record ControlCapabilities(
    bool EditableQueue,
    bool ArtistImage,
    bool ZoneName,
    LibrarySorts Sorts,
    LibraryIndexes Indexes,
    LibraryFilters Filters,
    bool ShufflePlay,
    bool AlbumFormats,
    bool Waveforms,
    bool Services,
    bool Radio);

/// <summary>
/// An order of a list of the library
/// </summary>
public enum LibrarySort
{
    /// <summary>
    /// By the name or the title of the item, A to Z
    /// </summary>
    Name,

    /// <summary>
    /// By the artist, A to Z, then by the title
    /// </summary>
    Artist,

    /// <summary>
    /// By the year of release, oldest first, then by the title
    /// </summary>
    Year,

    /// <summary>
    /// By the album, A to Z, then by the disc and the number of the track
    /// </summary>
    Album,

    /// <summary>
    /// By the date the item was added to the library, newest first
    /// </summary>
    Added,

    /// <summary>
    /// By the number of plays, most played first
    /// </summary>
    MostPlayed,
}

/// <summary>
/// The orders each list of the library takes, the first the one the list has without asking. A list with none keeps the
/// order of the music server and takes no choice: a control lists only the orders its music server sorts the whole list
/// by.
/// </summary>
/// <param name="Artists">The orders of the artists</param>
/// <param name="Albums">The orders of the albums</param>
/// <param name="Tracks">The orders of the tracks</param>
/// <param name="Genres">The orders of the genres</param>
/// <param name="Playlists">The orders of the saved playlists</param>
public sealed record LibrarySorts(
    IReadOnlyList<LibrarySort> Artists,
    IReadOnlyList<LibrarySort> Albums,
    IReadOnlyList<LibrarySort> Tracks,
    IReadOnlyList<LibrarySort> Genres,
    IReadOnlyList<LibrarySort> Playlists);

/// <summary>
/// The lists of the library that tell where each initial letter starts, in each order whose first key is a name or a
/// title; in the other orders the list has no letters. The letters are those of the whole list, without a filter.
/// </summary>
/// <param name="Artists">The artists tell it, with <see cref="IMusicLibrary.GetArtistIndexAsync"/></param>
/// <param name="Albums">The albums tell it, with <see cref="IMusicLibrary.GetAlbumIndexAsync"/></param>
/// <param name="Genres">The genres tell it, with <see cref="IMusicLibrary.GetGenreIndexAsync"/></param>
public sealed record LibraryIndexes(bool Artists, bool Albums, bool Genres);

/// <summary>
/// The lists of the library that take a filter, the text the names or the titles of their items hold, as the music
/// server matches it; a filtered list may come in the order of relevance of the music server rather than in the order
/// asked
/// </summary>
/// <param name="Artists">The artists take it</param>
/// <param name="Albums">The albums take it</param>
/// <param name="Tracks">The tracks take it</param>
/// <param name="Genres">The genres take it</param>
/// <param name="Playlists">The saved playlists take it</param>
public sealed record LibraryFilters(bool Artists, bool Albums, bool Tracks, bool Genres, bool Playlists)
{
    #region Static fields

    /// <summary>
    /// Every list takes a filter
    /// </summary>
    public static readonly LibraryFilters All = new LibraryFilters(true, true, true, true, true);

    #endregion
}

/// <summary>
/// Where an initial letter starts in a list of the library: the index of its first item. The letters are <c>#</c>, for
/// the items before A, and A to Z, in the order of the list; a letter without items is left out, and the items after Z
/// belong to Z.
/// </summary>
/// <param name="Letter">The letter</param>
/// <param name="Offset">The index of its first item</param>
public sealed record IndexLetter(char Letter, int Offset)
{
    #region Public methods

    /// <summary>
    /// Where each initial letter starts in a list, from the count of the items under each first character of their sort
    /// key. A letter A to Z starts at its first character; the characters before the first letter, as digits, start
    /// <c>#</c>, and those after a letter belong to it. Counts without letters, as those of years, give none.
    /// </summary>
    /// <param name="counts">The first characters, each with the count of its items, in the order of the list</param>
    /// <returns>The letters, in the order of the list</returns>
    public static IReadOnlyList<IndexLetter> FromCounts(IEnumerable<KeyValuePair<string, int>> counts)
    {
        List<IndexLetter> letters = new List<IndexLetter>();
        int offset = 0;

        foreach (KeyValuePair<string, int> entry in counts)
        {
            char letter = entry.Key.Length > 0 ? char.ToUpperInvariant(entry.Key[0]) : '#';
            if (letter >= 'A' && letter <= 'Z')
            {
                if (letters.All(known => known.Letter != letter))
                    letters.Add(new IndexLetter(letter, offset));
            }
            else if (letters.Count == 0)
            {
                letters.Add(new IndexLetter('#', offset));
            }
            offset += entry.Value;
        }
        return letters.Any(known => known.Letter != '#') ? letters : Array.Empty<IndexLetter>();
    }

    #endregion
}

/// <summary>
/// A page of a list of the music server
/// </summary>
/// <typeparam name="T">The kind of the items</typeparam>
/// <param name="Offset">The index of the first item</param>
/// <param name="Total">The number of items of the whole list</param>
/// <param name="Items">The items</param>
public sealed record Page<T>(int Offset, int Total, IReadOnlyList<T> Items)
{
    #region Public methods

    /// <summary>
    /// A page of a list read whole
    /// </summary>
    /// <param name="all">The whole list</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items kept</param>
    /// <returns>The page</returns>
    public static Page<T> Of(IReadOnlyList<T> all, int offset, int count) =>
        new Page<T>(offset, all.Count, [.. all.Skip(offset).Take(count)]);

    /// <summary>
    /// The page with each item as another one
    /// </summary>
    /// <typeparam name="TResult">The kind of the items of the result</typeparam>
    /// <param name="map">Makes the item of the result</param>
    /// <returns>The page</returns>
    public Page<TResult> Map<TResult>(Func<T, TResult> map) =>
        new Page<TResult>(this.Offset, this.Total, [.. this.Items.Select(map)]);

    #endregion
}

/// <summary>
/// An artist of the library or of an online service
/// </summary>
/// <param name="Ref">The reference of the artist, which only the control reads</param>
/// <param name="Name">The name</param>
/// <param name="ImageKey">The key of an image of the artist</param>
/// <param name="StartsRadio">The artist takes <see cref="ItemAction.StartRadio"/></param>
/// <param name="FromService">
/// The artist comes from an online service and opens as a folder of its catalog with
/// <see cref="IMusicLibrary.GetFolderAsync"/>
/// </param>
public sealed record Artist(string Ref, string Name, string? ImageKey, bool StartsRadio, bool FromService = false);

/// <summary>
/// An album of the library or of an online service
/// </summary>
/// <param name="Ref">The reference of the album, which only the control reads</param>
/// <param name="Title">The title</param>
/// <param name="Artist">The artist</param>
/// <param name="Year">The year of release</param>
/// <param name="ImageKey">The key of the cover</param>
/// <param name="StartsRadio">The album takes <see cref="ItemAction.StartRadio"/></param>
/// <param name="FromService">
/// The album comes from an online service and opens as a folder of its catalog with
/// <see cref="IMusicLibrary.GetFolderAsync"/>
/// </param>
/// <param name="ArtistRef">
/// The reference of the artist for <see cref="IMusicLibrary.GetArtistAsync"/>, where the music server tells it
/// </param>
/// <param name="Codec">The codec of the tracks, such as <c>FLAC</c>, where the music server tells it</param>
/// <param name="SampleRate">The sample rate in Hz, where the music server tells it</param>
/// <param name="BitDepth">The bits per sample, where the music server tells it</param>
/// <param name="MixedFormats">
/// The tracks have different formats, and the album has none of its own; false where the music server does not tell
/// </param>
public sealed record Album(
    string Ref,
    string Title,
    string? Artist,
    int? Year,
    string? ImageKey,
    bool StartsRadio,
    bool FromService = false,
    string? ArtistRef = null,
    string? Codec = null,
    int? SampleRate = null,
    int? BitDepth = null,
    bool MixedFormats = false);

/// <summary>
/// The format of an album of the library; a value the music server does not have is <see langword="null"/>
/// </summary>
/// <param name="Ref">The reference of the album</param>
/// <param name="Codec">The codec of the tracks, such as <c>FLAC</c></param>
/// <param name="SampleRate">The sample rate in Hz</param>
/// <param name="BitDepth">The bits per sample</param>
/// <param name="MixedFormats">The tracks have different formats, and the album has none of its own</param>
public sealed record AlbumFormat(string Ref, string? Codec, int? SampleRate, int? BitDepth, bool MixedFormats);

/// <summary>
/// A track of the library or of an online service
/// </summary>
/// <param name="Ref">The reference of the track, which only the control reads</param>
/// <param name="Title">The title</param>
/// <param name="Artist">The artist</param>
/// <param name="Album">The album</param>
/// <param name="Duration">The duration in seconds</param>
/// <param name="Number">The number of the track on its album, on its disc on an album of more discs</param>
/// <param name="Disc">The number of the disc of the track on an album of more discs</param>
/// <param name="ImageKey">The key of the cover</param>
/// <param name="StartsRadio">The track takes <see cref="ItemAction.StartRadio"/></param>
/// <param name="AlbumRef">
/// The reference of the album for <see cref="IMusicLibrary.GetAlbumAsync"/>, where the music server tells it
/// </param>
/// <param name="ArtistRef">
/// The reference of the artist for <see cref="IMusicLibrary.GetArtistAsync"/>, where the music server tells it
/// </param>
/// <param name="FromService">The track comes from an online service and only plays</param>
public sealed record Track(
    string Ref,
    string Title,
    string? Artist,
    string? Album,
    double? Duration,
    int? Number,
    int? Disc,
    string? ImageKey,
    bool StartsRadio,
    string? AlbumRef = null,
    string? ArtistRef = null,
    bool FromService = false);

/// <summary>
/// A genre of the library
/// </summary>
/// <param name="Ref">The reference of the genre, which only the control reads</param>
/// <param name="Name">The name</param>
/// <param name="StartsRadio">The genre takes <see cref="ItemAction.StartRadio"/></param>
public sealed record Genre(string Ref, string Name, bool StartsRadio);

/// <summary>
/// A saved playlist, or a playlist of an online service
/// </summary>
/// <param name="Ref">The reference of the playlist, which only the control reads</param>
/// <param name="Name">The name</param>
/// <param name="TrackCount">The number of its tracks</param>
/// <param name="ImageKey">The key of its image</param>
/// <param name="Editable">
/// The playlist takes <see cref="PlaylistEdit"/>
/// </param>
/// <param name="StartsRadio">The playlist takes <see cref="ItemAction.StartRadio"/></param>
/// <param name="FromService">
/// The playlist comes from an online service and opens as a folder of its catalog with
/// <see cref="IMusicLibrary.GetFolderAsync"/>
/// </param>
public sealed record Playlist(
    string Ref, string Name, int? TrackCount, string? ImageKey, bool Editable, bool StartsRadio, bool FromService = false);

/// <summary>
/// An item of a catalog without a type of music, such as the favorites, an online service or the internet radio: a
/// folder, which opens, a content or a station, which play, or the title of the section of the items after it
/// </summary>
/// <param name="Ref">The reference of the item, which only the control reads</param>
/// <param name="Kind">Folder, content, station or section</param>
/// <param name="Title">The title</param>
/// <param name="Subtitle">The line under the title</param>
/// <param name="ImageKey">The key of its image</param>
/// <param name="Playable">The item takes <see cref="ItemAction.PlayNow"/>; a content and a station always do</param>
/// <param name="Queues">
/// The item, playable, also takes <see cref="ItemAction.PlayNext"/> and <see cref="ItemAction.AddToQueue"/>
/// </param>
/// <param name="Album">The album of the library the item stands for, which opens in place of the item</param>
public sealed record CatalogItem(
    string Ref, CatalogKind Kind, string Title, string? Subtitle, string? ImageKey, bool Playable, bool Queues, Album? Album = null)
{
    #region Static fields

    /// <summary>
    /// The folders of the favorites of a music server that keeps apart those of each kind
    /// </summary>
    public static readonly IReadOnlyList<CatalogItem> FavoriteFolders =
    [
        new CatalogItem("favorites:albums", CatalogKind.Folder, "Albums", null, null, false, false),
        new CatalogItem("favorites:artists", CatalogKind.Folder, "Artists", null, null, false, false),
        new CatalogItem("favorites:tracks", CatalogKind.Folder, "Tracks", null, null, false, false),
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// An album as an item of a catalog, which stands for the album
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The item</returns>
    public static CatalogItem Of(Album album) =>
        new CatalogItem(album.Ref, CatalogKind.Folder, album.Title, album.Artist, album.ImageKey, true, true, album);

    /// <summary>
    /// An artist as a folder of its albums, which plays
    /// </summary>
    /// <param name="artist">The artist</param>
    /// <returns>The item</returns>
    public static CatalogItem Of(Artist artist) =>
        new CatalogItem(artist.Ref, CatalogKind.Folder, artist.Name, null, artist.ImageKey, true, true);

    /// <summary>
    /// A track as an item of a catalog, which plays
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The item</returns>
    public static CatalogItem Of(Track track) =>
        new CatalogItem(track.Ref, CatalogKind.Content, track.Title, track.Artist, track.ImageKey, true, true);

    #endregion
}

/// <summary>
/// What an item of a catalog is
/// </summary>
public enum CatalogKind
{
    /// <summary>
    /// Opens a level of the catalog with <see cref="IMusicLibrary.GetFolderAsync"/>
    /// </summary>
    Folder,

    /// <summary>
    /// Plays
    /// </summary>
    Content,

    /// <summary>
    /// A station of the internet radio, which plays
    /// </summary>
    Station,

    /// <summary>
    /// The title of the section of the items after it, which neither opens nor plays
    /// </summary>
    Section,
}

/// <summary>
/// An online service or app of the music server
/// </summary>
/// <param name="Ref">The reference of the service, which only the control reads</param>
/// <param name="Name">The name</param>
public sealed record Service(string Ref, string Name);

/// <summary>
/// The top of a catalog, an online service or the internet radio, with a page of its items
/// </summary>
/// <param name="Items">The page of its items</param>
public sealed record CatalogDetail(Page<CatalogItem> Items);

/// <summary>
/// A folder of a catalog with a page of its items
/// </summary>
/// <param name="Playable">
/// The folder takes <see cref="ItemAction.PlayNow"/>; <see langword="null"/> when the page does not tell, and the item
/// of the folder does
/// </param>
/// <param name="Queues">
/// The folder, playable, also takes <see cref="ItemAction.PlayNext"/> and <see cref="ItemAction.AddToQueue"/>;
/// <see langword="null"/> when the page does not tell
/// </param>
/// <param name="Items">The page of its items</param>
public sealed record CatalogFolder(bool? Playable, bool? Queues, Page<CatalogItem> Items);

/// <summary>
/// An artist with a page of its albums
/// </summary>
/// <param name="Artist">The artist</param>
/// <param name="Albums">The page of its albums</param>
public sealed record ArtistDetail(Artist Artist, Page<Album> Albums)
{
    /// <summary>
    /// The artist with a page of its albums but one, from its albums read from the first: the total leaves the album out
    /// once it is among those read
    /// </summary>
    /// <param name="albumRef">The <see cref="Album.Ref"/> of the album left out</param>
    /// <param name="offset">The index of the first album of the page, among the others</param>
    /// <param name="count">Most albums kept</param>
    /// <returns>The artist with the page of the albums kept</returns>
    public ArtistDetail Without(string albumRef, int offset, int count)
    {
        List<Album> others = [.. this.Albums.Items.Where(album => album.Ref != albumRef)];
        int total = others.Count < this.Albums.Items.Count ? this.Albums.Total - 1 : this.Albums.Total;
        return this with { Albums = new Page<Album>(offset, total, [.. others.Skip(offset).Take(count)]) };
    }
}

/// <summary>
/// An album with a page of its tracks, in their order on the album
/// </summary>
/// <param name="Album">The album</param>
/// <param name="Tracks">The page of its tracks</param>
public sealed record AlbumDetail(Album Album, Page<Track> Tracks);

/// <summary>
/// What the music server knows of an album of the library, for its sheet of information; a value the music server does
/// not have is <see langword="null"/>
/// </summary>
/// <param name="Year">The year of release, of the original release where the music server tells it</param>
/// <param name="Duration">The total duration in seconds</param>
/// <param name="Tracks">The number of tracks</param>
/// <param name="Discs">The number of discs</param>
/// <param name="Codec">The codec of the tracks, such as <c>FLAC</c>, when all of them share their format</param>
/// <param name="SampleRate">The sample rate in Hz, when all the tracks share their format</param>
/// <param name="BitDepth">The bits per sample, when all the tracks share their format</param>
/// <param name="MixedFormats">The tracks have different formats, and the album has none of its own</param>
/// <param name="Added">When the album was added to the library</param>
/// <param name="Path">The folder of the files of the album, the one that holds all of them</param>
/// <param name="DynamicRange">The dynamic range in LU, the EBU R128 loudness range of an analysed album</param>
public sealed record AlbumInfo(
    int? Year,
    double? Duration,
    int? Tracks,
    int? Discs,
    string? Codec,
    int? SampleRate,
    int? BitDepth,
    bool MixedFormats,
    DateTimeOffset? Added,
    string? Path,
    double? DynamicRange)
{
    #region Public methods

    /// <summary>
    /// The information of an album gathered from all its tracks: their format is the album's when they share codec,
    /// sample rate and bits, mixed otherwise; the album was added when its first track was
    /// </summary>
    /// <param name="year">The year of release</param>
    /// <param name="discs">The number of discs</param>
    /// <param name="tracks">All the tracks of the album</param>
    /// <returns>The information</returns>
    public static AlbumInfo FromTracks(int? year, int? discs, IReadOnlyList<TrackInfo> tracks)
    {
        List<TrackFormat> formats = [.. tracks.Select(track => track.Format).Distinct()];
        List<double> durations = [.. tracks.Select(track => track.Duration).OfType<double>()];
        TrackFormat? format = formats.Count == 1 ? formats[0] : null;

        return new AlbumInfo(
            year,
            durations.Count > 0 ? durations.Sum() : null,
            tracks.Count > 0 ? tracks.Count : null,
            discs,
            format?.Codec,
            format?.SampleRate,
            format?.BitDepth,
            formats.Count > 1,
            tracks.Min(track => track.Added),
            FolderOf(tracks.Select(track => track.File).OfType<string>()),
            null);
    }

    /// <summary>
    /// The deepest folder that holds all <paramref name="files"/>, as the music server writes their paths, with either
    /// separator: the folder of an album whose discs sit in folders of their own is the one above them
    /// </summary>
    /// <param name="files">The paths of the files</param>
    /// <returns>The folder; <see langword="null"/> without files, or when they share no folder</returns>
    public static string? FolderOf(IEnumerable<string> files)
    {
        char[] separators = ['/', '\\'];
        string? folder = null;

        foreach (string file in files)
        {
            string directory = file.Substring(0, Math.Max(0, file.LastIndexOfAny(separators)));
            if (folder is null)
            {
                folder = directory;
                continue;
            }

            // Up one folder at a time, until the folder holds this file too
            while (folder.Length > 0 && directory != folder
                   && !(directory.StartsWith(folder, StringComparison.Ordinal) && separators.Contains(directory[folder.Length])))
                folder = folder.Substring(0, Math.Max(0, folder.LastIndexOfAny(separators)));
        }
        return string.IsNullOrEmpty(folder) ? null : folder;
    }

    #endregion
}

/// <summary>
/// The format of a track; a value the music server does not have is <see langword="null"/>
/// </summary>
/// <param name="Codec">The codec, such as <c>FLAC</c></param>
/// <param name="SampleRate">The sample rate in Hz</param>
/// <param name="BitDepth">The bits per sample</param>
public sealed record TrackFormat(string? Codec, int? SampleRate, int? BitDepth)
{
    #region Public methods

    /// <summary>
    /// The format of a track as FFmpeg tells it. It names PCM and DSD by how the samples are written: the name is the
    /// one of the file. It counts DSD in bytes of 8 samples of 1 bit.
    /// </summary>
    /// <param name="codec">The codec</param>
    /// <param name="path">The path of the file</param>
    /// <param name="sampleRate">The sample rate in Hz; of DSD, in bytes per second and channel</param>
    /// <param name="bitDepth">The bits per sample; absent for a lossy codec</param>
    /// <returns>The format</returns>
    public static TrackFormat FromFfmpeg(string? codec, string? path, int? sampleRate, int? bitDepth)
    {
        codec = codec?.ToUpperInvariant();
        bool dsd = codec?.StartsWith("DSD_", StringComparison.Ordinal) == true;
        if (dsd || codec?.StartsWith("PCM", StringComparison.Ordinal) == true)
            codec = NameOf(Path.GetExtension(path)?.TrimStart('.'));
        else if (codec?.StartsWith("WMA", StringComparison.Ordinal) == true)
            codec = "WMA";
        return dsd ? new TrackFormat(codec, sampleRate * 8, 1) : new TrackFormat(codec, sampleRate, bitDepth);
    }

    /// <summary>
    /// The name of the format of the files with an extension, one for all the extensions of the format
    /// </summary>
    /// <param name="extension">The extension, without the dot</param>
    /// <returns>The name; <see langword="null"/> without an extension</returns>
    public static string? NameOf(string? extension) => extension?.ToUpperInvariant() switch
    {
        "AIF" => "AIFF",
        "WV" => "WAVPACK",
        string name => name,
        null => null,
    };

    #endregion
}

/// <summary>
/// What the information of an album gathers from one of its tracks
/// </summary>
/// <param name="Format">The format</param>
/// <param name="Duration">The duration in seconds</param>
/// <param name="Added">When the track was added to the library</param>
/// <param name="File">The path of the file; <see langword="null"/> for a track without a local file</param>
public sealed record TrackInfo(TrackFormat Format, double? Duration, DateTimeOffset? Added, string? File);

/// <summary>
/// A genre with a page of its albums
/// </summary>
/// <param name="Genre">The genre</param>
/// <param name="Albums">The page of its albums</param>
public sealed record GenreDetail(Genre Genre, Page<Album> Albums);

/// <summary>
/// A saved playlist with a page of its tracks, in their order in the playlist
/// </summary>
/// <param name="Playlist">The playlist</param>
/// <param name="Tracks">The page of its tracks</param>
public sealed record PlaylistDetail(Playlist Playlist, Page<Track> Tracks);

/// <summary>
/// What plays an item on a player
/// </summary>
/// <param name="Ref">The reference of the item: an artist, an album, a track, a genre, a playlist or an item of a catalog</param>
/// <param name="Action">The action</param>
/// <param name="From">
/// With <see cref="ItemAction.PlayNow"/> on an album, a playlist or a folder of a catalog, the index of the item the
/// playing starts from
/// </param>
public sealed record ItemPlay(string Ref, ItemAction Action, int? From = null);

/// <summary>
/// An action on an item that plays
/// </summary>
public enum ItemAction
{
    /// <summary>
    /// Plays the item now
    /// </summary>
    PlayNow,

    /// <summary>
    /// Plays the item after the current track
    /// </summary>
    PlayNext,

    /// <summary>
    /// Adds the item at the end of the queue
    /// </summary>
    AddToQueue,

    /// <summary>
    /// Starts a radio from the item
    /// </summary>
    StartRadio,

    /// <summary>
    /// Plays the tracks of an artist, an album, a genre or a saved playlist of the library now, shuffled, with
    /// <see cref="ControlCapabilities.ShufflePlay"/>; the shuffle of the player may stay on
    /// </summary>
    PlayShuffled,
}

/// <summary>
/// What an action on an item leads to
/// </summary>
/// <param name="Outcome">What the interface does next</param>
public sealed record PlayResult(ActionOutcome Outcome);

/// <summary>
/// What the interface does once an action on an item is carried out
/// </summary>
public enum ActionOutcome
{
    /// <summary>
    /// Nothing
    /// </summary>
    None,

    /// <summary>
    /// Goes to the current track: the item plays
    /// </summary>
    NowPlaying,
}

/// <summary>
/// An image of the music server
/// </summary>
/// <param name="Content">The bytes of the image</param>
/// <param name="ContentType">Its media type, such as <c>image/jpeg</c></param>
public sealed record ControlImage(byte[] Content, string ContentType);
