// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// A list of the server
/// </summary>
/// <param name="Path">The path of the list</param>
/// <param name="Order">The order; <see langword="null"/> for the one of the server</param>
/// <param name="Restricted">Whether the list holds only the items of the music libraries of the settings</param>
/// <param name="Parameters">What restricts the list</param>
internal sealed record JellyfinList(
    string Path, JellyfinOrder? Order, bool Restricted, params IReadOnlyList<Parameter> Parameters)
{
    #region Public methods

    /// <summary>
    /// The items of a kind of the libraries of the settings
    /// </summary>
    /// <param name="kind">The kind: <c>MusicAlbum</c> or <c>Audio</c></param>
    /// <param name="order">The order</param>
    /// <param name="parameters">What restricts the list</param>
    /// <returns>The list</returns>
    public static JellyfinList Items(string kind, JellyfinOrder order, params IEnumerable<Parameter> parameters) =>
        new JellyfinList("Items", order, true, [.. Of(kind), .. parameters]);

    /// <summary>
    /// The parameters of the items of a kind
    /// </summary>
    /// <param name="kind">The kind</param>
    /// <returns>The parameters</returns>
    public static IEnumerable<Parameter> Of(string kind) =>
        [new Parameter("includeItemTypes", kind), new Parameter("recursive", "true")];

    /// <summary>
    /// The list with a parameter more
    /// </summary>
    /// <param name="name">The name of the parameter</param>
    /// <param name="value">Its value</param>
    /// <returns>The list</returns>
    public JellyfinList With(string name, string value) =>
        this with { Parameters = [.. this.Parameters, new Parameter(name, value)] };

    #endregion

    #region Properties

    /// <summary>
    /// What the items have besides the common fields, which takes the server longer
    /// </summary>
    public string? Extra { get; init; }

    /// <summary>
    /// Whether what the user plays or adds to the favorites changes the list, which then changes without the library
    /// </summary>
    public bool IsPersonal =>
        this.Order == JellyfinOrder.MostPlayed || this.Parameters.Any(parameter => parameter.Key == "isFavorite");

    /// <summary>
    /// What tells the list from the others in a <see cref="LibraryMemory"/>
    /// </summary>
    public string Key => $"{this.Path}?{string.Join('&', this.Parameters)}&{this.Order?.By}";

    #endregion
}

/// <summary>
/// Reads the lists of the server for the music libraries of the settings. The server restricts a list to one library at
/// most: with more of them, but not all, the lists of items are put together from a page of each library, and those of
/// the artists and of the genres, which more libraries share, are read whole and kept until the library changes.
/// </summary>
internal sealed class JellyfinLists
{
    #region Constants

    /// <summary>
    /// The items a search finds in a library at most, the best first
    /// </summary>
    private const int MaxFound = 1000;

    /// <summary>
    /// The items read by id in a request, which go in its address
    /// </summary>
    private const int MaxIds = 100;

    /// <summary>
    /// The items of a request that reads a whole list
    /// </summary>
    private const int WholePage = 1000;

    /// <summary>
    /// The items before a page that are read and put together rather than counted
    /// </summary>
    private const int MaxSkipped = 100;

    #endregion

    #region Fields

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly JellyfinClient _client;

    /// <summary>
    /// Runs the requests with their failures as <see cref="ControlException"/>
    /// </summary>
    private readonly ServerCalls _calls;

    /// <summary>
    /// The ids of the music libraries of the settings; none for all
    /// </summary>
    private readonly IReadOnlyList<string> _chosen;

    /// <summary>
    /// What was read and holds until the library changes
    /// </summary>
    private readonly LibraryMemory _memory;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the lists through <paramref name="client"/>
    /// </summary>
    /// <param name="client">The interface of the server</param>
    /// <param name="calls">Runs the requests</param>
    /// <param name="chosen">The ids of the music libraries to show; none for all</param>
    /// <param name="memory">Keeps what holds until the library changes</param>
    public JellyfinLists(JellyfinClient client, ServerCalls calls, IReadOnlyList<string> chosen, LibraryMemory memory)
    {
        this._client = client;
        this._calls = calls;
        this._chosen = chosen;
        this._memory = memory;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A page of a list
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned; none for the total alone</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public async Task<Page<JellyfinItem>> ReadAsync(
        JellyfinList list, int offset, int count, CancellationToken cancellationToken)
    {
        IReadOnlyList<string?> libraries = await this.LibrariesOfAsync(list, cancellationToken);
        return libraries.Count switch
        {
            1 => await this.ReadAsync(list, libraries[0], offset, count, cancellationToken),
            _ when list.Path == "Items" =>
                await this.MergeAsync(list, libraries, offset, count, cancellationToken),
            _ => Page<JellyfinItem>.Of(await this.UniteAsync(list, libraries, cancellationToken), offset, count),
        };
    }

    /// <summary>
    /// All the items of a list
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The items</returns>
    public async Task<IReadOnlyList<JellyfinItem>> ReadAllAsync(JellyfinList list, CancellationToken cancellationToken)
    {
        List<JellyfinItem> items = new List<JellyfinItem>();
        Page<JellyfinItem> page;
        do
        {
            page = await this.ReadAsync(list, items.Count, WholePage, cancellationToken);
            items.AddRange(page.Items);
        }
        while (page.Items.Count > 0 && items.Count < page.Total);
        return items;
    }

    /// <summary>
    /// Where each initial letter starts in a list sorted by the sort name, from how many items come before each letter
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The letters</returns>
    public Task<IReadOnlyList<IndexLetter>> LettersAsync(JellyfinList list, CancellationToken cancellationToken) =>
        this._memory.GetAsync($"letters:{list.Key}", async () =>
        {
            IReadOnlyList<string?> libraries = await this.LibrariesOfAsync(list, cancellationToken);
            if (libraries.Count > 1 && list.Path != "Items")
                return LibraryLists.LettersOf(
                    (await this.UniteAsync(list, libraries, cancellationToken)).Select(item => item.SortName));

            // The items before each letter, and then all of them
            string[] letters = [.. Enumerable.Range('a', 26).Select(letter => $"{(char)letter}")];
            IReadOnlyList<int> before = await LibraryLists.EachAsync(
                [.. letters.Select(letter => list.With("nameLessThan", letter)), list],
                async (part, token) => (await this.ReadAsync(part, 0, 0, token)).Total,
                cancellationToken);
            return IndexLetter.FromCounts(
            [
                .. letters.Prepend("")
                    .Select((letter, index) => new KeyValuePair<string, int>(
                        letter, before[index] - (index > 0 ? before[index - 1] : 0)))
                    .Where(count => count.Value > 0),
            ]);
        });

    /// <summary>
    /// A page of the items a search finds, the best first. The server cuts what a search finds at three times the items
    /// asked for and counts only those, so that the total of a page is not the one of the search: the ids of the best
    /// <see cref="MaxFound"/> of each library are read once, and their count is the total.
    /// </summary>
    /// <param name="list">The items searched</param>
    /// <param name="text">The text</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public async Task<Page<JellyfinItem>> FindAsync(
        JellyfinList list, string text, int offset, int count, CancellationToken cancellationToken)
    {
        // The server finds everything for a text without a letter or a digit
        if (!text.Any(char.IsLetterOrDigit))
            return new Page<JellyfinItem>(offset, 0, []);

        JellyfinList search = list.With("searchTerm", text);
        if (list.Path != "Items")
            return await this.ReadAsync(search, offset, count, cancellationToken);

        IReadOnlyList<string> found = await this._memory.GetAsync($"found:{search.Key}", ReadIdsAsync);
        return await this.ReadAsync(found, offset, count, cancellationToken);

        async Task<IReadOnlyList<string>> ReadIdsAsync()
        {
            JellyfinList ids = search with { Order = null };
            ids = ids.With("enableImages", "false").With("enableUserData", "false");
            IReadOnlyList<Page<JellyfinItem>> pages = await LibraryLists.EachAsync(
                await this.LibrariesOfAsync(list, cancellationToken),
                (library, token) => this.ReadAsync(ids, library, 0, MaxFound, token),
                cancellationToken);
            // The server does not tell how good an item is: the best of each library come first, then the second ones
            return
            [
                .. pages.SelectMany(page => page.Items.Index())
                    .OrderBy(item => item.Index)
                    .Select(item => item.Item.Id),
            ];
        }
    }

    /// <summary>
    /// A page of the items with some ids
    /// </summary>
    /// <param name="ids">The ids of the whole list</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page, in the order of the ids, without the items the server no longer has</returns>
    public async Task<Page<JellyfinItem>> ReadAsync(
        IReadOnlyList<string> ids, int offset, int count, CancellationToken cancellationToken)
    {
        string[] page = [.. ids.Skip(offset).Take(count)];
        IReadOnlyList<Page<JellyfinItem>> parts = await LibraryLists.EachAsync(
            [.. page.Chunk(MaxIds)],
            (chunk, token) => this.ReadAsync(
                new JellyfinList("Items", null, false, new Parameter("ids", string.Join(',', chunk))),
                null,
                0,
                MaxIds,
                token),
            cancellationToken);
        Dictionary<string, JellyfinItem> items = parts.SelectMany(part => part.Items).ToDictionary(item => item.Id);
        return new Page<JellyfinItem>(
            offset, ids.Count, [.. page.Select(items.GetValueOrDefault).OfType<JellyfinItem>()]);
    }

    /// <summary>
    /// Items of the same genres as another one, which the server picks at random
    /// </summary>
    /// <param name="item">The item, with its genres</param>
    /// <param name="path">
    /// The path the server picks them with in all its libraries; with chosen ones LuxDSP asks each of them for items of
    /// the genres at random, as the server does
    /// </param>
    /// <param name="kind">The kind of the items</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <param name="parameters">What both ways take</param>
    /// <returns>The items</returns>
    public async Task<IReadOnlyList<JellyfinItem>> AlikeAsync(
        JellyfinItem item,
        string path,
        string kind,
        int count,
        CancellationToken cancellationToken,
        params IReadOnlyList<Parameter> parameters)
    {
        JellyfinList alike = new JellyfinList(path, null, false, parameters);
        if (await this.ReadChosenAsync(cancellationToken) is null)
            return (await this.ReadAsync(alike, null, 0, count, cancellationToken)).Items;

        JellyfinList random = new JellyfinList(
            "Items",
            null,
            true,
            [
                .. JellyfinList.Of(kind),
                new Parameter("sortBy", "Random"),
                new Parameter("genreIds", string.Join(',', (item.GenreItems ?? []).Select(genre => genre.Id))),
                new Parameter("excludeItemIds", item.Id),
                .. parameters,
            ]);
        IReadOnlyList<Page<JellyfinItem>> pages = await LibraryLists.EachAsync(
            await this.LibrariesOfAsync(random, cancellationToken),
            (library, token) => this.ReadAsync(random, library, 0, count, token),
            cancellationToken);
        JellyfinItem[] picked = [.. pages.SelectMany(page => page.Items)];
        Random.Shared.Shuffle(picked);
        return [.. picked.Take(count)];
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The music libraries of the settings the server still has. The server refuses a list of one it no longer has.
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The ids of the libraries; <see langword="null"/> for all those of the server</returns>
    private async Task<IReadOnlyList<string>?> ReadChosenAsync(CancellationToken cancellationToken)
    {
        if (this._chosen.Count == 0)
            return null;

        IReadOnlyList<MusicFolder> present = await this._memory.GetAsync(
            "libraries", () => this._calls.CallAsync(this._client.GetMusicFoldersAsync, cancellationToken));
        string[] left = [.. present.Select(folder => folder.Id).Where(this._chosen.Contains)];
        // Without any of them the server goes on refusing: no restriction would show the libraries not chosen
        if (left.Length == 0)
            return this._chosen;

        return left.Length == present.Count ? null : left;
    }

    /// <summary>
    /// The libraries a list is read from
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The ids of the libraries; one <see langword="null"/> for a list read from all of them at once</returns>
    private async Task<IReadOnlyList<string?>> LibrariesOfAsync(
        JellyfinList list, CancellationToken cancellationToken)
    {
        IReadOnlyList<string?>? libraries = list.Restricted ? await this.ReadChosenAsync(cancellationToken) : null;
        return libraries ?? [null];
    }

    /// <summary>
    /// A page of a list from a library
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="library">The id of the library; <see langword="null"/> for all of them</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned; none for the total alone</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The page</returns>
    private async Task<Page<JellyfinItem>> ReadAsync(
        JellyfinList list, string? library, int offset, int count, CancellationToken cancellationToken)
    {
        List<Parameter> parameters =
        [
            .. list.Parameters,
            new Parameter("startIndex", $"{offset}"),
            new Parameter("limit", $"{count}"),
            new Parameter("fields", "SortName,DateCreated,Path" + (list.Extra is null ? "" : $",{list.Extra}")),
            new Parameter("enableImageTypes", "Primary"),
        ];
        if (list.Order is JellyfinOrder order)
            parameters.AddRange([new Parameter("sortBy", order.By), new Parameter("sortOrder", order.Directions)]);
        if (library is not null)
            parameters.Add(new Parameter("parentId", library));
        JellyfinPage page = await this._calls.CallAsync(
            token => this._client.GetAsync(list.Path, JellyfinJsonContext.Default.JellyfinPage, token, parameters),
            cancellationToken);
        return new Page<JellyfinItem>(offset, page.TotalRecordCount, page.Items);
    }

    /// <summary>
    /// The items of a list of names, of which more libraries have the same, once each
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="libraries">The ids of the libraries</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The items, in the order of the list</returns>
    private async Task<IReadOnlyList<JellyfinItem>> UniteAsync(
        JellyfinList list, IReadOnlyList<string?> libraries, CancellationToken cancellationToken)
    {
        // What a search finds is few, and of any text
        return !list.IsPersonal && list.Parameters.Count == 0
            ? await this._memory.GetAsync($"names:{list.Key}", ReadAsync)
            : await ReadAsync();

        async Task<IReadOnlyList<JellyfinItem>> ReadAsync()
        {
            IReadOnlyList<Page<JellyfinItem>> pages = await LibraryLists.EachAsync(
                libraries,
                (library, token) => this.ReadAsync(list, library, 0, int.MaxValue, token),
                cancellationToken);
            return
            [
                .. pages.SelectMany(page => page.Items)
                    .DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .Order(list.Order),
            ];
        }
    }

    /// <summary>
    /// A page of a sorted list put together from those of more libraries, which are sorted the same
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="libraries">The ids of the libraries</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned; none for the total alone</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    private async Task<Page<JellyfinItem>> MergeAsync(
        JellyfinList list, IReadOnlyList<string?> libraries, int offset, int count, CancellationToken cancellationToken)
    {
        IReadOnlyList<int> totals = await LibraryLists.EachAsync(
            libraries,
            async (library, token) => (await this.ReadAsync(list, library, 0, 0, token)).Total,
            cancellationToken);
        int total = totals.Sum();
        if (count == 0 || offset >= total)
            return new Page<JellyfinItem>(offset, total, []);

        // The items of each library before the page; the page before this one left them when it was read
        string cut = $"cut:{list.Key}:";
        Task<int[]> CutAsync() => this.CutAsync(list, libraries, totals, offset, cancellationToken);
        int[] before = list.IsPersonal
            ? await CutAsync()
            : await this._memory.GetAsync($"{cut}{offset}", CutAsync);
        int skipped = offset - before.Sum();
        IReadOnlyList<Page<JellyfinItem>> pages = await LibraryLists.EachAsync(
            [.. Enumerable.Range(0, libraries.Count)],
            (index, token) => this.ReadAsync(list, libraries[index], before[index], skipped + count, token),
            cancellationToken);
        // Each library keeps its own order, so that the next page starts where this one ends
        List<JellyfinItem> items = new List<JellyfinItem>(skipped + count);
        int[] taken = new int[libraries.Count];
        while (items.Count < Math.Min(skipped + count, total - before.Sum()))
        {
            int next = Enumerable.Range(0, libraries.Count)
                .Where(index => taken[index] < pages[index].Items.Count)
                .MinBy(index => pages[index].Items[taken[index]], list.Order);
            items.Add(pages[next].Items[taken[next]++]);
        }
        if (!list.IsPersonal)
        {
            int[] after = [.. before.Zip(taken, (read, more) => read + more)];
            await this._memory.GetAsync($"{cut}{offset + count}", () => Task.FromResult(after));
        }
        return new Page<JellyfinItem>(offset, total, [.. items.Skip(skipped)]);
    }

    /// <summary>
    /// Finds how many of the items before a page each library has, without reading them. Of the items left to place,
    /// each library gives its share, and the share that ends first in the order comes whole before the page: at every
    /// turn only the last item of each share is read.
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="libraries">The ids of the libraries</param>
    /// <param name="totals">The items of each library</param>
    /// <param name="offset">The items before the page</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>
    /// The items of each library, up to <see cref="MaxSkipped"/> less than <paramref name="offset"/> all together
    /// </returns>
    private async Task<int[]> CutAsync(
        JellyfinList list,
        IReadOnlyList<string?> libraries,
        IReadOnlyList<int> totals,
        int offset,
        CancellationToken cancellationToken)
    {
        int[] before = new int[libraries.Count];
        while (offset - before.Sum() is int left && left > MaxSkipped)
        {
            int[] open = [.. Enumerable.Range(0, libraries.Count).Where(index => before[index] < totals[index])];
            int share = left / open.Length;
            IReadOnlyList<(int Library, int End, JellyfinItem Last)> ends = await LibraryLists.EachAsync(
                open,
                async (index, token) =>
                {
                    int end = Math.Min(before[index] + share, totals[index]);
                    Page<JellyfinItem> last = await this.ReadAsync(list, libraries[index], end - 1, 1, token);
                    return (index, end, last.Items.FirstOrDefault() ?? throw new ControlException(
                        ControlErrorKind.Failed, "the library changed while it was read"));
                },
                cancellationToken);
            (int library, int first, _) = ends.MinBy(end => end.Last, list.Order);
            before[library] = first;
        }
        return before;
    }

    #endregion
}
