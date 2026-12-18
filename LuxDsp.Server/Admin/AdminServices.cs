// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Localization;
using LuxDsp.Server.Configuration;
using LuxDsp.Ui.Services;
using System.Globalization;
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
        services.AddScoped<IUiLanguage, CookieLanguage>();
        services.Configure<RequestLocalizationOptions>(options =>
        {
            List<CultureInfo> cultures = UiLanguages.All.Select(language => new CultureInfo(language.Culture)).ToList();
            options.DefaultRequestCulture = new RequestCulture(UiLanguages.Find(null).Culture);
            options.SupportedCultures = cultures;
            options.SupportedUICultures = cultures;

            // The language chosen for the reload of the pages, otherwise the one kept in the cookie; the languages the
            // browser prefers do not count
            options.RequestCultureProviders =
            [
                new CustomRequestCultureProvider(context =>
                {
                    string chosen = context.Request.Query[UiLanguages.ReloadParameter].ToString();
                    UiLanguage language = UiLanguages.All.FirstOrDefault(candidate => candidate.Code == chosen)
                        ?? UiLanguages.Find(context.Request.Cookies[CookieLanguage.CookieName]);
                    return Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(language.Culture));
                }),
            ];
        });
        return services;
    }

    #endregion
}
