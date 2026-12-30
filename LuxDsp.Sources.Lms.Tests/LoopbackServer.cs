// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace LuxDsp.Sources.Tests;

/// <summary>
/// An in-process web server on a free port of 127.0.0.1 that stands for a music server
/// </summary>
internal sealed class LoopbackServer : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The web application that answers
    /// </summary>
    private readonly WebApplication _app;

    #endregion

    #region Constructor

    /// <summary>
    /// Wraps a started web application
    /// </summary>
    /// <param name="app">The started web application</param>
    private LoopbackServer(WebApplication app)
    {
        this._app = app;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts a server
    /// </summary>
    /// <param name="answer">Answers the requests</param>
    /// <param name="certificate">The certificate of an HTTPS server; <see langword="null"/> for an HTTP one</param>
    /// <returns>The started server</returns>
    public static async Task<LoopbackServer> StartAsync(RequestDelegate answer, X509Certificate2? certificate = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (certificate is not null)
                listen.UseHttps(certificate);
        }));
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        app.UseWebSockets();
        app.Run(answer);
        await app.StartAsync();
        return new LoopbackServer(app);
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

    #region Properties

    /// <summary>
    /// The address of the server
    /// </summary>
    public Uri Address => new Uri(this._app.Urls.Single());

    #endregion
}
