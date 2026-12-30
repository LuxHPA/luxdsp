// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// An order of a list, for the server that sorts it and for LuxDSP that puts together the lists of more libraries. The
/// server gives the items equal in every key in an order that changes with the size of the page, so that an item would
/// be on two pages and another one on none: the last keys tell apart the items with the same name.
/// </summary>
/// <param name="Keys">The keys, from the first</param>
internal sealed record JellyfinOrder(params IReadOnlyList<JellyfinSortKey> Keys) : IComparer<JellyfinItem>
{
    #region Static fields

    /// <summary>
    /// The names by the sort name, whose initials are the letters of a list
    /// </summary>
    public static readonly JellyfinOrder Name = new JellyfinOrder(JellyfinSortKey.SortName);

    /// <summary>
    /// The names last added first
    /// </summary>
    public static readonly JellyfinOrder NameAdded = new JellyfinOrder(JellyfinSortKey.Added, JellyfinSortKey.SortName);

    /// <summary>
    /// The albums by title
    /// </summary>
    public static readonly JellyfinOrder Album = new JellyfinOrder(
        JellyfinSortKey.FirstSortName, JellyfinSortKey.AlbumArtist, JellyfinSortKey.Added);

    /// <summary>
    /// The albums by artist, then by title
    /// </summary>
    public static readonly JellyfinOrder AlbumArtist = new JellyfinOrder(
        JellyfinSortKey.AlbumArtist, JellyfinSortKey.SortName, JellyfinSortKey.Added);

    /// <summary>
    /// The albums by year, then by title
    /// </summary>
    public static readonly JellyfinOrder AlbumYear = new JellyfinOrder(
        JellyfinSortKey.Year, JellyfinSortKey.SortName, JellyfinSortKey.AlbumArtist, JellyfinSortKey.Added);

    /// <summary>
    /// The albums last added first
    /// </summary>
    public static readonly JellyfinOrder AlbumAdded = new JellyfinOrder(
        JellyfinSortKey.Added, JellyfinSortKey.SortName, JellyfinSortKey.AlbumArtist);

    /// <summary>
    /// The tracks by title. Their sort name begins with their number.
    /// </summary>
    public static readonly JellyfinOrder Track = OfTracks();

    /// <summary>
    /// The tracks by artist, then by title
    /// </summary>
    public static readonly JellyfinOrder TrackArtist = OfTracks(
        new JellyfinSortKey("Artist", item => JellyfinSortKey.FirstOf(item.ArtistItems)));

    /// <summary>
    /// The tracks by year, then by title
    /// </summary>
    public static readonly JellyfinOrder TrackYear = OfTracks(JellyfinSortKey.Year);

    /// <summary>
    /// The tracks last added first
    /// </summary>
    public static readonly JellyfinOrder TrackAdded = OfTracks(JellyfinSortKey.Added);

    /// <summary>
    /// The tracks most played first
    /// </summary>
    public static readonly JellyfinOrder MostPlayed = OfTracks(
        new JellyfinSortKey("PlayCount", item => item.UserData?.PlayCount, true));

    /// <summary>
    /// The tracks last played first
    /// </summary>
    public static readonly JellyfinOrder Played = OfTracks(
        new JellyfinSortKey("DatePlayed", item => item.UserData?.LastPlayedDate, true));

    /// <summary>
    /// The tracks of an album
    /// </summary>
    public static readonly JellyfinOrder Disc = new JellyfinOrder(
        JellyfinSortKey.Disc, JellyfinSortKey.Number, JellyfinSortKey.SortName);

    /// <summary>
    /// The tracks by album, in its order. Two albums can have the same title.
    /// </summary>
    public static readonly JellyfinOrder TrackAlbum = new JellyfinOrder(
        [JellyfinSortKey.Album, JellyfinSortKey.AlbumArtist, .. Disc.Keys]);

    /// <summary>
    /// The tracks of an artist, by the year of the album and in its order
    /// </summary>
    public static readonly JellyfinOrder TrackAlbumYear = new JellyfinOrder([JellyfinSortKey.Year, .. TrackAlbum.Keys]);

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public int Compare(JellyfinItem? left, JellyfinItem? right)
    {
        foreach (JellyfinSortKey key in this.Keys)
        {
            object? first = key.Of(left!);
            object? second = key.Of(right!);
            int order = first is string text && second is string other
                ? string.CompareOrdinal(text, other)
                : Comparer<object>.Default.Compare(first, second);
            if (order != 0)
                return key.Descending ? -order : order;
        }
        return 0;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// An order of tracks, which are by title and then by their place on the album after <paramref name="keys"/>
    /// </summary>
    /// <param name="keys">The first keys</param>
    /// <returns>The order</returns>
    private static JellyfinOrder OfTracks(params IEnumerable<JellyfinSortKey> keys) => new JellyfinOrder(
    [
        .. keys,
        new JellyfinSortKey("Name", item => JellyfinSortKey.Clean(item.Name)),
        JellyfinSortKey.Album,
        JellyfinSortKey.Disc,
        JellyfinSortKey.Number,
        JellyfinSortKey.Added,
    ]);

    #endregion

    #region Properties

    /// <summary>
    /// The parameter <c>sortBy</c>
    /// </summary>
    public string By => string.Join(',', this.Keys.Select(key => key.Name));

    /// <summary>
    /// The parameter <c>sortOrder</c>, one direction for each key
    /// </summary>
    public string Directions =>
        string.Join(',', this.Keys.Select(key => key.Descending ? "Descending" : "Ascending"));

    #endregion
}

/// <summary>
/// A key the server sorts by
/// </summary>
/// <param name="Name">The name of the key on the server</param>
/// <param name="Of">The value of the key of an item; an item without it comes before the others</param>
/// <param name="Descending">Whether the greatest comes first</param>
internal sealed record JellyfinSortKey(string Name, Func<JellyfinItem, object?> Of, bool Descending = false)
{
    #region Static fields

    /// <inheritdoc cref="JellyfinItem.SortName"/>
    public static readonly JellyfinSortKey SortName = new JellyfinSortKey("SortName", item => item.SortName);

    /// <inheritdoc cref="JellyfinItem.ProductionYear"/>
    public static readonly JellyfinSortKey Year = new JellyfinSortKey("ProductionYear", item => item.ProductionYear);

    /// <inheritdoc cref="JellyfinItem.DateCreated"/>
    public static readonly JellyfinSortKey Added = new JellyfinSortKey("DateCreated", item => item.DateCreated, true);

    /// <inheritdoc cref="JellyfinItem.Album"/>
    public static readonly JellyfinSortKey Album = new JellyfinSortKey("Album", item => item.Album);

    /// <inheritdoc cref="JellyfinItem.ParentIndexNumber"/>
    public static readonly JellyfinSortKey Disc = new JellyfinSortKey(
        "ParentIndexNumber", item => item.ParentIndexNumber);

    /// <inheritdoc cref="JellyfinItem.IndexNumber"/>
    public static readonly JellyfinSortKey Number = new JellyfinSortKey("IndexNumber", item => item.IndexNumber);

    /// <summary>
    /// The sort name as the first key, after which the server compares the name by itself
    /// </summary>
    public static readonly JellyfinSortKey FirstSortName = new JellyfinSortKey(
        "SortName", item => $"{item.SortName}\0{item.Name}");

    /// <inheritdoc cref="JellyfinItem.AlbumArtists"/>
    public static readonly JellyfinSortKey AlbumArtist = new JellyfinSortKey(
        "AlbumArtist", item => FirstOf(item.AlbumArtists));

    #endregion

    #region Public methods

    /// <summary>
    /// The artist an item with more of them is sorted by: the first in alphabetical order
    /// </summary>
    /// <param name="artists">The artists</param>
    /// <returns>The name to compare; <see langword="null"/> without artists</returns>
    public static string? FirstOf(IReadOnlyList<JellyfinName>? artists) =>
        artists?.Select(artist => Clean(artist.Name)).Min(StringComparer.Ordinal);

    /// <summary>
    /// A name as the server compares it: without accents, in lower case, with one space for what is neither a letter
    /// nor a digit
    /// </summary>
    /// <param name="name">The name</param>
    /// <returns>The name to compare</returns>
    public static string? Clean(string? name)
    {
        if (name is null)
            return null;

        StringBuilder clean = new StringBuilder(name.Length);
        foreach (char letter in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(letter))
                clean.Append(char.ToLowerInvariant(letter));
            else if (char.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark
                && clean.Length > 0 && clean[^1] != ' ')
                clean.Append(' ');
        }
        return clean.ToString().TrimEnd();
    }

    #endregion
}
