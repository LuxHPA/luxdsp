// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Design.Web.Services;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The pages inside LuxDroid, which opens them in its WebView with <c>?embedded=light</c> or <c>?embedded=dark</c>,
/// the theme of the app, and with the language of the phone. Embedded, the pages take the theme of the app and the
/// session the app opened: they have no choice of the language or of the theme, and no sign out. The host reads the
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
