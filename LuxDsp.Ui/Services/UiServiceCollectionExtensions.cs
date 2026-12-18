// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;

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
        services.AddLocalization();
        services.AddScoped<AuthState>();
        services.AddScoped<LuxDspApi>();
        services.AddScoped<LiveState>();
        services.AddScoped<ProfileDraft>();
        services.AddScoped<PageScript>();
        services.AddScoped<LanguageChoice>();
        services.AddScoped<ThemeChoice>();
        services.AddScoped<Toasts>();
        services.AddScoped<Formats>();
        services.AddScoped<Embedding>();
        return services;
    }

    #endregion
}
