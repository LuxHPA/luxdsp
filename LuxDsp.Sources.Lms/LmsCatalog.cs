// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The menus of LMS as catalogs: the favorites, the online services, the catalogs of internet radio and the matches of
/// <c>globalsearch</c> that the searches add to those of the library
/// </summary>
internal sealed partial class LmsCatalog
{
    #region Constants

    /// <summary>
    /// The token of the title of the library among the places <c>globalsearch</c> searches
    /// </summary>
    private const string MyMusicToken = "MY_MUSIC";

    /// <summary>
    /// The type of an item of a menu that asks for the text it searches
    /// </summary>
    private const string SearchType = "search";

    /// <summary>
    /// The type of an item of a menu that is a line of text
    /// </summary>
    private const string TextType = "text";

    /// <summary>
    /// The type of the catalog of internet radio that searches the others
    /// </summary>
    private const string RadioSearchType = "xmlbrowser_search";

    /// <summary>
    /// The scheme of the address of an item of the library in a menu, such as a favorite album
    /// </summary>
    private const string LibraryAddress = "db:";

    #endregion

    #region Static fields

    /// <summary>
    /// The tokens of the titles of the categories of artists that the online services give their matches in, as
    /// <c>globalsearch</c> lists them
    /// </summary>
    private static readonly string[] s_artistCategories = new string[] { "ARTISTS" };

    /// <summary>
    /// The tokens of the titles of the categories of albums; Qobuz calls them releases
    /// </summary>
    private static readonly string[] s_albumCategories = new string[] { "ALBUMS", "PLUGIN_QOBUZ_RELEASES" };

    /// <summary>
    /// The tokens of the titles of the categories of tracks
    /// </summary>
    private static readonly string[] s_trackCategories = new string[] { "SONGS" };

    /// <summary>
    /// The tokens of the titles of the categories of playlists
    /// </summary>
    private static readonly string[] s_playlistCategories = new string[] { "PLAYLISTS" };

    #endregion

    #region Fields

    /// <summary>
    /// The requests to LMS
    /// </summary>
    private readonly LmsCalls _calls;

    /// <summary>
    /// The library, which the searches and the favorite albums read
    /// </summary>
    private readonly LmsLibrary _library;

    /// <summary>
    /// The log of the control
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the menus through <paramref name="calls"/>
    /// </summary>
    /// <param name="calls">The requests to LMS</param>
    /// <param name="library">The library</param>
    /// <param name="logger">The log of the control</param>
    public LmsCatalog(LmsCalls calls, LmsLibrary library, ILogger logger)
    {
        this._calls = calls;
        this._library = library;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A page of the top level of the favorites
    /// </summary>
    /// <param name="playerId">The id of the player the menu is read for</param>
    /// <param name="offset">The index of the first item of the page</param>
    /// <param name="count">The items of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The page</returns>
    public Task<Page<CatalogItem>> GetFavoritesAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        return this.CatalogAsync(playerId, new LmsMenuRef(LmsMenuRef.Favorites, null), false, offset, count, cancellationToken);
    }

    /// <summary>
    /// The favorites of the top level that stand for an album of the library, in the order of the favorites: LMS keeps
    /// its favorites as one list of any kind, so the whole top level is read and its albums are paged here
    /// </summary>
    /// <param name="playerId">The id of the player the menu is read for</param>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">The albums of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The page</returns>
    public async Task<Page<Album>> GetFavoriteAlbumsAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        LmsMenuRef favorites = new LmsMenuRef(LmsMenuRef.Favorites, null);
        IReadOnlyList<CatalogItem?> items = await LibraryLists.AllAsync(
            (index, size) => this.EntriesAsync(playerId, favorites, false, index, size, cancellationToken));
        List<Album> albums = [.. items.Select(item => item?.Album).OfType<Album>()];
        return new Page<Album>(offset, albums.Count, albums.Skip(Math.Max(0, offset)).Take(Math.Max(0, count)).ToList());
    }

    /// <summary>
    /// A page of a level of a menu; what the folder takes comes with its item in the menu above it
    /// </summary>
    /// <param name="playerId">The id of the player the menu is read for</param>
    /// <param name="folderRef">The reference of the level</param>
    /// <param name="offset">The index of the first item of the page</param>
    /// <param name="count">The items of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The folder</returns>
    /// <exception cref="ControlException">No such menu: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<CatalogFolder> GetFolderAsync(string playerId, string folderRef, int offset, int count, CancellationToken cancellationToken)
    {
        MenuTarget folder = await this.MenuRefAsync(folderRef, cancellationToken);
        Page<CatalogItem> items = await this.CatalogAsync(playerId, folder.Ref, folder.Radio, offset, count, cancellationToken);
        return new CatalogFolder(null, null, items);
    }

    /// <summary>
    /// A page of the online services and apps of the server
    /// </summary>
    /// <param name="offset">The index of the first service of the page</param>
    /// <param name="count">The services of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The page</returns>
    public async Task<Page<Service>> GetServicesAsync(int offset, int count, CancellationToken cancellationToken)
    {
        LmsCatalogList apps = await this._calls.CallAsync(token => this._calls.Rpc.GetAppsAsync(offset, Math.Clamp(count, 0, LmsCalls.MaxPage), token), cancellationToken);
        List<Service> services = apps.Entries
            .Where(app => !string.IsNullOrEmpty(app.Command))
            .Select(app => new Service(app.Command!, app.Name ?? app.Command!))
            .ToList();
        return new Page<Service>(offset, apps.Count ?? 0, services);
    }

    /// <summary>
    /// A page of the top of an online service
    /// </summary>
    /// <param name="playerId">The id of the player the menu is read for</param>
    /// <param name="serviceRef">The reference of the service</param>
    /// <param name="offset">The index of the first item of the page</param>
    /// <param name="count">The items of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The top of the service</returns>
    /// <exception cref="ControlException">No such service: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<CatalogDetail> GetServiceAsync(string playerId, string serviceRef, int offset, int count, CancellationToken cancellationToken)
    {
        LmsCatalogList apps = await this._calls.CallAsync(token => this._calls.Rpc.GetAppsAsync(0, LmsCalls.MaxPage, token), cancellationToken);
        if (!LmsMenuRef.TryParse(serviceRef, out LmsMenuRef service) || service.ItemId is not null || !apps.Entries.Any(app => app.Command == service.Menu))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown service {serviceRef}");

        return new CatalogDetail(await this.CatalogAsync(playerId, service, false, offset, count, cancellationToken));
    }

    /// <summary>
    /// A page of the catalogs of internet radio, without the one that searches the others
    /// </summary>
    /// <param name="offset">The index of the first catalog of the page</param>
    /// <param name="count">The catalogs of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The catalogs</returns>
    public async Task<CatalogDetail> GetRadioAsync(int offset, int count, CancellationToken cancellationToken)
    {
        LmsCatalogList radios = await this._calls.CallAsync(token => this._calls.Rpc.GetRadiosAsync(token), cancellationToken);
        List<LmsCatalogEntry> catalogs = radios.Entries.Where(radio => !string.IsNullOrEmpty(radio.Command) && radio.Type != RadioSearchType).ToList();
        List<CatalogItem> items = catalogs
            .Skip(offset)
            .Take(Math.Clamp(count, 0, LmsCalls.MaxPage))
            .Select(radio => new CatalogItem(radio.Command!, CatalogKind.Folder, radio.Name ?? radio.Command!, null, null, false, false))
            .ToList();
        return new CatalogDetail(new Page<CatalogItem>(offset, catalogs.Count, items));
    }

    /// <summary>
    /// A page of the artists that match <paramref name="text"/>: those of the library, then those of the online services
    /// </summary>
    /// <param name="playerId">The id of the player the menus are read for</param>
    /// <param name="text">The text searched</param>
    /// <param name="offset">The index of the first match of the page</param>
    /// <param name="count">The matches of the page at most</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The page</returns>
    public Task<Page<Artist>> SearchArtistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        return WithServicesAsync(
            this._library.ArtistsAsync(new string[] { $"search:{text}" }, offset, count, cancellationToken),
            this.ServiceMatchesAsync(playerId, text, s_artistCategories, cancellationToken),
            item => new Artist(new LmsMenuRef(LmsMenuRef.GlobalSearch, item.Id!).Text, Lines(item).Title, LmsImageKey.Of(item), false, FromService: true),
            offset,
            count);
    }

    /// <summary>
    /// A page of the albums that match <paramref name="text"/>: those of the library, then those of the online
    /// services, each with its name and the line under it in place of the artist
    /// </summary>
    /// <param name="playerId">The id of the player the menus are read for</param>
    /// <param name="text">The text searched</param>
    /// <param name="offset">The index of the first match of the page</param>
    /// <param name="count">The matches of the page at most</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The page</returns>
    public Task<Page<Album>> SearchAlbumsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        return WithServicesAsync(
            this._library.AlbumsAsync(new string[] { $"search:{text}" }, offset, count, cancellationToken),
            this.ServiceMatchesAsync(playerId, text, s_albumCategories, cancellationToken),
            item =>
            {
                MenuItemLines lines = Lines(item);
                return new Album(new LmsMenuRef(LmsMenuRef.GlobalSearch, item.Id!).Text, lines.Title, lines.Subtitle, null, LmsImageKey.Of(item), false, FromService: true);
            },
            offset,
            count);
    }

    /// <summary>
    /// A page of the tracks that match <paramref name="text"/>: those of the library, then those of the online
    /// services, each with its name and the line under it in place of the artist
    /// </summary>
    /// <param name="playerId">The id of the player the menus are read for</param>
    /// <param name="text">The text searched</param>
    /// <param name="offset">The index of the first match of the page</param>
    /// <param name="count">The matches of the page at most</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The page</returns>
    public Task<Page<Track>> SearchTracksAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        return WithServicesAsync(
            this._library.TracksAsync(new string[] { $"search:{text}" }, offset, count, cancellationToken),
            this.ServiceMatchesAsync(playerId, text, s_trackCategories, cancellationToken),
            item =>
            {
                MenuItemLines lines = Lines(item);
                return new Track(
                    new LmsMenuRef(LmsMenuRef.GlobalSearch, item.Id!).Text, lines.Title, lines.Subtitle, null, null, null, null, LmsImageKey.Of(item), false, FromService: true);
            },
            offset,
            count);
    }

    /// <summary>
    /// A page of the playlists that match <paramref name="text"/>: those of the library, then those of the online
    /// services
    /// </summary>
    /// <param name="playerId">The id of the player the menus are read for</param>
    /// <param name="text">The text searched</param>
    /// <param name="offset">The index of the first match of the page</param>
    /// <param name="count">The matches of the page at most</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The page</returns>
    public Task<Page<Playlist>> SearchPlaylistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        return WithServicesAsync(
            this._library.PlaylistsAsync(new string[] { $"search:{text}" }, offset, count, cancellationToken),
            this.ServiceMatchesAsync(playerId, text, s_playlistCategories, cancellationToken),
            item => new Playlist(new LmsMenuRef(LmsMenuRef.GlobalSearch, item.Id!).Text, Lines(item).Title, null, LmsImageKey.Of(item), false, false, FromService: true),
            offset,
            count);
    }

    /// <summary>
    /// The level or item of a menu <paramref name="text"/> names, among the favorites, the matches of
    /// <c>globalsearch</c>, the online services and the catalogs of internet radio, and whether it is of a catalog of
    /// radio
    /// </summary>
    /// <param name="text">The reference of the menu</param>
    /// <param name="cancellationToken">Stops the reading of the services and of the catalogs</param>
    /// <returns>The reference and whether it is of a catalog of radio</returns>
    /// <exception cref="ControlException">No such menu: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<MenuTarget> MenuRefAsync(string text, CancellationToken cancellationToken)
    {
        if (LmsMenuRef.TryParse(text, out LmsMenuRef menuRef))
        {
            if (menuRef.Menu == LmsMenuRef.Favorites || menuRef.Menu == LmsMenuRef.GlobalSearch)
                return new MenuTarget(menuRef, false);

            Task<LmsCatalogList> apps = this._calls.CallAsync(token => this._calls.Rpc.GetAppsAsync(0, LmsCalls.MaxPage, token), cancellationToken);
            Task<LmsCatalogList> radios = this._calls.CallAsync(token => this._calls.Rpc.GetRadiosAsync(token), cancellationToken);
            if ((await radios).Entries.Any(entry => entry.Command == menuRef.Menu))
                return new MenuTarget(menuRef, true);
            if ((await apps).Entries.Any(entry => entry.Command == menuRef.Menu))
                return new MenuTarget(menuRef, false);
        }
        throw new ControlException(ControlErrorKind.NotFound, $"unknown item {text}");
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A page of matches of a search: those of the library, then those of the online services from where the matches
    /// of the library end. The library is read for the page, the services in full, since they answer a few dozen
    /// matches at most.
    /// </summary>
    /// <typeparam name="T">The type of the matches</typeparam>
    /// <param name="readingLibrary">The reading of the page of the library</param>
    /// <param name="readingServices">The reading of all the matches of the services</param>
    /// <param name="map">A match of a service in the common model</param>
    /// <param name="offset">The index of the first match of the page</param>
    /// <param name="count">The matches of the page at most</param>
    /// <returns>The page</returns>
    private static async Task<Page<T>> WithServicesAsync<T>(
        Task<Page<T>> readingLibrary, Task<IReadOnlyList<LmsMenuItem>> readingServices, Func<LmsMenuItem, T> map, int offset, int count)
    {
        Page<T> library = await readingLibrary;
        IReadOnlyList<LmsMenuItem> services = await readingServices;
        int room = Math.Max(0, Math.Clamp(count, 0, LmsCalls.MaxPage) - library.Items.Count);
        List<T> items = new List<T>(library.Items);
        items.AddRange(services.Skip(Math.Max(0, offset - library.Total)).Take(room).Select(map));
        return new Page<T>(offset, library.Total + services.Count, items);
    }

    /// <summary>
    /// The matches of <paramref name="text"/> in the online services, in the categories whose titles are the texts of
    /// <paramref name="categories"/> in the language of the server. <c>globalsearch</c> lists the services that search,
    /// each with its categories, which are opened together; the library is left out, as its own queries search it, and
    /// so are the categories of other titles. A service that fails leaves the matches of the library, without those of
    /// the services.
    /// </summary>
    /// <param name="playerId">The id of the player the menus are read for</param>
    /// <param name="text">The text searched</param>
    /// <param name="categories">The tokens of the titles of the categories</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The matches, empty when the search fails</returns>
    private async Task<IReadOnlyList<LmsMenuItem>> ServiceMatchesAsync(
        string playerId, string text, IReadOnlyList<string> categories, CancellationToken cancellationToken)
    {
        try
        {
            List<string> tokens = new List<string>(categories.Count + 1) { MyMusicToken };
            tokens.AddRange(categories);
            IReadOnlyDictionary<string, string> strings = await this._calls.CallAsync(token => this._calls.Rpc.GetStringsAsync(tokens, token), cancellationToken);
            HashSet<string> titles = categories.Select(category => strings.GetValueOrDefault(category)).OfType<string>().ToHashSet();
            string? myMusic = strings.GetValueOrDefault(MyMusicToken);
            LmsMenuLevel places = await this._calls.CallAsync(
                token => this._calls.Rpc.GetMenuAsync(playerId, LmsMenuRef.GlobalSearch, new string[] { $"search:{text}" }, 0, LmsCalls.MaxPage, token),
                cancellationToken);

            List<Task<LmsMenuLevel[]>> searching = new List<Task<LmsMenuLevel[]>>();
            foreach (LmsMenuItem place in places.Items ?? Array.Empty<LmsMenuItem>())
            {
                if (place.Id is not null && place.Name != myMusic)
                    searching.Add(this.ServiceCategoriesAsync(playerId, place.Id, titles, cancellationToken));
            }
            LmsMenuLevel[][] services = await Task.WhenAll(searching);

            List<LmsMenuItem> matches = new List<LmsMenuItem>();
            foreach (LmsMenuLevel[] levels in services)
            {
                foreach (LmsMenuLevel level in levels)
                    matches.AddRange((level.Items ?? Array.Empty<LmsMenuItem>()).Where(item => item.Id is not null));
            }
            return matches;
        }
        catch (ControlException failure)
        {
            if (failure.Kind != ControlErrorKind.Failed)
                throw;
            LogServiceSearchFailed(this._logger, failure.Message);
            return Array.Empty<LmsMenuItem>();
        }
    }

    /// <summary>
    /// The categories of the matches of an online service whose titles are among <paramref name="titles"/>, opened
    /// together
    /// </summary>
    /// <param name="playerId">The id of the player the menus are read for</param>
    /// <param name="serviceId">The id of the service in the matches of <c>globalsearch</c></param>
    /// <param name="titles">The titles of the categories</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The levels of the categories, in the order of the service</returns>
    private async Task<LmsMenuLevel[]> ServiceCategoriesAsync(string playerId, string serviceId, HashSet<string> titles, CancellationToken cancellationToken)
    {
        LmsMenuLevel found = await this._calls.CallAsync(
            token => this._calls.Rpc.GetMenuAsync(playerId, LmsMenuRef.GlobalSearch, new string[] { $"item_id:{serviceId}" }, 0, LmsCalls.MaxPage, token),
            cancellationToken);
        List<Task<LmsMenuLevel>> opening = new List<Task<LmsMenuLevel>>();
        foreach (LmsMenuItem category in found.Items ?? Array.Empty<LmsMenuItem>())
        {
            if (category.Id is null || category.Name is null || !titles.Contains(category.Name))
                continue;

            string categoryId = category.Id;
            opening.Add(this._calls.CallAsync(
                token => this._calls.Rpc.GetMenuAsync(playerId, LmsMenuRef.GlobalSearch, new string[] { $"item_id:{categoryId}" }, 0, LmsCalls.MaxPage, token),
                cancellationToken));
        }
        return await Task.WhenAll(opening);
    }

    /// <summary>
    /// A page of the level <paramref name="level"/> of a menu as items of a catalog, read with the addresses of the
    /// items; the entries that ask for a text are left out
    /// </summary>
    /// <param name="playerId">The id of the player the menu is read for</param>
    /// <param name="level">The level of the menu</param>
    /// <param name="radio">Whether the menu is a catalog of internet radio</param>
    /// <param name="offset">The index of the first item of the page</param>
    /// <param name="count">The items of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The page</returns>
    private async Task<Page<CatalogItem>> CatalogAsync(
        string playerId, LmsMenuRef level, bool radio, int offset, int count, CancellationToken cancellationToken)
    {
        Page<CatalogItem?> entries = await this.EntriesAsync(playerId, level, radio, offset, count, cancellationToken);
        return new Page<CatalogItem>(offset, entries.Total, entries.Items.OfType<CatalogItem>().ToList());
    }

    /// <summary>
    /// A page of the entries of the level <paramref name="level"/> of a menu, each as an item of a catalog
    /// </summary>
    /// <param name="playerId">The id of the player the menu is read for</param>
    /// <param name="level">The level of the menu</param>
    /// <param name="radio">Whether the menu is a catalog of internet radio</param>
    /// <param name="offset">The index of the first entry of the page</param>
    /// <param name="count">The entries of the page at most</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The page, with <see langword="null"/> for an entry that is no item of a catalog</returns>
    private async Task<Page<CatalogItem?>> EntriesAsync(
        string playerId, LmsMenuRef level, bool radio, int offset, int count, CancellationToken cancellationToken)
    {
        List<string> menuParameters = new List<string>(level.Selection);
        menuParameters.Add("want_url:1");
        LmsMenuLevel read = await this._calls.CallAsync(
            token => this._calls.Rpc.GetMenuAsync(playerId, level.Menu, menuParameters, offset, Math.Clamp(count, 0, LmsCalls.MaxPage), token), cancellationToken);

        CatalogItem?[] items = await Task.WhenAll((read.Items ?? Array.Empty<LmsMenuItem>()).Select(item =>
            item.Id is null
                ? Task.FromResult<CatalogItem?>(null)
                : this.CatalogItemOfAsync(level, item, radio, cancellationToken)));
        return new Page<CatalogItem?>(offset, read.Count ?? 0, items);
    }

    /// <summary>
    /// An item of the level <paramref name="level"/> of a menu as an item of a catalog: an item that opens is a folder,
    /// one that plays a content, a station in a catalog of radio, and a line of text the title of a section. An item of
    /// the library, with a <c>db:</c> address, plays and does not open: an album of the library stands for it when the
    /// address names one by title, and by artist when it has one. A folder has no image: the images of the menus are
    /// icons of the skin of LMS, and the interface shows its own.
    /// </summary>
    /// <param name="level">The level of the menu</param>
    /// <param name="item">An item of the level, with its id</param>
    /// <param name="radio">Whether the menu is a catalog of internet radio</param>
    /// <param name="cancellationToken">Stops the search of the album</param>
    /// <returns>The item, <see langword="null"/> for an entry that asks for a text or that neither opens nor plays</returns>
    private async Task<CatalogItem?> CatalogItemOfAsync(LmsMenuRef level, LmsMenuItem item, bool radio, CancellationToken cancellationToken)
    {
        MenuItemLines lines = Lines(item);
        string itemRef = (level with { ItemId = item.Id }).Text;
        string? image = LmsImageKey.Of(item);
        if (item.Url is not null && item.Url.StartsWith(LibraryAddress, StringComparison.Ordinal))
        {
            // The terms of the address, each key with its first value
            Dictionary<string, string> terms = new Dictionary<string, string>();
            foreach (string term in item.Url.Substring(LibraryAddress.Length).Split('&'))
            {
                string[] pair = term.Split('=', 2);
                if (pair.Length == 2 && !terms.ContainsKey(pair[0]))
                    terms[pair[0]] = Uri.UnescapeDataString(pair[1]);
            }

            Album? album = null;
            if (terms.TryGetValue("album.title", out string? albumTitle))
                album = await this._library.FindAlbumAsync(albumTitle, terms.GetValueOrDefault("contributor.name"), cancellationToken);
            return new CatalogItem(itemRef, CatalogKind.Content, lines.Title, lines.Subtitle, image, true, true, album);
        }

        if (item.Type == SearchType)
            return null;
        if (item.HasItems == true)
            return new CatalogItem(itemRef, CatalogKind.Folder, lines.Title, lines.Subtitle, null, item.IsAudio == true, item.IsAudio == true);
        if (item.IsAudio == true)
            return new CatalogItem(itemRef, radio ? CatalogKind.Station : CatalogKind.Content, lines.Title, lines.Subtitle, image, true, true);
        if (item.Type == TextType)
            return new CatalogItem(itemRef, CatalogKind.Section, lines.Title, null, null, false, false);
        return null;
    }

    /// <summary>
    /// The name of <paramref name="item"/> as a title and the line under it, which some services add after a line break
    /// </summary>
    /// <param name="item">An item of a menu</param>
    /// <returns>The title and the line under it, <see langword="null"/> when there is none</returns>
    private static MenuItemLines Lines(LmsMenuItem item)
    {
        string name = item.Name ?? "";
        int lineBreak = name.IndexOf('\n');
        if (lineBreak < 0)
            return new MenuItemLines(name, null);

        string rest = name.Substring(lineBreak + 1).Trim();
        return new MenuItemLines(name.Substring(0, lineBreak), rest.Length > 0 ? rest : null);
    }

    /// <summary>
    /// Logs that the search of the online services failed
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "search of the online services of LMS failed error={Error}")]
    private static partial void LogServiceSearchFailed(ILogger logger, string error);

    #endregion

    #region Nested classes

    /// <summary>
    /// A level or an item of a menu, and whether it is of a catalog of internet radio
    /// </summary>
    /// <param name="Ref">The reference of the level or item</param>
    /// <param name="Radio">Whether it is of a catalog of internet radio</param>
    public sealed record MenuTarget(LmsMenuRef Ref, bool Radio);

    /// <summary>
    /// The name of an item of a menu as a title and the line under it
    /// </summary>
    /// <param name="Title">The title</param>
    /// <param name="Subtitle">The line under it, <see langword="null"/> when there is none</param>
    private sealed record MenuItemLines(string Title, string? Subtitle);

    #endregion
}
