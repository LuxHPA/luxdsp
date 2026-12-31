// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// A sorted list put together from those of more music libraries, for a server that sorts each of them alone. A page
/// far in the list is found without reading those before it.
/// </summary>
/// <typeparam name="T">The items</typeparam>
/// <param name="Key">What tells the list from the others in a <see cref="LibraryMemory"/></param>
/// <param name="Lasting">Whether the list changes only with the library</param>
/// <param name="Libraries">The ids of the music libraries</param>
/// <param name="Read">
/// Reads a page of the list of a library from an index, with at most a number of items; none for the total alone
/// </param>
/// <param name="MaxOrdered">The items <paramref name="Order"/> takes at most</param>
/// <param name="Order">The order of the list, for some of its items</param>
public sealed record MergedList<T>(
    string Key,
    bool Lasting,
    IReadOnlyList<string> Libraries,
    Func<string, int, int, CancellationToken, Task<Page<T>>> Read,
    int MaxOrdered,
    Func<IReadOnlyList<T>, CancellationToken, Task<IComparer<T>>> Order) where T : class
{
    #region Constants

    /// <summary>
    /// The items before a page that are read and put together rather than counted
    /// </summary>
    private const int MaxSkipped = 100;

    #endregion

    #region Public methods

    /// <summary>
    /// A page of the list
    /// </summary>
    /// <param name="memory">Keeps the totals of a lasting list and where its pages begin</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned; none for the total alone</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public async Task<Page<T>> ReadAsync(
        LibraryMemory memory, int offset, int count, CancellationToken cancellationToken)
    {
        if (this.Libraries.Count == 1)
            return await this.Read(this.Libraries[0], offset, count, cancellationToken);

        IReadOnlyList<int> totals = await KeptAsync("totals", () => LibraryLists.EachAsync(
            this.Libraries,
            async (library, token) => (await this.Read(library, 0, 0, token)).Total,
            cancellationToken));
        int total = totals.Sum();
        if (count == 0 || offset >= total)
            return new Page<T>(offset, total, []);

        // The items of each library before the page; the page before this one left them when it was read
        int[] before = await KeptAsync($"{offset}", () => this.CutAsync(totals, offset, cancellationToken));
        int skipped = offset - before.Sum();
        IReadOnlyList<Page<T>> pages = await LibraryLists.EachAsync(
            [.. Enumerable.Range(0, this.Libraries.Count)],
            (index, token) => this.Read(this.Libraries[index], before[index], skipped + count, token),
            cancellationToken);
        int merged = Math.Min(skipped + count, total - before.Sum());
        if (pages.Sum(page => page.Items.Count) < merged)
            throw Changed();

        // Each library keeps its own order, so that the next page starts where this one ends
        List<T> items = new List<T>(merged);
        int[] taken = new int[this.Libraries.Count];
        int share = this.MaxOrdered / this.Libraries.Count;
        while (items.Count < merged)
        {
            // The next items of each library, put together until those of a library that has more of them end
            int[] ends = [.. pages.Zip(taken, (page, start) => start + Math.Min(share, page.Items.Count - start))];
            IComparer<T> order = await this.Order(
                [.. pages.SelectMany((page, index) => page.Items.Take(taken[index]..ends[index]))], cancellationToken);
            int next;
            do
            {
                next = Enumerable.Range(0, this.Libraries.Count)
                    .Where(index => taken[index] < ends[index])
                    .MinBy(index => pages[index].Items[taken[index]], order);
                items.Add(pages[next].Items[taken[next]++]);
            }
            while (items.Count < merged && (taken[next] < ends[next] || ends[next] == pages[next].Items.Count));
        }
        int[] after = [.. before.Zip(taken, (read, more) => read + more)];
        await KeptAsync($"{offset + count}", () => Task.FromResult(after));
        return new Page<T>(offset, total, [.. items.Skip(skipped)]);

        // The memory keeps them for a lasting list
        Task<TKept> KeptAsync<TKept>(string part, Func<Task<TKept>> read) where TKept : notnull =>
            this.Lasting ? memory.GetAsync($"merged:{this.Key}:{part}", read) : read();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Finds how many of the items before a page each library has, without reading them. Of the items left to place,
    /// each library gives its share, and the share that ends first in the order comes whole before the page: at every
    /// turn only the last item of each share is read.
    /// </summary>
    /// <param name="totals">The items of each library</param>
    /// <param name="offset">The items before the page</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>
    /// The items of each library, up to <see cref="MaxSkipped"/> less than <paramref name="offset"/> all together
    /// </returns>
    private async Task<int[]> CutAsync(IReadOnlyList<int> totals, int offset, CancellationToken cancellationToken)
    {
        int[] before = new int[this.Libraries.Count];
        while (offset - before.Sum() is int left && left > MaxSkipped)
        {
            int[] open = [.. Enumerable.Range(0, this.Libraries.Count).Where(index => before[index] < totals[index])];
            int share = left / open.Length;
            IReadOnlyList<(int Library, int End, T Last)> ends = await LibraryLists.EachAsync(
                open,
                async (index, token) =>
                {
                    int end = Math.Min(before[index] + share, totals[index]);
                    Page<T> last = await this.Read(this.Libraries[index], end - 1, 1, token);
                    return (index, end, last.Items.FirstOrDefault() ?? throw Changed());
                },
                cancellationToken);
            IComparer<T> order = await this.Order([.. ends.Select(end => end.Last)], cancellationToken);
            (int library, int first, _) = ends.MinBy(end => end.Last, order);
            before[library] = first;
        }
        return before;
    }

    /// <summary>
    /// The failure of a list that lost items between two requests
    /// </summary>
    /// <returns>The failure</returns>
    private static ControlException Changed() =>
        new ControlException(ControlErrorKind.Failed, "the library changed while it was read");

    #endregion
}
