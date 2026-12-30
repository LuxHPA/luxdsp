// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// An answer of the server
/// </summary>
/// <param name="MediaContainer">Its content</param>
internal sealed record PlexAnswer([property: JsonRequired] PlexContainer MediaContainer);

/// <summary>
/// The content of an answer of the server, of which each request fills its part
/// </summary>
/// <param name="Size">The items of the answer</param>
/// <param name="TotalSize">The items of the list the answer is a page of</param>
/// <param name="MachineIdentifier">The id of the server</param>
/// <param name="Version">The version of the server</param>
/// <param name="Metadata">The items</param>
/// <param name="Directory">The libraries, the genres or the letters</param>
internal sealed record PlexContainer(
    int Size,
    int? TotalSize,
    string? MachineIdentifier,
    string? Version,
    IReadOnlyList<PlexItem>? Metadata,
    IReadOnlyList<PlexDirectory>? Directory);

/// <summary>
/// A library, a genre or a letter
/// </summary>
/// <param name="Key">The id</param>
/// <param name="Title">The name</param>
/// <param name="Type">The kind of a library, <c>artist</c> for music</param>
/// <param name="Size">The items under a letter</param>
/// <param name="ContentChangedAt">A number the server raises when items enter or leave a library</param>
internal sealed record PlexDirectory(string Key, string Title, string? Type, int Size, long ContentChangedAt);

/// <summary>
/// An artist, an album, a track or a playlist: the parent of a track is its album, and the grandparent the artist of
/// the album
/// </summary>
/// <param name="RatingKey">The id</param>
/// <param name="Title">The name</param>
/// <param name="ParentRatingKey">The id of the parent</param>
/// <param name="ParentTitle">The name of the parent</param>
/// <param name="GrandparentRatingKey">The id of the grandparent</param>
/// <param name="GrandparentTitle">The name of the grandparent</param>
/// <param name="OriginalTitle">The artist of a track, when it is not the one of the album</param>
/// <param name="Index">The number of a track</param>
/// <param name="ParentIndex">The disc of a track</param>
/// <param name="Year">The year of an album</param>
/// <param name="Duration">The duration in milliseconds</param>
/// <param name="AddedAt">When the item was added, in seconds since 1970</param>
/// <param name="UserRating">The rating of the user, from 0 to 10</param>
/// <param name="Thumb">The path of the image</param>
/// <param name="ParentThumb">The path of the image of the parent</param>
/// <param name="GrandparentThumb">The path of the image of the grandparent</param>
/// <param name="Composite">The path of the image of a playlist</param>
/// <param name="LeafCount">The tracks of a playlist</param>
/// <param name="Smart">Whether the server fills a playlist from a search</param>
/// <param name="PlaylistItemId">The id of a track in its playlist</param>
/// <param name="LibrarySectionId">The id of the library</param>
/// <param name="Media">The versions of a track</param>
internal sealed record PlexItem(
    string RatingKey,
    string? Title,
    string? ParentRatingKey,
    string? ParentTitle,
    string? GrandparentRatingKey,
    string? GrandparentTitle,
    string? OriginalTitle,
    int? Index,
    int? ParentIndex,
    int? Year,
    long? Duration,
    long? AddedAt,
    double? UserRating,
    string? Thumb,
    string? ParentThumb,
    string? GrandparentThumb,
    string? Composite,
    int? LeafCount,
    bool Smart,
    long PlaylistItemId,
    int LibrarySectionId,
    IReadOnlyList<PlexMedia>? Media)
{
    #region Properties

    /// <summary>
    /// Whether the heart of the item is on, which is its full rating
    /// </summary>
    [JsonIgnore]
    public bool IsFavorite => this.UserRating == PlexLibrary.FavoriteRating;

    /// <summary>
    /// The file of a track
    /// </summary>
    [JsonIgnore]
    public PlexPart? File => this.Media?.FirstOrDefault()?.Part?.FirstOrDefault();

    #endregion
}

/// <summary>
/// A version of a track
/// </summary>
/// <param name="Part">Its files</param>
internal sealed record PlexMedia(IReadOnlyList<PlexPart>? Part);

/// <summary>
/// A file
/// </summary>
/// <param name="Key">The path the server gives it at</param>
/// <param name="File">Its path on the server, for the owner of the server</param>
/// <param name="Stream">Its streams, when the track is asked by its id</param>
internal sealed record PlexPart(string Key, string? File, IReadOnlyList<PlexStream>? Stream)
{
    #region Properties

    /// <summary>
    /// A path with the extension of the file, which the server keeps in <see cref="Key"/> too
    /// </summary>
    [JsonIgnore]
    public string Path => this.File ?? this.Key;

    #endregion
}

/// <summary>
/// A stream of a file
/// </summary>
/// <param name="StreamType">The kind, <see cref="Audio"/> for sound</param>
/// <param name="Codec">The codec, as FFmpeg names it</param>
/// <param name="SamplingRate">The sample rate in Hz</param>
/// <param name="BitDepth">The bits of a sample</param>
internal sealed record PlexStream(int StreamType, string? Codec, int? SamplingRate, int? BitDepth)
{
    #region Constants

    /// <summary>
    /// The <see cref="StreamType"/> of sound
    /// </summary>
    public const int Audio = 2;

    #endregion
}

/// <summary>
/// A PIN of <c>plex.tv</c>
/// </summary>
/// <param name="Id">The id the PIN is asked by</param>
/// <param name="Code">The code the user types</param>
/// <param name="AuthToken">The token of the account, once the user approved</param>
internal sealed record PlexTvPin(long Id, string Code, string? AuthToken);

/// <summary>
/// A device of an account
/// </summary>
/// <param name="Name">The name</param>
/// <param name="ClientIdentifier">The id</param>
/// <param name="Provides">What it is, separated by commas, with <c>server</c> for one with a library</param>
/// <param name="Owned">Whether it is of the account, and not shared with it</param>
/// <param name="AccessToken">The token of the account for it</param>
/// <param name="HttpsRequired">Whether it refuses the connections without a certificate</param>
/// <param name="Connections">Its addresses</param>
internal sealed record PlexTvDevice(
    string Name,
    string ClientIdentifier,
    string? Provides,
    bool Owned,
    string? AccessToken,
    bool HttpsRequired,
    IReadOnlyList<PlexTvConnection>? Connections);

/// <summary>
/// An address of a device
/// </summary>
/// <param name="Uri">The address, whose name has a certificate of Plex</param>
/// <param name="Address">The number or the name of the machine</param>
/// <param name="Port">The port</param>
/// <param name="Local">Whether it is in the network of the device</param>
/// <param name="Relay">Whether it goes through the servers of Plex</param>
internal sealed record PlexTvConnection(string Uri, string Address, int Port, bool Local, bool Relay);

/// <summary>
/// The JSON of the server and of <c>plex.tv</c>
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PlexAnswer))]
[JsonSerializable(typeof(PlexTvPin))]
[JsonSerializable(typeof(IReadOnlyList<PlexTvDevice>))]
internal sealed partial class PlexJsonContext : JsonSerializerContext;
