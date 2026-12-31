// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// A page of a list
/// </summary>
/// <param name="Items">The items</param>
/// <param name="TotalRecordCount">The items of the whole list</param>
internal sealed record JellyfinPage(IReadOnlyList<JellyfinItem> Items, int TotalRecordCount);

/// <summary>
/// An item of the library: an artist, an album, a track, a genre, a playlist or a library
/// </summary>
internal sealed record JellyfinItem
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
    /// The name the server sorts the item by, in lower case Latin letters
    /// </summary>
    public string? SortName { get; init; }

    /// <summary>
    /// The kind of a library: <c>music</c>, <c>movies</c> and others
    /// </summary>
    public string? CollectionType { get; init; }

    /// <summary>
    /// The title of the album of a track
    /// </summary>
    public string? Album { get; init; }

    /// <summary>
    /// The id of the album of a track
    /// </summary>
    public string? AlbumId { get; init; }

    /// <summary>
    /// The version of the image of the album of a track
    /// </summary>
    public string? AlbumPrimaryImageTag { get; init; }

    /// <summary>
    /// The artists of an album, or of the album of a track
    /// </summary>
    public IReadOnlyList<JellyfinName>? AlbumArtists { get; init; }

    /// <summary>
    /// The artists of a track
    /// </summary>
    public IReadOnlyList<JellyfinName>? ArtistItems { get; init; }

    /// <summary>
    /// The genres
    /// </summary>
    public IReadOnlyList<JellyfinName>? GenreItems { get; init; }

    /// <summary>
    /// The year of release
    /// </summary>
    public int? ProductionYear { get; init; }

    /// <summary>
    /// The duration in ticks of 100 ns
    /// </summary>
    public long? RunTimeTicks { get; init; }

    /// <summary>
    /// The number of a track
    /// </summary>
    public int? IndexNumber { get; init; }

    /// <summary>
    /// The disc of a track
    /// </summary>
    public int? ParentIndexNumber { get; init; }

    /// <summary>
    /// The tracks of a playlist
    /// </summary>
    public int? ChildCount { get; init; }

    /// <summary>
    /// When the item was added to the library
    /// </summary>
    public DateTimeOffset? DateCreated { get; init; }

    /// <summary>
    /// The path of the file on the server
    /// </summary>
    public string? Path { get; init; }

    /// <summary>
    /// The versions of the images, by their type
    /// </summary>
    public IReadOnlyDictionary<string, string>? ImageTags { get; init; }

    /// <summary>
    /// The streams of the file
    /// </summary>
    public IReadOnlyList<JellyfinStream>? MediaStreams { get; init; }

    /// <summary>
    /// What the user did with the item
    /// </summary>
    public JellyfinUserData? UserData { get; init; }
}

/// <summary>
/// An item another one names
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Name">The name</param>
internal sealed record JellyfinName(string Id, string? Name);

/// <summary>
/// A stream of a file
/// </summary>
/// <param name="Type">The type: <c>Audio</c>, or <c>EmbeddedImage</c> for the image in a file</param>
/// <param name="Codec">The codec, as FFmpeg names it</param>
/// <param name="SampleRate">The sample rate in Hz; of DSD, in bytes per second and channel</param>
/// <param name="BitDepth">The bits per sample; absent for a lossy codec, 8 for DSD</param>
internal sealed record JellyfinStream(string Type, string? Codec, int? SampleRate, int? BitDepth);

/// <summary>
/// What a user did with an item
/// </summary>
/// <param name="ItemId">The id of the item</param>
/// <param name="IsFavorite">Whether the item is among the favorites</param>
/// <param name="PlayCount">The number of plays</param>
/// <param name="LastPlayedDate">The last play</param>
internal sealed record JellyfinUserData(
    string? ItemId, bool IsFavorite, int PlayCount, DateTimeOffset? LastPlayedDate);

/// <summary>
/// What a server tells before a login
/// </summary>
/// <param name="ProductName">The name of the program</param>
/// <param name="Version">Its version</param>
internal sealed record JellyfinSystem(string? ProductName, string? Version);

/// <summary>
/// The body of a login with a password
/// </summary>
/// <param name="Username">The user</param>
/// <param name="Pw">The password</param>
internal sealed record JellyfinPassword(string Username, string Pw);

/// <summary>
/// The body of a login with an approved Quick Connect
/// </summary>
/// <param name="Secret">The secret of the request</param>
internal sealed record JellyfinSecret(string Secret);

/// <summary>
/// The answer to a login
/// </summary>
/// <param name="User">The user</param>
/// <param name="AccessToken">The token</param>
internal sealed record JellyfinAuthentication(JellyfinName User, string AccessToken);

/// <summary>
/// The state of a Quick Connect
/// </summary>
/// <param name="Secret">The secret, which only who started it knows</param>
/// <param name="Code">The code the user approves</param>
/// <param name="Authenticated">Whether the user approved it</param>
internal sealed record JellyfinQuickConnect(string Secret, string Code, bool Authenticated);

/// <summary>
/// The answer of a server that is searched on the network
/// </summary>
/// <param name="Id">The id of the server</param>
/// <param name="Name">Its name</param>
/// <param name="Address">The address it gives itself</param>
internal sealed record JellyfinAnnouncement(string? Id, string? Name, string? Address);

/// <summary>
/// The body of a new playlist
/// </summary>
/// <param name="Name">The name</param>
/// <param name="Ids">The ids of the tracks</param>
/// <param name="MediaType">What the playlist holds</param>
/// <param name="IsPublic">Whether the other users of the server see it</param>
internal sealed record JellyfinNewPlaylist(string Name, IReadOnlyList<string> Ids, string MediaType, bool IsPublic);

/// <summary>
/// The body that renames a playlist
/// </summary>
/// <param name="Name">The name</param>
internal sealed record JellyfinPlaylistName(string Name);

/// <summary>
/// What a user can do with a playlist
/// </summary>
/// <param name="CanEdit">Whether the user can change it</param>
internal sealed record JellyfinPermission(bool CanEdit);

/// <summary>
/// The body of a report of what a player hears
/// </summary>
/// <param name="ItemId">The id of the track</param>
/// <param name="PositionTicks">
/// The position in ticks of 100 ns. A stop without it counts as another play.
/// </param>
/// <param name="IsPaused">Whether the player is paused</param>
/// <param name="CanSeek">Whether the player seeks</param>
/// <param name="PlayMethod">How the file reaches the player: <c>DirectPlay</c> is as it is on the server</param>
internal sealed record JellyfinPlayback(
    string ItemId, long PositionTicks, bool IsPaused, bool CanSeek, string PlayMethod);

/// <summary>
/// A message of the web socket
/// </summary>
/// <param name="MessageType">What it tells</param>
/// <param name="Data">Its content, which depends on the type</param>
internal sealed record JellyfinMessage(string MessageType, JsonElement? Data = null);

/// <summary>
/// The content of <c>UserDataChanged</c>
/// </summary>
/// <param name="UserDataList">What the user did with each item, as it is now</param>
internal sealed record JellyfinUserDataChange(IReadOnlyList<JellyfinUserData>? UserDataList);

/// <summary>
/// The JSON of the server
/// </summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JellyfinPage))]
[JsonSerializable(typeof(JellyfinSystem))]
[JsonSerializable(typeof(JellyfinPassword))]
[JsonSerializable(typeof(JellyfinSecret))]
[JsonSerializable(typeof(JellyfinAuthentication))]
[JsonSerializable(typeof(JellyfinQuickConnect))]
[JsonSerializable(typeof(JellyfinAnnouncement))]
[JsonSerializable(typeof(JellyfinNewPlaylist))]
[JsonSerializable(typeof(JellyfinPlaylistName))]
[JsonSerializable(typeof(JellyfinPermission))]
[JsonSerializable(typeof(JellyfinPlayback))]
[JsonSerializable(typeof(JellyfinMessage))]
[JsonSerializable(typeof(JellyfinUserDataChange))]
internal sealed partial class JellyfinJsonContext : JsonSerializerContext;
