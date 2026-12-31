// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The items of a kind in an order the server sorts them by
/// </summary>
/// <param name="Kind">The number the server gives the kind</param>
/// <param name="Sort">The fields it sorts by</param>
/// <param name="Filters">What the items must be</param>
internal sealed record PlexList(int Kind, string Sort, params IReadOnlyList<Parameter> Filters)
{
    #region Constants

    /// <summary>
    /// The <see cref="Kind"/> of the artists
    /// </summary>
    public const int Artists = 8;

    /// <summary>
    /// The <see cref="Kind"/> of the albums
    /// </summary>
    public const int Albums = 9;

    /// <summary>
    /// The <see cref="Kind"/> of the tracks
    /// </summary>
    public const int Tracks = 10;

    #endregion

    #region Properties

    /// <summary>
    /// Whether the list changes only with the library, and not with what the user plays and likes
    /// </summary>
    public bool Lasting => this.Filters.Count == 0 && !this.Sort.StartsWith("viewCount", StringComparison.Ordinal);

    #endregion
}

/// <summary>
/// Reads the lists of the music libraries of the settings. The server answers for one library in some milliseconds
/// whatever its size, and for all of them at once only after sorting everything it has: a long list is read from each
/// library alone, and more of them are put together in the order the server gives their items; a list whose filter
/// leaves few items is read from all the libraries at once.
/// </summary>
internal sealed class PlexLists
{
    #region Fields

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly PlexClient _client;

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
    public PlexLists(PlexClient client, ServerCalls calls, IReadOnlyList<string> chosen, LibraryMemory memory)
    {
        this._client = client;
        this._calls = calls;
        this._chosen = chosen;
        this._memory = memory;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The music libraries to show, as <see cref="MusicFolder.Left"/>
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The ids of the libraries</returns>
    public Task<IReadOnlyList<string>> GetLibrariesAsync(CancellationToken cancellationToken) =>
        this._memory.GetAsync<IReadOnlyList<string>>("libraries", async () =>
        {
            IReadOnlyList<PlexDirectory> present = await this._calls.CallAsync(
                this._client.GetMusicLibrariesAsync, cancellationToken);
            return this._chosen.Count == 0
                ? [.. present.Select(library => library.Key)]
                : MusicFolder.Left(this._chosen, [.. present.Select(PlexLibrary.FolderOf)]);
        });

    /// <summary>
    /// A page of a list
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public async Task<Page<PlexItem>> ReadAsync(
        PlexList list, int offset, int count, CancellationToken cancellationToken) =>
        await new MergedList<PlexItem>(
            $"{list.Kind}:{list.Sort}",
            list.Lasting,
            await this.GetLibrariesAsync(cancellationToken),
            (library, first, most, token) => this.ReadAsync(
                $"library/sections/{library}/all", first, most, token, ParametersOf(list)),
            PlexLibrary.MaxIds,
            (items, token) => this.OrderAsync(list, items, token))
            .ReadAsync(this._memory, offset, count, cancellationToken);

    /// <summary>
    /// All the items of a list of few of them, which the server finds in all its libraries at once
    /// </summary>
    /// <param name="list">The list, with a filter</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The items</returns>
    public async Task<IReadOnlyList<PlexItem>> ReadAllAsync(PlexList list, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> libraries = await this.GetLibrariesAsync(cancellationToken);
        IReadOnlyList<PlexItem> items = await this.ReadAllAsync(
            "library/all", cancellationToken, ParametersOf(list));
        return [.. items.Where(item => libraries.Contains($"{item.LibrarySectionId}"))];
    }

    /// <summary>
    /// All the items the server gives at a path
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The items</returns>
    public Task<IReadOnlyList<PlexItem>> ReadAllAsync(
        string path, CancellationToken cancellationToken, params IEnumerable<Parameter> parameters) =>
        LibraryLists.AllAsync(
            (offset, count) => this.ReadAsync(path, offset, count, cancellationToken, parameters));

    /// <summary>
    /// A page of the items the server gives at a path
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned; none for the total alone</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The page</returns>
    public async Task<Page<PlexItem>> ReadAsync(
        string path,
        int offset,
        int count,
        CancellationToken cancellationToken,
        params IEnumerable<Parameter> parameters)
    {
        PlexContainer page = await this._calls.CallAsync(
            token => this._client.ReadAsync(
                path,
                token,
                [
                    .. parameters,
                    new Parameter("X-Plex-Container-Start", $"{offset}"),
                    new Parameter("X-Plex-Container-Size", $"{count}"),
                ]),
            cancellationToken);
        return new Page<PlexItem>(offset, page.TotalSize ?? page.Size, page.Metadata ?? []);
    }

    /// <summary>
    /// What the libraries group their items by, with the groups of all of them
    /// </summary>
    /// <param name="path">The path of the groups in a library</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The groups of each library, one library after the other</returns>
    public async Task<IEnumerable<PlexDirectory>> ReadGroupsAsync(
        string path, CancellationToken cancellationToken, params IReadOnlyList<Parameter> parameters)
    {
        IReadOnlyList<PlexContainer> groups = await LibraryLists.EachAsync(
            await this.GetLibrariesAsync(cancellationToken),
            (library, token) => this._calls.CallAsync(
                call => this._client.ReadAsync($"library/sections/{library}/{path}", call, parameters), token),
            cancellationToken);
        return groups.SelectMany(group => group.Directory ?? []);
    }

    /// <summary>
    /// Tracks of the libraries the server picks at random
    /// </summary>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks</returns>
    public async Task<IReadOnlyList<PlexItem>> PickTracksAsync(int count, CancellationToken cancellationToken) =>
        await LibraryLists.PickAsync(
            await this.GetLibrariesAsync(cancellationToken),
            (library, token) => this.ReadAsync(
                $"library/sections/{library}/all",
                0,
                count,
                token,
                ParametersOf(new PlexList(PlexList.Tracks, "random"))),
            count,
            cancellationToken);

    #endregion

    #region Private methods

    /// <summary>
    /// The order of items of more libraries, which the server tells
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="items">The items</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The order</returns>
    private async Task<IComparer<PlexItem>> OrderAsync(
        PlexList list, IReadOnlyList<PlexItem> items, CancellationToken cancellationToken)
    {
        string ids = string.Join(',', items.Select(item => item.RatingKey));
        IReadOnlyList<PlexItem> sorted = await this.ReadAllAsync(
            "library/all", cancellationToken, ParametersOf(list with { Filters = [new Parameter("id", ids)] }));
        Dictionary<string, int> ranks = sorted.Index().ToDictionary(item => item.Item.RatingKey, item => item.Index);
        return Comparer<PlexItem>.Create((one, other) =>
            ranks.GetValueOrDefault(one.RatingKey, int.MaxValue)
                .CompareTo(ranks.GetValueOrDefault(other.RatingKey, int.MaxValue)));
    }

    /// <summary>
    /// The parameters of the request of a list
    /// </summary>
    /// <param name="list">The list</param>
    /// <returns>The parameters</returns>
    private static IReadOnlyList<Parameter> ParametersOf(PlexList list) =>
        [new Parameter("type", $"{list.Kind}"), new Parameter("sort", list.Sort), .. list.Filters];

    #endregion
}
