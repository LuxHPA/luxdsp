// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Globalization;

namespace LuxDsp.Sources.OpenSubsonic.Tests;

/// <summary>
/// A request the server took
/// </summary>
/// <param name="Method">The method</param>
/// <param name="Query">The query of the address</param>
/// <param name="Form">The parameters of the body</param>
internal sealed record SubsonicRequest(string Method, string Query, IFormCollection Form);

/// <summary>
/// A music server with the OpenSubsonic interface: each test sets the answers of the methods it needs
/// </summary>
internal sealed class FakeSubsonic : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The web server that answers
    /// </summary>
    private LoopbackServer _web = null!;

    /// <summary>
    /// The source under test
    /// </summary>
    private IControlSource? _source;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the server and a source of it
    /// </summary>
    /// <param name="musicFolders">The ids of the music libraries chosen, which the server has</param>
    /// <returns>The server</returns>
    public static Task<FakeSubsonic> StartAsync(params string[] musicFolders) => StartAsync(musicFolders, musicFolders);

    /// <summary>
    /// Starts the server and a source of it
    /// </summary>
    /// <param name="musicFolders">The ids of the music libraries chosen</param>
    /// <param name="present">The ids of the music libraries the server has</param>
    /// <returns>The server</returns>
    public static async Task<FakeSubsonic> StartAsync(string[] musicFolders, string[] present)
    {
        FakeSubsonic fake = new FakeSubsonic();
        fake._web = await LoopbackServer.StartAsync(fake.AnswerAsync);
        fake.Settings = new OpenSubsonicSourceSettings(
            new Uri(fake._web.Address, "/music/"), new Credentials("lux", "pässword"), null,
            [.. musicFolders.Select(folder => new MusicFolder(folder, folder))]);
        fake.Answers["getMusicFolders"] = _ =>
            $$"""
            "musicFolders":{"musicFolder":[{{string.Join(',', present.Select(id => $$"""{"id":"{{id}}"}"""))}}]}
            """;
        fake._source = (IControlSource)new OpenSubsonicSourceProvider(NullLogger.Instance).Start(fake.Settings);
        return fake;
    }

    /// <summary>
    /// Waits until the control is connected
    /// </summary>
    public async Task WaitAsync()
    {
        using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (this.Control.State.Current.Value != ControlState.Connected)
            await Task.Delay(5, limit.Token);
    }

    /// <summary>
    /// Connects a player
    /// </summary>
    /// <returns>Its session</returns>
    public Task<Session> ConnectAsync() =>
        this._source!.Attach(new PlayerIdentity("p", "Player", new MacAddress(new byte[6]), true))
            .ConnectAsync(CancellationToken.None);

    /// <summary>
    /// The requests of a method so far
    /// </summary>
    /// <param name="method">The method</param>
    /// <returns>The requests, in order</returns>
    public IReadOnlyList<SubsonicRequest> Of(
        string method) => [.. this.Requests.Where(request => request.Method == method)];

    /// <summary>
    /// The items of a page of a list
    /// </summary>
    /// <param name="total">The items of the list</param>
    /// <param name="offset">The index of the first item, as in the request</param>
    /// <param name="count">Most items, as in the request</param>
    /// <param name="item">The JSON of the item of an index</param>
    /// <returns>The items, separated by commas</returns>
    public static string Page(int total, string? offset, string? count, Func<int, string> item)
    {
        int first = int.Parse(offset!, CultureInfo.InvariantCulture);
        int most = int.Parse(count!, CultureInfo.InvariantCulture);
        return string.Join(',', Enumerable.Range(0, total).Skip(first).Take(most).Select(item));
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await this._source!.DisposeAsync();
        await this._web.DisposeAsync();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Answers a request
    /// </summary>
    /// <param name="context">The request</param>
    private async Task AnswerAsync(HttpContext context)
    {
        string method = context.Request.Path.Value!.Replace("/music/rest/", "");
        SubsonicRequest request = new SubsonicRequest(
            method, context.Request.QueryString.Value ?? "", await context.Request.ReadFormAsync());
        this.Requests.Enqueue(request);
        string body = "\"status\":\"ok\"";
        if (this.Failure is string failure)
            body = "\"status\":\"failed\",\"error\":{" + failure + "}";
        else if (this.Answers.TryGetValue(method, out Func<SubsonicRequest, string>? answer))
            body += "," + answer(request);
        if (this.Total is int total)
            context.Response.Headers["X-Total-Count"] = $"{total}";
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync("{\"subsonic-response\":{" + body + "}}");
    }

    #endregion

    #region Properties

    /// <summary>
    /// The settings of the source
    /// </summary>
    public OpenSubsonicSourceSettings Settings { get; private set; } = null!;

    /// <summary>
    /// The control under test
    /// </summary>
    public IPlayerControl Control => this._source!.Control!;

    /// <summary>
    /// The requests taken, in order
    /// </summary>
    public ConcurrentQueue<SubsonicRequest> Requests { get; } = new ConcurrentQueue<SubsonicRequest>();

    /// <summary>
    /// The part each method answers with, by its name; a method without one answers that it is done
    /// </summary>
    public ConcurrentDictionary<string, Func<SubsonicRequest, string>> Answers { get; } =
        new ConcurrentDictionary<string, Func<SubsonicRequest, string>>();

    /// <summary>
    /// The error every method answers with, if any
    /// </summary>
    public string? Failure { get; set; }

    /// <summary>
    /// The total the lists of albums tell, if any
    /// </summary>
    public int? Total { get; set; }

    #endregion
}
