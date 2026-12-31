// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Server.Tests;

/// <summary>
/// Routes of the API on a free port of 127.0.0.1, with the errors of the API
/// </summary>
internal static class LoopbackApi
{
    #region Public methods

    /// <summary>
    /// Starts a server of some routes below <c>/api</c>
    /// </summary>
    /// <param name="register">Registers the services the routes take</param>
    /// <param name="map">Maps the routes on their group, with the services</param>
    /// <returns>The started server</returns>
    public static async Task<WebApplication> StartAsync(
        Action<IServiceCollection> register, Action<RouteGroupBuilder, IServiceProvider> map)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        register(builder.Services);
        WebApplication app = builder.Build();
        app.UseRouting();
        app.UseMiddleware<ApiErrorMiddleware>();
        map(app.MapGroup("/api"), app.Services);
        await app.StartAsync();
        return app;
    }

    #endregion
}
