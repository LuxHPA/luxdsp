// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace LuxDsp.Sources.Jellyfin.Tests;

/// <summary>
/// A request the server took
/// </summary>
/// <param name="Path">The method and the path, such as <c>GET Items</c></param>
/// <param name="Query">The parameters of the address</param>
/// <param name="Authorization">The header with the token</param>
/// <param name="Body">The body</param>
internal sealed record JellyfinRequest(string Path, IQueryCollection Query, string Authorization, string Body);

/// <summary>
/// A Jellyfin server: each test sets the answers it needs
/// </summary>
internal sealed class FakeJellyfin : FakeMusicServer
{
    #region Constants

    /// <summary>
    /// The token of the user
    /// </summary>
    public const string Token = "0123456789abcdef";

    #endregion

    #region Fields

    /// <summary>
    /// The web socket of the control, once it is open
    /// </summary>
    private volatile WebSocket? _socket;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the server and a source of it
    /// </summary>
    /// <param name="musicFolders">The ids of the music libraries chosen</param>
    /// <returns>The server</returns>
    public static async Task<FakeJellyfin> StartAsync(params string[] musicFolders)
    {
        FakeJellyfin fake = new FakeJellyfin();
        await fake.StartAsync(address =>
        {
            fake.Settings = new JellyfinSourceSettings(
                new JellyfinServer(new Uri(address, "/jelly/"), null, "lux"),
                new JellyfinLogin("user", "User", Token),
                [.. musicFolders.Select(id => new MusicFolder(id, id))]);
            return new JellyfinSourceProvider(NullLogger.Instance).Start(fake.Settings);
        });
        return fake;
    }

    /// <summary>
    /// The requests of a path so far
    /// </summary>
    /// <param name="path">The method and the path</param>
    /// <returns>The requests, in order</returns>
    public IReadOnlyList<JellyfinRequest> Of(string path) =>
        [.. this.Requests.Where(request => request.Path == path)];

    /// <summary>
    /// Sends a message on the web socket
    /// </summary>
    /// <param name="message">The JSON of the message</param>
    public Task TellAsync(string message) => this._socket!.SendAsync(
        Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>
    /// The JSON of a page of a list
    /// </summary>
    /// <param name="request">The request, with the page</param>
    /// <param name="total">The items of the list</param>
    /// <param name="item">The JSON of the item of an index</param>
    /// <returns>The page</returns>
    public static string List(JellyfinRequest request, int total, Func<int, string> item)
    {
        string items = Page(total, request.Query["startIndex"], request.Query["limit"], item);
        return $$"""{"TotalRecordCount":{{total}},"Items":[{{items}}]}""";
    }

    /// <summary>
    /// The id of an item, in the form of the server
    /// </summary>
    /// <param name="number">The number of the item</param>
    /// <returns>The id</returns>
    public static string Id(int number) => new Guid(number, 0, 0, new byte[8]).ToString("N");

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task AnswerAsync(HttpContext context)
    {
        using StreamReader body = new StreamReader(context.Request.Body);
        JellyfinRequest request = new JellyfinRequest(
            $"{context.Request.Method} {context.Request.Path.Value!.Replace("/jelly/", "")}",
            context.Request.Query,
            $"{context.Request.Headers.Authorization}",
            await body.ReadToEndAsync());
        this.Requests.Enqueue(request);
        if (context.WebSockets.IsWebSocketRequest)
        {
            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            this._socket = socket;
            // The control drops the connection when it ends
            await Task.WhenAny(Task.Delay(Timeout.Infinite, context.RequestAborted));
            return;
        }

        if (request.Path != "GET System/Info/Public" && this.Refusal is int refusal)
        {
            context.Response.StatusCode = refusal;
            return;
        }

        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(
            this.Answers.TryGetValue(request.Path, out Func<JellyfinRequest, string>? answer) ? answer(request) : "{}");
    }

    #endregion

    #region Properties

    /// <summary>
    /// The settings of the source
    /// </summary>
    public JellyfinSourceSettings Settings { get; private set; } = null!;

    /// <summary>
    /// The requests taken, in order
    /// </summary>
    public ConcurrentQueue<JellyfinRequest> Requests { get; } = new ConcurrentQueue<JellyfinRequest>();

    /// <summary>
    /// The JSON each path answers with; a path without one answers that it is done
    /// </summary>
    public ConcurrentDictionary<string, Func<JellyfinRequest, string>> Answers { get; } =
        new ConcurrentDictionary<string, Func<JellyfinRequest, string>>
        {
            ["GET System/Info/Public"] = _ => """{"ProductName":"Jellyfin Server","Version":"12.4.0"}""",
            ["GET Items"] = _ => """{"TotalRecordCount":0,"Items":[]}""",
        };

    /// <summary>
    /// The status every request of the user is refused with, if any
    /// </summary>
    public int? Refusal { get; set; }

    #endregion
}
