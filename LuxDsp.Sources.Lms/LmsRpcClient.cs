// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms.Json;
using System.Buffers;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// Sends commands and queries to LMS over the JSON-RPC interface of its web server: <c>slim.request</c> on
/// <c>/jsonrpc.js</c>, each request an array of terms addressed to a player, or to the server with the empty player
/// id. Requests carry the basic authentication of the server when it has credentials.
/// </summary>
/// <remarks>
/// LMS answers a request it cannot run by closing the connection, so such a request fails with an
/// <see cref="HttpRequestException"/> without status code; refused credentials fail with an
/// <see cref="HttpRequestException"/> of status code 401.
/// </remarks>
public sealed class LmsRpcClient
{
    #region Constants

    /// <summary>
    /// The fields of the tracks of a status
    /// </summary>
    public const string StatusTags = "acdelsKtuxy";

    /// <summary>
    /// The player id of the requests to the server
    /// </summary>
    private const string ServerId = "";

    /// <summary>
    /// The player preference of the source of Don't Stop The Music
    /// </summary>
    private const string DontStopTheMusicProvider = "plugin.dontstopthemusic:provider";

    #endregion

    #region Fields

    /// <summary>
    /// The client the requests go through
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// The address of <c>/jsonrpc.js</c>
    /// </summary>
    private readonly Uri _endpoint;

    /// <summary>
    /// The basic authentication, when the server has credentials
    /// </summary>
    private readonly AuthenticationHeaderValue? _authorization;

    /// <summary>
    /// The id of the last request
    /// </summary>
    private int _lastId;

    #endregion

    #region Constructor

    /// <summary>
    /// Sends the requests to <paramref name="server"/> through <paramref name="http"/>
    /// </summary>
    /// <param name="server">The web server of LMS</param>
    /// <param name="http">The client the requests go through; it stays the caller's</param>
    public LmsRpcClient(WebServer server, HttpClient http)
    {
        this._http = http;
        this._endpoint = server.Endpoint("/jsonrpc.js");
        this._authorization = server.Authorization();
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Sends the request <paramref name="terms"/> to <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The player, or the empty string for the server</param>
    /// <param name="terms">The command or query and its parameters, such as <c>["mixer", "volume", "50"]</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The <c>result</c> of the answer; <see cref="JsonValueKind.Null"/> when LMS sends none</returns>
    public async Task<JsonElement> RequestAsync(string playerId, IReadOnlyList<string> terms, CancellationToken cancellationToken = default)
    {
        ArrayBufferWriter<byte> body = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter json = new Utf8JsonWriter(body))
        {
            json.WriteStartObject();
            json.WriteNumber("id", Interlocked.Increment(ref this._lastId));
            json.WriteString("method", "slim.request");
            json.WriteStartArray("params");
            json.WriteStringValue(playerId);
            json.WriteStartArray();
            foreach (string term in terms)
            {
                json.WriteStringValue(term);
            }
            json.WriteEndArray();
            json.WriteEndArray();
            json.WriteEndObject();
        }

        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, this._endpoint);
        request.Headers.Authorization = this._authorization;
        request.Content = new ReadOnlyMemoryContent(body.WrittenMemory);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await this._http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using JsonDocument answer = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return answer.RootElement.TryGetProperty("result", out JsonElement result) ? result.Clone() : JsonElement.Parse("null");
    }

    /// <summary>
    /// The state of <paramref name="playerId"/> and a range of its queue:
    /// <c>status &lt;start&gt; &lt;count&gt; tags:</c><see cref="StatusTags"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="start">Index of the first track of the queue, or <see langword="null"/> (<c>-</c>) for the current one</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The status, with the tracks of the range</returns>
    public Task<LmsPlayerStatus> GetStatusAsync(string playerId, int? start, int count, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(
            playerId,
            new string[] { "status", start.HasValue ? Text(start.Value) : "-", Text(count), $"tags:{StatusTags}" },
            LmsJsonContext.Default.LmsPlayerStatus,
            cancellationToken);
    }

    /// <summary>
    /// Starts playing: <c>play</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task PlayAsync(string playerId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "play" }, cancellationToken);
    }

    /// <summary>
    /// Pauses or resumes: <c>pause 1|0</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="paused">Whether the player pauses</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task PauseAsync(string playerId, bool paused, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "pause", paused ? "1" : "0" }, cancellationToken);
    }

    /// <summary>
    /// Stops: <c>stop</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task StopAsync(string playerId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "stop" }, cancellationToken);
    }

    /// <summary>
    /// Plays the track of the queue at <paramref name="index"/>: <c>playlist index &lt;index&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="index">Index of the track in the queue</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task PlayIndexAsync(string playerId, int index, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "index", Text(index) }, cancellationToken);
    }

    /// <summary>
    /// Plays the next track: <c>playlist index +1</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task NextAsync(string playerId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "index", "+1" }, cancellationToken);
    }

    /// <summary>
    /// Plays the previous track: <c>playlist index -1</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task PreviousAsync(string playerId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "index", "-1" }, cancellationToken);
    }

    /// <summary>
    /// Moves to <paramref name="seconds"/> in the current track: <c>time &lt;seconds&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="seconds">The position, in seconds from the start of the track</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task SeekAsync(string playerId, double seconds, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "time", Text(seconds) }, cancellationToken);
    }

    /// <summary>
    /// Sets the shuffle mode: <c>playlist shuffle 0|1|2</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="shuffle">The mode</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task SetShuffleAsync(string playerId, LmsShuffle shuffle, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "shuffle", Text((int)shuffle) }, cancellationToken);
    }

    /// <summary>
    /// Sets the repeat mode: <c>playlist repeat 0|1|2</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="repeat">The mode</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task SetRepeatAsync(string playerId, LmsRepeat repeat, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "repeat", Text((int)repeat) }, cancellationToken);
    }

    /// <summary>
    /// Sets the volume: <c>mixer volume &lt;volume&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task SetVolumeAsync(string playerId, double volume, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "mixer", "volume", Text(volume) }, cancellationToken);
    }

    /// <summary>
    /// Changes the volume by <paramref name="delta"/>: <c>mixer volume +&lt;delta&gt;|-&lt;delta&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="delta">The change, positive or negative</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task ChangeVolumeAsync(string playerId, double delta, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "mixer", "volume", delta >= 0 ? $"+{Text(delta)}" : Text(delta) }, cancellationToken);
    }

    /// <summary>
    /// Mutes or unmutes: <c>mixer muting 1|0</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="muted">Whether the player is muted</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task SetMutingAsync(string playerId, bool muted, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "mixer", "muting", muted ? "1" : "0" }, cancellationToken);
    }

    /// <summary>
    /// Moves a track of the queue: <c>playlist move &lt;from&gt; &lt;to&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="from">Index of the track</param>
    /// <param name="to">Index the track moves to</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task MoveInQueueAsync(string playerId, int from, int to, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "move", Text(from), Text(to) }, cancellationToken);
    }

    /// <summary>
    /// Removes a track from the queue: <c>playlist delete &lt;index&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="index">Index of the track</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task DeleteFromQueueAsync(string playerId, int index, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "delete", Text(index) }, cancellationToken);
    }

    /// <summary>
    /// Empties the queue, the current track included: <c>playlist clear</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task ClearQueueAsync(string playerId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playlist", "clear" }, cancellationToken);
    }

    /// <summary>
    /// Saves the queue as a playlist: <c>playlist save &lt;name&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name of the playlist</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The id of the playlist</returns>
    public async Task<string?> SaveQueueAsync(string playerId, string name, CancellationToken cancellationToken = default)
    {
        LmsSavedQueue saved = await this.QueryAsync(playerId, new string[] { "playlist", "save", name }, LmsJsonContext.Default.LmsSavedQueue, cancellationToken);
        return saved.PlaylistId;
    }

    /// <summary>
    /// Loads, inserts or adds the tracks <paramref name="selection"/> selects:
    /// <c>playlistcontrol cmd:load|insert|add &lt;key&gt;:&lt;value&gt;…</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="command">What happens to the tracks</param>
    /// <param name="selection">The selection, such as <c>album_id</c>, <c>track_id</c> or <c>playlist_id</c> with its value</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The number of tracks</returns>
    public async Task<int?> PlaylistControlAsync(string playerId, LmsPlaylistControl command, IEnumerable<KeyValuePair<string, string>> selection, CancellationToken cancellationToken = default)
    {
        List<string> terms = new List<string>();
        terms.Add("playlistcontrol");
        terms.Add(command switch
        {
            LmsPlaylistControl.Load => "cmd:load",
            LmsPlaylistControl.Insert => "cmd:insert",
            LmsPlaylistControl.Add => "cmd:add",
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        });
        foreach (KeyValuePair<string, string> term in selection)
        {
            terms.Add($"{term.Key}:{term.Value}");
        }

        LmsCountResult result = await this.QueryAsync(playerId, terms, LmsJsonContext.Default.LmsCountResult, cancellationToken);
        return result.Count;
    }

    /// <summary>
    /// The online services and apps of the server: <c>apps &lt;start&gt; &lt;count&gt;</c>
    /// </summary>
    /// <param name="start">Index of the first entry</param>
    /// <param name="count">Most entries returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the services and apps</returns>
    public Task<LmsCatalogList> GetAppsAsync(int start, int count, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, new string[] { "apps", Text(start), Text(count) }, LmsJsonContext.Default.LmsCatalogList, cancellationToken);
    }

    /// <summary>
    /// The catalogs of internet radio of the server, a page of <see cref="LmsCalls.MaxPage"/> from the first:
    /// <c>radios 0 &lt;count&gt;</c>
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The catalogs of internet radio</returns>
    public Task<LmsCatalogList> GetRadiosAsync(CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, new string[] { "radios", "0", Text(LmsCalls.MaxPage) }, LmsJsonContext.Default.LmsCatalogList, cancellationToken);
    }

    /// <summary>
    /// A level of the menu <paramref name="menu"/> read with full ids:
    /// <c>&lt;menu&gt; items &lt;start&gt; &lt;count&gt; &lt;parameters&gt;</c>, such as <c>favorites items 0 50</c> or
    /// <c>globalsearch items 0 50 search:&lt;text&gt;</c>, and <c>item_id:&lt;id&gt;</c> for a level below the top
    /// </summary>
    /// <param name="playerId">The player the menu is for</param>
    /// <param name="menu">The command of the menu, such as <c>favorites</c> or <c>globalsearch</c></param>
    /// <param name="parameters">The <c>key:value</c> terms of the level</param>
    /// <param name="start">Index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The items of the level</returns>
    public Task<LmsMenuLevel> GetMenuAsync(string playerId, string menu, IReadOnlyList<string> parameters, int start, int count, CancellationToken cancellationToken = default)
    {
        List<string> terms = new List<string> { menu, "items", Text(start), Text(count) };
        terms.AddRange(parameters);
        return this.QueryAsync(playerId, terms, LmsJsonContext.Default.LmsMenuLevel, cancellationToken);
    }

    /// <summary>
    /// Plays, inserts or adds an item of the menu <paramref name="menu"/>:
    /// <c>&lt;menu&gt; playlist play|insert|add item_id:&lt;id&gt;</c>. With <paramref name="followingToo"/> the
    /// item plays with the items after it in its level, as touching it on a Squeezebox does
    /// (<c>touchToPlay:1</c>, where the player plays a whole album from a track).
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="menu">The command of the menu</param>
    /// <param name="command">What happens to the item</param>
    /// <param name="itemId">The id of the item</param>
    /// <param name="followingToo">The items after it play too</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The <c>result</c> of the answer</returns>
    public Task<JsonElement> PlayMenuItemAsync(string playerId, string menu, LmsPlaylistControl command, string itemId, bool followingToo, CancellationToken cancellationToken = default)
    {
        List<string> terms = new List<string>();
        terms.Add(menu);
        terms.Add("playlist");
        terms.Add(command switch
        {
            LmsPlaylistControl.Load => "play",
            LmsPlaylistControl.Insert => "insert",
            LmsPlaylistControl.Add => "add",
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        });
        terms.Add($"item_id:{itemId}");
        if (followingToo)
            terms.Add("touchToPlay:1");

        return this.RequestAsync(playerId, terms, cancellationToken);
    }

    /// <summary>
    /// The texts of <paramref name="tokens"/> in the language of the server: <c>getstring &lt;token&gt;,…</c>
    /// </summary>
    /// <param name="tokens">The tokens of the strings of LMS and of its plugins, such as <c>ARTISTS</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The text of each token</returns>
    public async Task<IReadOnlyDictionary<string, string>> GetStringsAsync(IReadOnlyList<string> tokens, CancellationToken cancellationToken = default)
    {
        JsonElement result = await this.RequestAsync(ServerId, new string[] { "getstring", string.Join(',', tokens) }, cancellationToken);
        Dictionary<string, string> texts = new Dictionary<string, string>();
        if (result.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in result.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    texts[property.Name] = property.Value.GetString()!;
            }
        }
        return texts;
    }

    /// <summary>
    /// The saved playlists <paramref name="filters"/> select, such as <c>search:&lt;text&gt;</c>:
    /// <c>playlists &lt;start&gt; &lt;count&gt; &lt;filters&gt; tags:&lt;tags&gt;</c>
    /// </summary>
    /// <param name="start">Index of the first playlist</param>
    /// <param name="count">Most playlists returned</param>
    /// <param name="filters">The <c>key:value</c> terms that select the playlists</param>
    /// <param name="tags">The tags of the fields of each playlist, such as <c>ux</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the playlists</returns>
    public Task<LmsSavedPlaylistList> GetPlaylistsAsync(int start, int count, IReadOnlyList<string> filters, string tags, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, LibraryTerms("playlists", start, count, filters, tags), LmsJsonContext.Default.LmsSavedPlaylistList, cancellationToken);
    }

    /// <summary>
    /// The tracks of a saved playlist:
    /// <c>playlists tracks &lt;start&gt; &lt;count&gt; playlist_id:&lt;id&gt; tags:&lt;tags&gt;</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="start">Index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="tags">The tags of the fields of each track</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the tracks of the playlist</returns>
    public Task<LmsPlaylistTrackList> GetPlaylistTracksAsync(string playlistId, int start, int count, string tags, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(
            ServerId,
            new string[] { "playlists", "tracks", Text(start), Text(count), $"playlist_id:{playlistId}", $"tags:{tags}" },
            LmsJsonContext.Default.LmsPlaylistTrackList,
            cancellationToken);
    }

    /// <summary>
    /// Creates an empty playlist: <c>playlists new name:&lt;name&gt;</c>
    /// </summary>
    /// <param name="name">The name of the playlist</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The id of the new playlist, and of the one that already has <paramref name="name"/> when there is one</returns>
    public Task<LmsPlaylistNaming> CreatePlaylistAsync(string name, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, new string[] { "playlists", "new", $"name:{name}" }, LmsJsonContext.Default.LmsPlaylistNaming, cancellationToken);
    }

    /// <summary>
    /// Renames a playlist: <c>playlists rename playlist_id:&lt;id&gt; newname:&lt;name&gt;</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="newName">Its new name</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The id of the renamed playlist, and of the one that already has <paramref name="newName"/> when there is one</returns>
    public Task<LmsPlaylistNaming> RenamePlaylistAsync(string playlistId, string newName, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(
            ServerId,
            new string[] { "playlists", "rename", $"playlist_id:{playlistId}", $"newname:{newName}" },
            LmsJsonContext.Default.LmsPlaylistNaming,
            cancellationToken);
    }

    /// <summary>
    /// Tells what renaming a playlist would overwrite, and changes nothing:
    /// <c>playlists rename playlist_id:&lt;id&gt; newname:&lt;name&gt; dry_run:1</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="newName">The new name</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The id of the playlist that already has <paramref name="newName"/> when there is one</returns>
    public Task<LmsPlaylistNaming> TryPlaylistNameAsync(string playlistId, string newName, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(
            ServerId,
            new string[] { "playlists", "rename", $"playlist_id:{playlistId}", $"newname:{newName}", "dry_run:1" },
            LmsJsonContext.Default.LmsPlaylistNaming,
            cancellationToken);
    }

    /// <summary>
    /// Deletes a playlist: <c>playlists delete playlist_id:&lt;id&gt;</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task DeletePlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(ServerId, new string[] { "playlists", "delete", $"playlist_id:{playlistId}" }, cancellationToken);
    }

    /// <summary>
    /// Moves a track of a playlist:
    /// <c>playlists edit cmd:move playlist_id:&lt;id&gt; index:&lt;index&gt; toindex:&lt;to&gt;</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="index">Index of the track</param>
    /// <param name="toIndex">Index the track moves to</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task MovePlaylistTrackAsync(string playlistId, int index, int toIndex, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(
            ServerId,
            new string[] { "playlists", "edit", "cmd:move", $"playlist_id:{playlistId}", $"index:{Text(index)}", $"toindex:{Text(toIndex)}" },
            cancellationToken);
    }

    /// <summary>
    /// Adds a track at the end of a playlist, which LMS skips when the playlist already has it:
    /// <c>playlists edit cmd:add playlist_id:&lt;id&gt; url:&lt;url&gt;</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="url">The address of the track</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task AddPlaylistTrackAsync(string playlistId, string url, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(ServerId, new string[] { "playlists", "edit", "cmd:add", $"playlist_id:{playlistId}", $"url:{url}" }, cancellationToken);
    }

    /// <summary>
    /// Removes a track from a playlist: <c>playlists edit cmd:delete playlist_id:&lt;id&gt; index:&lt;index&gt;</c>
    /// </summary>
    /// <param name="playlistId">The playlist</param>
    /// <param name="index">Index of the track</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task DeletePlaylistTrackAsync(string playlistId, int index, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(ServerId, new string[] { "playlists", "edit", "cmd:delete", $"playlist_id:{playlistId}", $"index:{Text(index)}" }, cancellationToken);
    }

    /// <summary>
    /// Adds a track as a favorite at the end of the top level:
    /// <c>favorites add url:&lt;url&gt; title:&lt;title&gt; type:audio</c>
    /// </summary>
    /// <param name="url">The address of the track</param>
    /// <param name="title">Its title</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task AddFavoriteAsync(string url, string title, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(ServerId, new string[] { "favorites", "add", $"url:{url}", $"title:{title}", "type:audio" }, cancellationToken);
    }

    /// <summary>
    /// Removes a favorite: <c>favorites delete item_id:&lt;id&gt;</c>
    /// </summary>
    /// <param name="itemId">The id of the favorite, such as <c>3</c> or <c>2.1</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task DeleteFavoriteAsync(string itemId, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(ServerId, new string[] { "favorites", "delete", $"item_id:{itemId}" }, cancellationToken);
    }

    /// <summary>
    /// Whether a track or an address is a favorite: <c>favorites exists &lt;id|url&gt;</c>
    /// </summary>
    /// <param name="trackIdOrUrl">The id of a track of the library, or an address</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>Whether it is a favorite, and its index when it is</returns>
    public Task<LmsFavoriteMatch> FindFavoriteAsync(string trackIdOrUrl, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, new string[] { "favorites", "exists", trackIdOrUrl }, LmsJsonContext.Default.LmsFavoriteMatch, cancellationToken);
    }

    /// <summary>
    /// The artists of the library: <c>artists &lt;start&gt; &lt;count&gt; [&lt;filter&gt;…]</c>, with filters such as
    /// <c>artist_id:&lt;id&gt;</c>
    /// </summary>
    /// <param name="start">Index of the first artist</param>
    /// <param name="count">Most artists returned</param>
    /// <param name="filters">The <c>key:value</c> terms that select the artists</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the artists</returns>
    public Task<LmsArtistList> GetArtistsAsync(int start, int count, IReadOnlyList<string> filters, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, LibraryTerms("artists", start, count, filters, null), LmsJsonContext.Default.LmsArtistList, cancellationToken);
    }

    /// <summary>
    /// The albums of the library: <c>albums &lt;start&gt; &lt;count&gt; [&lt;filter&gt;…] tags:&lt;tags&gt;</c>, with
    /// filters such as <c>artist_id:&lt;id&gt;</c>, <c>genre_id:&lt;id&gt;</c>, <c>album_id:&lt;id&gt;</c> or
    /// <c>sort:new</c>
    /// </summary>
    /// <param name="start">Index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="filters">The <c>key:value</c> terms that select and order the albums</param>
    /// <param name="tags">The tags of the fields of each album, such as <c>aajlyKS</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the albums</returns>
    public Task<LmsAlbumList> GetAlbumsAsync(int start, int count, IReadOnlyList<string> filters, string tags, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, LibraryTerms("albums", start, count, filters, tags), LmsJsonContext.Default.LmsAlbumList, cancellationToken);
    }

    /// <summary>
    /// The tracks of the library: <c>tracks &lt;start&gt; &lt;count&gt; [&lt;filter&gt;…] tags:&lt;tags&gt;</c>, with
    /// filters such as <c>album_id:&lt;id&gt;</c> and <c>sort:tracknum</c>
    /// </summary>
    /// <param name="start">Index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="filters">The <c>key:value</c> terms that select and order the tracks</param>
    /// <param name="tags">The tags of the fields of each track, such as <c>acdlt</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the tracks</returns>
    public Task<LmsTrackList> GetTracksAsync(int start, int count, IReadOnlyList<string> filters, string tags, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, LibraryTerms("tracks", start, count, filters, tags), LmsJsonContext.Default.LmsTrackList, cancellationToken);
    }

    /// <summary>
    /// The genres of the library: <c>genres &lt;start&gt; &lt;count&gt; [&lt;filter&gt;…]</c>, with filters such as
    /// <c>genre_id:&lt;id&gt;</c>
    /// </summary>
    /// <param name="start">Index of the first genre</param>
    /// <param name="count">Most genres returned</param>
    /// <param name="filters">The <c>key:value</c> terms that select the genres</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page of the genres</returns>
    public Task<LmsGenreList> GetGenresAsync(int start, int count, IReadOnlyList<string> filters, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, LibraryTerms("genres", start, count, filters, null), LmsJsonContext.Default.LmsGenreList, cancellationToken);
    }

    /// <summary>
    /// The index of a list of the library: <c>&lt;command&gt; 0 0 [&lt;filter&gt;…] tags:ZZ</c>, which answers only the
    /// count of the items each first character of their sort key starts
    /// </summary>
    /// <param name="command">The query of the list: <c>artists</c>, <c>albums</c> or <c>genres</c></param>
    /// <param name="filters">The <c>key:value</c> terms that select and order the items, as for the list</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The count of the items for each first character</returns>
    public Task<LmsIndexList> GetIndexAsync(string command, IReadOnlyList<string> filters, CancellationToken cancellationToken = default)
    {
        return this.QueryAsync(ServerId, LibraryTerms(command, 0, 0, filters, "ZZ"), LmsJsonContext.Default.LmsIndexList, cancellationToken);
    }

    /// <summary>
    /// The source of the tracks that Don't Stop The Music adds when the queue ends:
    /// <c>playerpref plugin.dontstopthemusic:provider ?</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The source, or <see langword="null"/> when it is off (<c>0</c> or empty)</returns>
    public async Task<string?> GetDontStopTheMusicProviderAsync(string playerId, CancellationToken cancellationToken = default)
    {
        LmsPreferenceValue preference = await this.QueryAsync(playerId, new string[] { "playerpref", DontStopTheMusicProvider, "?" }, LmsJsonContext.Default.LmsPreferenceValue, cancellationToken);
        string? provider = preference.Value;
        return !string.IsNullOrEmpty(provider) && provider != "0" ? provider : null;
    }

    /// <summary>
    /// Sets the source of Don't Stop The Music, or turns it off:
    /// <c>playerpref plugin.dontstopthemusic:provider &lt;provider|0&gt;</c>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="provider">The source, or <see langword="null"/> to turn it off</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public Task SetDontStopTheMusicProviderAsync(string playerId, string? provider, CancellationToken cancellationToken = default)
    {
        return this.RequestAsync(playerId, new string[] { "playerpref", DontStopTheMusicProvider, provider ?? "0" }, cancellationToken);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Sends <paramref name="terms"/> to <paramref name="playerId"/> and reads the result as <typeparamref name="T"/>
    /// </summary>
    /// <typeparam name="T">The type of the result</typeparam>
    /// <param name="playerId">The player, or the empty string for the server</param>
    /// <param name="terms">The query and its parameters</param>
    /// <param name="type">The JSON contract of the result</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The result</returns>
    /// <exception cref="InvalidDataException">LMS answered without a result</exception>
    private async Task<T> QueryAsync<T>(string playerId, IReadOnlyList<string> terms, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        JsonElement result = await this.RequestAsync(playerId, terms, cancellationToken);
        return result.Deserialize(type) ?? throw new InvalidDataException($"LMS answered {terms[0]} without a result");
    }

    /// <summary>
    /// The terms of a query of the database of LMS:
    /// <c>&lt;command&gt; &lt;start&gt; &lt;count&gt; [&lt;filter&gt;…] [tags:&lt;tags&gt;]</c>
    /// </summary>
    /// <param name="command">The query, such as <c>albums</c></param>
    /// <param name="start">Index of the first entry</param>
    /// <param name="count">Most entries returned</param>
    /// <param name="filters">The <c>key:value</c> terms that select and order the entries</param>
    /// <param name="tags">The tags of the fields of each entry, or <see langword="null"/> for a query without tags</param>
    /// <returns>The terms</returns>
    private static List<string> LibraryTerms(string command, int start, int count, IReadOnlyList<string> filters, string? tags)
    {
        List<string> terms = new List<string>(filters.Count + 4) { command, Text(start), Text(count) };
        terms.AddRange(filters);
        if (tags is not null)
            terms.Add($"tags:{tags}");

        return terms;
    }

    /// <summary>
    /// <paramref name="value"/> as a term
    /// </summary>
    /// <param name="value">The number</param>
    /// <returns>The term</returns>
    private static string Text(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// <paramref name="value"/> as a term, in its shortest exact form
    /// </summary>
    /// <param name="value">The number</param>
    /// <returns>The term</returns>
    private static string Text(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    #endregion
}
