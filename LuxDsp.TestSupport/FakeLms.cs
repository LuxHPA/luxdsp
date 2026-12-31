// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using Microsoft.AspNetCore.Http;
using System.Net;

namespace LuxDsp.TestSupport;

/// <summary>
/// An in-process web server on the loopback that stands for LMS: each test sets the handlers it needs
/// </summary>
internal sealed class FakeLms : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The web server that runs the handlers
    /// </summary>
    private readonly LoopbackServer _web;

    #endregion

    #region Constructor

    /// <summary>
    /// Wraps a started web server
    /// </summary>
    /// <param name="web">The started web server</param>
    /// <param name="server">The address of <paramref name="web"/> with the credentials the clients send</param>
    private FakeLms(LoopbackServer web, WebServer server)
    {
        this._web = web;
        this.Server = server;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts a server on a free port of 127.0.0.1
    /// </summary>
    /// <param name="credentials">The credentials the clients send, or <see langword="null"/> for none</param>
    /// <returns>The started server</returns>
    public static async Task<FakeLms> StartAsync(Credentials? credentials)
    {
        // The routes read the handlers of the instance created once the port is known
        FakeLms? fake = null;
        LoopbackServer web = await LoopbackServer.StartAsync(context => context.Request.Path.Value switch
        {
            "/jsonrpc.js" => fake!.JsonRpc(context),
            "/cometd" => fake!.Cometd(context),
            _ => NotFound(context),
        });
        fake = new FakeLms(web, new WebServer(IPAddress.Loopback.ToString(), (ushort)web.Address.Port, credentials));
        return fake;
    }

    /// <summary>
    /// Stops and releases the web server
    /// </summary>
    public ValueTask DisposeAsync() => this._web.DisposeAsync();

    #endregion

    #region Private methods

    /// <summary>
    /// Answers with 404, the handler of the requests a test does not expect
    /// </summary>
    /// <param name="context">The request</param>
    private static Task NotFound(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The address of the server, with the credentials the clients send
    /// </summary>
    public WebServer Server { get; }

    /// <summary>
    /// Answers <c>POST /jsonrpc.js</c>
    /// </summary>
    public Func<HttpContext, Task> JsonRpc { get; set; } = NotFound;

    /// <summary>
    /// Answers <c>POST /cometd</c>
    /// </summary>
    public Func<HttpContext, Task> Cometd { get; set; } = NotFound;

    #endregion
}
