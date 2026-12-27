// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Ui.Localization;
using LuxHPA.Api.Presentation;
using LuxHPA.Design.Web.Player;
using LuxHPA.Design.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace LuxDsp.Ui.Services;

/// <summary>
/// Registers the services of the interface
/// </summary>
public static class UiServiceCollectionExtensions
{
    #region Public methods

    /// <summary>
    /// Registers the texts and the services of the interface. The host registers in addition the
    /// <see cref="HttpClient"/> of the server API with the session of the pages, an <see cref="ILiveChannel"/>, an
    /// <see cref="IUiLanguage"/> and an <see cref="IFileSaver"/>
    /// </summary>
    /// <param name="services">The services of the host</param>
    /// <returns><paramref name="services"/></returns>
    public static IServiceCollection AddLuxUi(this IServiceCollection services)
    {
        services.AddLuxPages();
        services.AddPlayerComponents();
        services.AddSingleton<IStringLocalizer<Strings>, ApplicationTexts<Strings, Strings>>();
        services.AddScoped<AuthState>();
        services.AddScoped<LuxDspApi>();
        services.AddScoped<LiveState>();
        services.AddScoped<ProfileDraft>();
        services.AddScoped<DspScript>();
        services.AddScoped<Embedding>();
        return services;
    }

    #endregion
}
