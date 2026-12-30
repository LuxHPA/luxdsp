// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace LuxDsp.Sources.Tests;

/// <summary>
/// A request with its parameters in the address
/// </summary>
/// <param name="Path">The method and the path, such as <c>GET Items</c></param>
/// <param name="Query">The parameters of the address</param>
/// <param name="Headers">The headers</param>
/// <param name="Body">The body</param>
internal sealed record RestRequest(string Path, IQueryCollection Query, IHeaderDictionary Headers, string Body)
    : ServerRequest(Path);

/// <summary>
/// A music server that takes the parameters in the address and answers with a status and JSON
/// </summary>
internal abstract class FakeRestServer : FakeMusicServer<RestRequest>
{
    #region Constants

    /// <summary>
    /// The path the server is under
    /// </summary>
    public const string Under = "/music/";

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task AnswerAsync(HttpContext context)
    {
        using StreamReader body = new StreamReader(context.Request.Body);
        RestRequest request = new RestRequest(
            $"{context.Request.Method} {context.Request.Path.Value!.Replace(Under, "")}",
            context.Request.Query,
            // The web server clears the headers for the next request
            new HeaderDictionary(new Dictionary<string, StringValues>(context.Request.Headers)),
            await body.ReadToEndAsync());
        this.Requests.Enqueue(request);
        if (context.WebSockets.IsWebSocketRequest)
        {
            await this.TakeSocketAsync(context);
            return;
        }

        if (this.Refusal(request) is int refusal)
        {
            context.Response.StatusCode = refusal;
            return;
        }

        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(
            this.Answers.TryGetValue(request.Path, out Func<RestRequest, string>? answer)
                ? answer(request)
                : this.Done);
    }

    /// <summary>
    /// Takes a web socket the control opens
    /// </summary>
    /// <param name="context">The request</param>
    protected virtual Task TakeSocketAsync(HttpContext context) => Task.CompletedTask;

    #endregion

    #region Properties

    /// <summary>
    /// The status a request is refused with, if any
    /// </summary>
    public Func<RestRequest, int?> Refusal { get; set; } = _ => null;

    /// <summary>
    /// What a path without an answer of its own answers with
    /// </summary>
    protected virtual string Done => "{}";

    #endregion
}
