// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace LuxDsp.Control;

/// <summary>
/// What the libraries of the music servers do alike on their lists and playlists
/// </summary>
public static class LibraryLists
{
    #region Constants

    /// <summary>
    /// The requests for the parts of one answer at the same time at most
    /// </summary>
    private const int MaxReads = 4;

    /// <summary>
    /// The items of a request that reads a whole list
    /// </summary>
    private const int WholePage = 1000;

    /// <summary>
    /// The most tracks of a radio
    /// </summary>
    public const int MaxRadio = 200;

    /// <summary>
    /// The most albums similar to another one
    /// </summary>
    public const int MaxSimilar = 50;

    #endregion

    #region Public methods

    /// <summary>
    /// Reads something of each item, a few at a time
    /// </summary>
    /// <typeparam name="T">The items</typeparam>
    /// <typeparam name="TResult">What is read</typeparam>
    /// <param name="items">The items</param>
    /// <param name="read">Reads an item</param>
    /// <param name="cancellationToken">Stops the readings</param>
    /// <returns>What was read, in the order of the items</returns>
    public static async Task<IReadOnlyList<TResult>> EachAsync<T, TResult>(
        IReadOnlyList<T> items, Func<T, CancellationToken, Task<TResult>> read, CancellationToken cancellationToken)
    {
        TResult[] results = new TResult[items.Count];
        ParallelOptions options = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxReads,
            CancellationToken = cancellationToken,
        };
        await Parallel.ForAsync(
            0, items.Count, options, async (index, token) => results[index] = await read(items[index], token));
        return results;
    }

    /// <summary>
    /// Reads a list to its end
    /// </summary>
    /// <typeparam name="T">The items</typeparam>
    /// <param name="read">Reads the page that begins at an index, with at most a number of items</param>
    /// <returns>The items</returns>
    public static async Task<IReadOnlyList<T>> AllAsync<T>(Func<int, int, Task<Page<T>>> read)
    {
        List<T> items = new List<T>();
        Page<T> page;
        do
        {
            page = await read(items.Count, WholePage);
            items.AddRange(page.Items);
        }
        while (page.Items.Count > 0 && items.Count < page.Total);
        return items;
    }

    /// <summary>
    /// Picks items at random from more music libraries
    /// </summary>
    /// <typeparam name="TLibrary">The libraries</typeparam>
    /// <typeparam name="T">The items</typeparam>
    /// <param name="libraries">The ids of the music libraries</param>
    /// <param name="read">Reads items of a library that the music server picks at random</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the readings</param>
    /// <returns>The items</returns>
    public static async Task<IReadOnlyList<T>> PickAsync<TLibrary, T>(
        IReadOnlyList<TLibrary> libraries,
        Func<TLibrary, CancellationToken, Task<Page<T>>> read,
        int count,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<Page<T>> pages = await EachAsync(libraries, read, cancellationToken);
        T[] picked = [.. pages.SelectMany(page => page.Items)];
        Random.Shared.Shuffle(picked);
        return [.. picked.Take(count)];
    }

    /// <summary>
    /// The items whose name holds a text, whatever the case and the accents of either
    /// </summary>
    /// <typeparam name="T">The items</typeparam>
    /// <param name="items">The items</param>
    /// <param name="name">The name of an item</param>
    /// <param name="filter">The text; <see langword="null"/> for all the items</param>
    /// <returns>The items</returns>
    public static IReadOnlyList<T> Holding<T>(IReadOnlyList<T> items, Func<T, string?> name, string? filter)
    {
        if (filter is null)
            return items;

        string text = WithoutAccents(filter);
        return
        [
            .. items.Where(item => name(item) is string known
                && WithoutAccents(known).Contains(text, StringComparison.OrdinalIgnoreCase)),
        ];
    }

    /// <summary>
    /// A text with its letters without accents, by the culture data of the system
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>The text, decomposed</returns>
    public static string WithoutAccents(string text) => string.Concat(
        text.Normalize(NormalizationForm.FormD)
            .Where(letter => char.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark));

    /// <summary>
    /// Where each initial letter starts in a list of names
    /// </summary>
    /// <param name="names">The names the list is sorted by</param>
    /// <returns>The letters</returns>
    public static IReadOnlyList<IndexLetter> LettersOf(IEnumerable<string?> names) =>
        IndexLetter.FromCounts(names.Select(name => new KeyValuePair<string, int>(name ?? "", 1)));

    /// <summary>
    /// The number of discs of an album
    /// </summary>
    /// <param name="discs">The disc of each track, if known</param>
    /// <returns>The number; <see langword="null"/> when no track tells its disc</returns>
    public static int? DiscsOf(IEnumerable<int?> discs) =>
        discs.OfType<int>().Distinct().Count() is int count and > 0 ? count : null;

    /// <summary>
    /// The tracks of an item that has some
    /// </summary>
    /// <typeparam name="T">The tracks</typeparam>
    /// <param name="item">The reference of the item</param>
    /// <param name="tracks">Its tracks</param>
    /// <returns>The tracks</returns>
    /// <exception cref="ControlException">There are none: <see cref="ControlErrorKind.NotFound"/></exception>
    public static IReadOnlyList<T> NotEmpty<T>(LibraryRef item, IReadOnlyList<T> tracks) =>
        tracks.Count > 0 ? tracks : throw new ControlException(
            ControlErrorKind.NotFound, $"{item.Term} has no tracks");

    /// <summary>
    /// Refuses the name of another playlist: a music server makes a second one with the name, or loses the first
    /// </summary>
    /// <param name="library">The library with the playlists</param>
    /// <param name="name">The name</param>
    /// <param name="renamedRef">
    /// The reference of the playlist that takes the name; <see langword="null"/> for a new one
    /// </param>
    /// <param name="cancellationToken">Cancels the requests</param>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.PlaylistExists"/></exception>
    public static Task CheckFreeAsync(
        IMusicLibrary library, string name, string? renamedRef, CancellationToken cancellationToken) =>
        CheckFreeAsync(
            (offset, count) => library.GetPlaylistsAsync(offset, count, null, null, cancellationToken),
            playlist => (playlist.Ref, playlist.Name),
            name,
            renamedRef);

    /// <summary>
    /// Refuses the name of another playlist, among those of a list
    /// </summary>
    /// <typeparam name="T">The playlists</typeparam>
    /// <param name="read">Reads the page that begins at an index, with at most a number of playlists</param>
    /// <param name="known">The reference and the name of a playlist</param>
    /// <param name="name">The name</param>
    /// <param name="renamedRef">
    /// The reference of the playlist that takes the name; <see langword="null"/> for a new one
    /// </param>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.PlaylistExists"/></exception>
    public static async Task CheckFreeAsync<T>(
        Func<int, int, Task<Page<T>>> read,
        Func<T, (string Ref, string? Name)> known,
        string name,
        string? renamedRef)
    {
        if ((await AllAsync(read)).Select(known).Any(other => other.Name == name && other.Ref != renamedRef))
            throw PlaylistExists(name);
    }

    /// <summary>
    /// Whether a text has something to search: a music server may find everything for one without a letter or a digit
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>Whether it has</returns>
    public static bool IsSearched(string text) => text.Any(char.IsLetterOrDigit);

    /// <summary>
    /// The failure of a name another playlist has
    /// </summary>
    /// <param name="name">The name</param>
    /// <returns>The failure</returns>
    public static ControlException PlaylistExists(string name) =>
        new ControlException(ControlErrorKind.PlaylistExists, $"a playlist named {name} exists");

    /// <summary>
    /// The failure of a track past the end of a playlist
    /// </summary>
    /// <param name="index">The index of the track</param>
    /// <returns>The failure</returns>
    public static ControlException NoTrack(int index) =>
        new ControlException(ControlErrorKind.NotFound, $"the playlist has no track {index}");

    /// <summary>
    /// The failure of the artist of an album without one
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <returns>The failure</returns>
    public static ControlException NoArtist(string albumRef) =>
        new ControlException(ControlErrorKind.NotFound, $"album {albumRef} has no artist");

    /// <summary>
    /// The failure of an order the music server does not sort a list by
    /// </summary>
    /// <param name="sort">The order</param>
    /// <returns>The failure</returns>
    public static ControlException NotSorted(LibrarySort? sort) =>
        new ControlException(ControlErrorKind.NotSupported, $"the server does not sort the list by {sort}");

    /// <summary>
    /// The failure of a change of a playlist the music server does not make
    /// </summary>
    /// <param name="edit">The change</param>
    /// <returns>The failure</returns>
    public static ControlException NotEdited(PlaylistEdit edit) =>
        new ControlException(ControlErrorKind.NotSupported, $"the server does not take {edit.GetType().Name}");

    #endregion
}
