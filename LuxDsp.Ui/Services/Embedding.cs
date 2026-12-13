using Microsoft.FluentUI.AspNetCore.Components;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The pages inside LuxDroid, which opens them in its WebView with <c>?embedded=light</c> or <c>?embedded=dark</c>,
/// the theme of the app, and with the language of the phone. Embedded, the pages take the theme of the app and the
/// session the app opened: they have no choice of the language or of the theme, no sign out and no tooltips. The host reads the
/// parameter, marks the body with it (<c>data-embedded</c>), so that the theme of the app holds from the first paint
/// and over the theme the browser keeps, and hands its value to <see cref="Routes"/>, which starts the pages with it
/// </summary>
public sealed class Embedding
{
    #region Constants

    /// <summary>
    /// The query parameter that carries the theme of the app
    /// </summary>
    public const string Parameter = "embedded";

    #endregion

    #region Public methods

    /// <summary>
    /// The tooltip of a control: in a browser the given text, inside LuxDroid none, since the app shows no tooltips and
    /// its controls carry what they mean in their icon and accessible name
    /// </summary>
    /// <param name="text">The text of the tooltip in a browser</param>
    /// <returns><paramref name="text"/> in a browser; <see langword="null"/> inside LuxDroid</returns>
    public string? Tooltip(string text) => this.Embedded ? null : text;

    /// <summary>
    /// Whether <paramref name="value"/> is a theme of the app, <c>light</c> or <c>dark</c>
    /// </summary>
    /// <param name="value">The value of <see cref="Parameter"/>, possibly absent</param>
    /// <returns>Whether it names a theme</returns>
    public static bool IsTheme(string? value) => value == "light" || value == "dark";

    #endregion

    #region Internal methods

    /// <summary>
    /// Takes the theme of the app the pages start in
    /// </summary>
    /// <param name="value">The value of <see cref="Parameter"/>; anything but a theme means a browser</param>
    internal void Start(string? value)
    {
        this.Theme = value switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => null,
        };
    }

    /// <summary>
    /// Gives the pages the theme of the app; in a browser they keep the theme of the <see cref="ThemeChoice"/>
    /// </summary>
    /// <param name="themes">The theme of the pages</param>
    /// <returns>A task that completes when the theme is applied</returns>
    internal async Task ApplyThemeAsync(IThemeService themes)
    {
        if (this.Theme.HasValue)
            await themes.SetThemeAsync(this.Theme.Value);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The theme of the app the pages are in; <see langword="null"/> in a browser, where the user chooses it
    /// </summary>
    public ThemeMode? Theme { get; private set; }

    /// <summary>
    /// The pages are inside LuxDroid
    /// </summary>
    public bool Embedded => this.Theme.HasValue;

    #endregion
}
