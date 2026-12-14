using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using LuxDsp.Ui.Localization;

namespace LuxDsp.Ui.Services;

/// <summary>
/// Registers the services of the interface
/// </summary>
public static class UiServiceCollectionExtensions
{
    #region Public methods

    /// <summary>
    /// Registers FluentUI, the texts and the services of the interface. The host registers in addition the
    /// <see cref="HttpClient"/> of the server API with the session of the pages, an <see cref="ILiveChannel"/>, an
    /// <see cref="IUiLanguage"/> and an <see cref="IFileSaver"/>
    /// </summary>
    /// <param name="services">The services of the host</param>
    /// <returns><paramref name="services"/></returns>
    public static IServiceCollection AddLuxUi(this IServiceCollection services)
    {
        services.AddFluentUIComponents(configuration =>
        {
            configuration.Toast.Position = ToastPosition.TopEnd;
            configuration.Toast.PauseOnHover = false;
            configuration.Toast.PauseOnWindowBlur = false;
            configuration.Toast.HorizontalOffset = 16;
            // The layout spaces the fields, and a message bar stays as long as what it reports
            configuration.DefaultStyles.FluentFieldClass = null;
            configuration.DefaultValues.For<FluentMessageBar>().Set(bar => bar.AllowDismiss, false);
            configuration.Localizer = new FluentTexts();
        });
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
