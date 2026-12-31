// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The body of every answer of the server
/// </summary>
internal sealed record SubsonicAnswer
{
    /// <summary>
    /// The answer
    /// </summary>
    [JsonPropertyName("subsonic-response")]
    public SubsonicResponse? Response { get; init; }
}

/// <summary>
/// The answer to a method, with the part the method fills
/// </summary>
internal sealed record SubsonicResponse
{
    /// <summary>
    /// <c>ok</c> or <c>failed</c>
    /// </summary>
    public string? Status { get; init; }

    /// <summary>
    /// Why the method failed
    /// </summary>
    public SubsonicError? Error { get; init; }

    /// <summary>
    /// The music libraries
    /// </summary>
    public SubsonicMusicFolders? MusicFolders { get; init; }

    /// <summary>
    /// The state of the scan
    /// </summary>
    public SubsonicScanStatus? ScanStatus { get; init; }

    /// <summary>
    /// All the artists
    /// </summary>
    public SubsonicArtists? Artists { get; init; }

    /// <summary>
    /// An artist with its albums
    /// </summary>
    public SubsonicArtist? Artist { get; init; }

    /// <summary>
    /// An album with its songs
    /// </summary>
    public SubsonicAlbum? Album { get; init; }

    /// <summary>
    /// A page of albums
    /// </summary>
    public SubsonicAlbums? AlbumList2 { get; init; }

    /// <summary>
    /// A song
    /// </summary>
    public SubsonicSong? Song { get; init; }

    /// <summary>
    /// A page of the songs of a genre
    /// </summary>
    public SubsonicSongs? SongsByGenre { get; init; }

    /// <summary>
    /// All the genres
    /// </summary>
    public SubsonicGenres? Genres { get; init; }

    /// <summary>
    /// What a search found
    /// </summary>
    public SubsonicItems? SearchResult3 { get; init; }

    /// <summary>
    /// The favorites
    /// </summary>
    public SubsonicItems? Starred2 { get; init; }

    /// <summary>
    /// All the playlists
    /// </summary>
    public SubsonicPlaylists? Playlists { get; init; }

    /// <summary>
    /// A playlist with its songs
    /// </summary>
    public SubsonicPlaylist? Playlist { get; init; }

    /// <summary>
    /// The internet stations
    /// </summary>
    public SubsonicStations? InternetRadioStations { get; init; }
}

/// <summary>
/// A failure of a method
/// </summary>
internal sealed record SubsonicError
{
    /// <summary>
    /// The code of the specification
    /// </summary>
    public int Code { get; init; }

    /// <summary>
    /// The message
    /// </summary>
    public string? Message { get; init; }
}

/// <summary>
/// The music libraries
/// </summary>
internal sealed record SubsonicMusicFolders
{
    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("musicFolder")]
    public IReadOnlyList<SubsonicMusicFolder>? Items { get; init; }
}

/// <summary>
/// A music library
/// </summary>
internal sealed record SubsonicMusicFolder
{
    /// <summary>
    /// The id, a number or a text
    /// </summary>
    public JsonElement Id { get; init; }

    /// <summary>
    /// The name
    /// </summary>
    public string? Name { get; init; }
}

/// <summary>
/// The state of the scan
/// </summary>
internal sealed record SubsonicScanStatus
{
    /// <summary>
    /// Whether the server is scanning its files
    /// </summary>
    public bool Scanning { get; init; }

    /// <summary>
    /// The end of the last scan
    /// </summary>
    public string? LastScan { get; init; }

    /// <summary>
    /// The items scanned
    /// </summary>
    public long? Count { get; init; }
}

/// <summary>
/// The artists, by letter
/// </summary>
internal sealed record SubsonicArtists
{
    /// <summary>
    /// The letters
    /// </summary>
    public IReadOnlyList<SubsonicIndex>? Index { get; init; }
}

/// <summary>
/// The artists of a letter
/// </summary>
internal sealed record SubsonicIndex
{
    /// <summary>
    /// The letter
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("artist")]
    public IReadOnlyList<SubsonicArtist>? Items { get; init; }
}

/// <summary>
/// An artist
/// </summary>
internal sealed record SubsonicArtist
{
    /// <summary>
    /// The id
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The name
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The name it is sorted by
    /// </summary>
    public string? SortName { get; init; }

    /// <summary>
    /// The id of its image
    /// </summary>
    public string? CoverArt { get; init; }

    /// <summary>
    /// Its albums, when read alone
    /// </summary>
    public IReadOnlyList<SubsonicAlbum>? Album { get; init; }
}

/// <summary>
/// An album
/// </summary>
internal sealed record SubsonicAlbum
{
    /// <summary>
    /// The id
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The title
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The title it is sorted by
    /// </summary>
    public string? SortName { get; init; }

    /// <summary>
    /// The artist
    /// </summary>
    public string? Artist { get; init; }

    /// <summary>
    /// The id of the artist
    /// </summary>
    public string? ArtistId { get; init; }

    /// <summary>
    /// The id of the cover
    /// </summary>
    public string? CoverArt { get; init; }

    /// <summary>
    /// The year of release
    /// </summary>
    public int? Year { get; init; }

    /// <summary>
    /// Its songs in order, when read alone
    /// </summary>
    public IReadOnlyList<SubsonicSong>? Song { get; init; }
}

/// <summary>
/// A page of albums
/// </summary>
internal sealed record SubsonicAlbums
{
    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("album")]
    public IReadOnlyList<SubsonicAlbum>? Items { get; init; }
}

/// <summary>
/// A song
/// </summary>
internal sealed record SubsonicSong
{
    /// <summary>
    /// The id
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The title
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// The artist
    /// </summary>
    public string? Artist { get; init; }

    /// <summary>
    /// The id of the artist
    /// </summary>
    public string? ArtistId { get; init; }

    /// <summary>
    /// The artists of the album
    /// </summary>
    public IReadOnlyList<SubsonicArtist>? AlbumArtists { get; init; }

    /// <summary>
    /// The title of the album
    /// </summary>
    public string? Album { get; init; }

    /// <summary>
    /// The id of the album
    /// </summary>
    public string? AlbumId { get; init; }

    /// <summary>
    /// The id of the cover
    /// </summary>
    public string? CoverArt { get; init; }

    /// <summary>
    /// The duration in seconds
    /// </summary>
    public double? Duration { get; init; }

    /// <summary>
    /// The number on the disc
    /// </summary>
    public int? Track { get; init; }

    /// <summary>
    /// The number of the disc
    /// </summary>
    public int? DiscNumber { get; init; }

    /// <summary>
    /// The extension of the file
    /// </summary>
    public string? Suffix { get; init; }

    /// <summary>
    /// The sample rate in Hz
    /// </summary>
    public int? SamplingRate { get; init; }

    /// <summary>
    /// The bits per sample; 0 for a lossy format
    /// </summary>
    public int? BitDepth { get; init; }

    /// <summary>
    /// When the file was added
    /// </summary>
    public DateTimeOffset? Created { get; init; }

    /// <summary>
    /// When it became a favorite
    /// </summary>
    public string? Starred { get; init; }
}

/// <summary>
/// A page of songs
/// </summary>
internal sealed record SubsonicSongs
{
    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("song")]
    public IReadOnlyList<SubsonicSong>? Items { get; init; }
}

/// <summary>
/// Artists, albums and songs
/// </summary>
internal sealed record SubsonicItems
{
    /// <summary>
    /// The artists
    /// </summary>
    public IReadOnlyList<SubsonicArtist>? Artist { get; init; }

    /// <summary>
    /// The albums
    /// </summary>
    public IReadOnlyList<SubsonicAlbum>? Album { get; init; }

    /// <summary>
    /// The songs
    /// </summary>
    public IReadOnlyList<SubsonicSong>? Song { get; init; }
}

/// <summary>
/// The genres
/// </summary>
internal sealed record SubsonicGenres
{
    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("genre")]
    public IReadOnlyList<SubsonicGenre>? Items { get; init; }
}

/// <summary>
/// A genre
/// </summary>
internal sealed record SubsonicGenre
{
    /// <summary>
    /// The name
    /// </summary>
    public string? Value { get; init; }

    /// <summary>
    /// The songs of the genre
    /// </summary>
    public int? SongCount { get; init; }
}

/// <summary>
/// The playlists
/// </summary>
internal sealed record SubsonicPlaylists
{
    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("playlist")]
    public IReadOnlyList<SubsonicPlaylist>? Items { get; init; }
}

/// <summary>
/// A playlist
/// </summary>
internal sealed record SubsonicPlaylist
{
    /// <summary>
    /// The id
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The name
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The number of its songs
    /// </summary>
    public int? SongCount { get; init; }

    /// <summary>
    /// The id of its image
    /// </summary>
    public string? CoverArt { get; init; }

    /// <summary>
    /// When it changed
    /// </summary>
    public string? Changed { get; init; }

    /// <summary>
    /// Whether the user cannot change it
    /// </summary>
    public bool? Readonly { get; init; }

    /// <summary>
    /// Its songs in order, when read alone
    /// </summary>
    public IReadOnlyList<SubsonicSong>? Entry { get; init; }
}

/// <summary>
/// The internet stations
/// </summary>
internal sealed record SubsonicStations
{
    /// <summary>
    /// The items
    /// </summary>
    [JsonPropertyName("internetRadioStation")]
    public IReadOnlyList<SubsonicStation>? Items { get; init; }
}

/// <summary>
/// An internet station
/// </summary>
internal sealed record SubsonicStation
{
    /// <summary>
    /// The id
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The name
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The address of its audio
    /// </summary>
    public string? StreamUrl { get; init; }

    /// <summary>
    /// The id of its image
    /// </summary>
    public string? CoverArt { get; init; }
}

/// <summary>
/// How the answers are read
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SubsonicAnswer))]
internal sealed partial class SubsonicJsonContext : JsonSerializerContext;
