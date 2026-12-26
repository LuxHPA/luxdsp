// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Configuration;
using LuxDsp.Ui.Services;
using LuxHPA.Web.Hosting;
using System.Net;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The web interface: the pages of LuxDsp.Ui run in this server, one circuit per page the browser opened, and the browser
/// receives their updates. The pages reach the API and the live hub of this server at its own address, with the
/// session cookie their browser connected with
/// </summary>
public static class AdminServices
{
    #region Public methods

    /// <summary>
    /// Registers the pages, their services and the localization of their circuits
    /// </summary>
    /// <param name="services">The services of the host</param>
    /// <param name="config">The startup configuration with the address of the server</param>
    /// <returns>The services of the host</returns>
    public static IServiceCollection AddAdmin(this IServiceCollection services, StartupConfig config)
    {
        services.AddRazorComponents().AddInteractiveServerComponents();
        services.AddLuxUi();

        // A wildcard listener is reached on the loopback interface; another one on its own address
        IPAddress host = config.Bind.Address;
        if (host.Equals(IPAddress.Any))
        {
            host = IPAddress.Loopback;
        }
        else if (host.Equals(IPAddress.IPv6Any))
        {
            host = IPAddress.IPv6Loopback;
        }
        Uri api = new Uri($"http://{new IPEndPoint(host, config.Bind.Port)}/");

        // One connection pool for every circuit; each request carries the session of its circuit, never a cookie of another
        SocketsHttpHandler connections = new SocketsHttpHandler { UseCookies = false };
        services.AddScoped<CircuitSession>();
        services.AddScoped(scope => new HttpClient(
            new SessionForwarding(scope.GetRequiredService<CircuitSession>()) { InnerHandler = connections },
            disposeHandler: false) { BaseAddress = api });
        services.AddScoped<LiveChannel>();
        services.AddScoped<ILiveChannel>(scope => scope.GetRequiredService<LiveChannel>());
        services.AddScoped<IFileSaver, FileSaver>();
        services.AddCookieLanguage("luxdsp_language");
        return services;
    }

    #endregion
}
