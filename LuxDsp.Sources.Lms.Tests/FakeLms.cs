using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// An in-process web server on the loopback that stands for LMS: each test sets the handlers it needs
/// </summary>
internal sealed class FakeLms : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The web application that serves the handlers
    /// </summary>
    private readonly WebApplication _app;

    #endregion

    #region Constructor

    /// <summary>
    /// Wraps a started web application
    /// </summary>
    /// <param name="app">The started web application</param>
    /// <param name="server">The address of <paramref name="app"/> with the credentials the clients send</param>
    private FakeLms(WebApplication app, WebServer server)
    {
        this._app = app;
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
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();

        // The routes read the handlers of the instance created once the port is known
        FakeLms? fake = null;
        app.MapPost("/jsonrpc.js", context => fake!.JsonRpc(context));
        app.MapPost("/cometd", context => fake!.Cometd(context));
        app.MapGet("/{**path}", context => fake!.Files(context));
        await app.StartAsync();

        int port = new Uri(app.Urls.Single()).Port;
        fake = new FakeLms(app, new WebServer(IPAddress.Loopback.ToString(), (ushort)port, credentials));
        return fake;
    }

    /// <summary>
    /// Stops and releases the web application
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await this._app.StopAsync();
        await this._app.DisposeAsync();
    }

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

    /// <summary>
    /// Answers <c>GET</c> of any other path, such as the images
    /// </summary>
    public Func<HttpContext, Task> Files { get; set; } = NotFound;

    #endregion
}
