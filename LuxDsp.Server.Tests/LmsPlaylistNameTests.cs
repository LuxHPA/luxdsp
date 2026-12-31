// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Live;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.Lms.Tests;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Api.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The names of the playlists of LMS through the routes of the control: LMS overwrites the playlist with the name, so
/// the name of another one is refused before anything is written
/// </summary>
public sealed class LmsPlaylistNameTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player Studio of the fixtures
    /// </summary>
    private const string Studio = "02:00:00:00:00:01";

    #endregion

    #region Fields

    /// <summary>
    /// The database of the settings
    /// </summary>
    private readonly TemporaryDatabase _database = new TemporaryDatabase();

    /// <summary>
    /// The terms of the requests to the fake server, in their order
    /// </summary>
    private readonly ConcurrentQueue<string[]> _requests = new ConcurrentQueue<string[]>();

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The source under test
    /// </summary>
    private ISource _source = null!;

    /// <summary>
    /// The routes of the control
    /// </summary>
    private WebApplication _app = null!;

    /// <summary>
    /// The client of the routes
    /// </summary>
    private HttpClient _client = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server and the routes of a source of it, with Studio as a player
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(null);
        this._lms.Cometd = new FakeCometd().HandleAsync;
        this._lms.JsonRpc = async context =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
            string[] terms = [.. body.RootElement.GetProperty("params")[1].EnumerateArray().Select(term => term.ToString())];
            this._requests.Enqueue(terms);
            await context.Response.WriteAsync(Answer(terms));
        };

        SettingsStore settings = await this._database.LoadSettingsAsync();
        WebServer server = this._lms.Server;
        await settings.UpdateAsync(current => current with
        {
            Source = new LmsSourceSettings(server.Host, new SlimProtoSettings(1), new LmsControlSettings(server.Port, null)),
        });
        SourceHost host = new SourceHost(
            [new LmsSourceProvider(new SlimProtoTransport(NullLogger.Instance), new MemoryRadioSources(), NullLogger.Instance)],
            settings,
            NullLogger<SourceHost>.Instance);
        this._source = host.Active!;
        this._source.Attach(new PlayerIdentity("studio", "Studio", new MacAddress([0x02, 0, 0, 0, 0, 0x01]), false));

        this._app = await LoopbackApi.StartAsync(
            services => services.AddSingleton(host).AddSingleton(settings).AddSingleton<PlayerFeed>()
                .AddSingleton<SourceApis>().AddSingleton<ImageCache>(),
            (api, _) => PlayerControlEndpoints.Map(api));
        this._client = new HttpClient { BaseAddress = new Uri($"{this._app.Urls.Single()}/api/") };
        IPlayerControl control = host.Control!;
        while (control.Players.Current.Value.Count == 0)
            await control.Players.ChangedSince(control.Players.Current.Version).WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// Stops the routes, the source and the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        this._client.Dispose();
        await this._app.DisposeAsync();
        await this._source.DisposeAsync();
        await this._lms.DisposeAsync();
        this._database.Dispose();
    }

    /// <summary>
    /// The queue, a new playlist and a renamed one are refused the name of another playlist, and LMS writes nothing
    /// </summary>
    [Fact]
    public async Task ATakenNameWritesNothing()
    {
        await this.RefusedAsync<M.PlayerCommand>($"player/{Studio}/command", new M.PlayerCommand.SaveQueue("Taken"));
        await this.RefusedAsync("playlists", new M.NewPlaylist("Taken"));
        await this.RefusedAsync<M.PlaylistEdit>("playlists/playlist_id:12/edit", new M.PlaylistEdit.Rename("Taken"));

        Assert.DoesNotContain(this._requests, IsWrite);
    }

    /// <summary>
    /// The queue is saved with a free name
    /// </summary>
    [Fact]
    public async Task AFreeNameSavesTheQueue()
    {
        using HttpResponseMessage response = await this.SendAsync<M.PlayerCommand>(
            $"player/{Studio}/command", new M.PlayerCommand.SaveQueue("Free"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(new string[] { "playlist", "save", "Free" }, Assert.Single(this._requests, IsWrite));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The answer of the fake server: two playlists, the first with the name <c>Taken</c>
    /// </summary>
    /// <param name="terms">The terms of the request</param>
    /// <returns>The answer as JSON</returns>
    private static string Answer(string[] terms) => terms[0] switch
    {
        "playlists" when terms.Contains("newname:Taken") => """{"result":{"overwritten_playlist_id":11}}""",
        "playlists" when terms[1] == "0" =>
            """{"result":{"count":2,"playlists_loop":[{"id":11,"playlist":"Taken"},{"id":12,"playlist":"Jazz"}]}}""",
        _ => """{"result":{}}""",
    };

    /// <summary>
    /// Whether a request writes a playlist
    /// </summary>
    /// <param name="terms">The terms of the request</param>
    /// <returns><see langword="true"/> when it does</returns>
    private static bool IsWrite(string[] terms) =>
        terms is ["playlist", "save", ..] || (terms is ["playlists", "new" or "rename", ..] && !terms.Contains("dry_run:1"));

    /// <summary>
    /// Sends a change whose name is taken
    /// </summary>
    /// <typeparam name="T">The body the route takes</typeparam>
    /// <param name="path">The route</param>
    /// <param name="body">The change</param>
    private async Task RefusedAsync<T>(string path, T body)
    {
        using HttpResponseMessage response = await this.SendAsync(path, body);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        string text = await response.Content.ReadAsStringAsync();
        Assert.Equal("playlist_exists", JsonSerializer.Deserialize(text, ApiJsonContext.Relaxed.ErrorEnvelope)!.Error.Code);
    }

    /// <summary>
    /// Sends a change
    /// </summary>
    /// <typeparam name="T">The body the route takes</typeparam>
    /// <param name="path">The route</param>
    /// <param name="body">The change</param>
    /// <returns>The answer</returns>
    private Task<HttpResponseMessage> SendAsync<T>(string path, T body) =>
        this._client.PostAsync(path, JsonContent.Create(body, ApiJsonContext.Relaxed.Options.GetTypeInfo(typeof(T))));

    #endregion
}
