// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// What the libraries do on the lists they read whole
/// </summary>
public static class LibraryLists
{
    #region Constants

    /// <summary>
    /// The requests for the parts of one answer at the same time at most
    /// </summary>
    private const int MaxReads = 4;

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
    /// The items whose name holds a text
    /// </summary>
    /// <typeparam name="T">The items</typeparam>
    /// <param name="items">The items</param>
    /// <param name="name">The name of an item</param>
    /// <param name="filter">The text; <see langword="null"/> for all the items</param>
    /// <returns>The items</returns>
    public static IReadOnlyList<T> Holding<T>(IReadOnlyList<T> items, Func<T, string?> name, string? filter) =>
        filter is null
            ? items
            : [.. items.Where(item => name(item)?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)];

    /// <summary>
    /// Where each initial letter starts in a list of names
    /// </summary>
    /// <param name="names">The names the list is sorted by</param>
    /// <returns>The letters</returns>
    public static IReadOnlyList<IndexLetter> LettersOf(IEnumerable<string?> names) =>
        IndexLetter.FromCounts(names.Select(name => new KeyValuePair<string, int>(name ?? "", 1)));

    #endregion
}
