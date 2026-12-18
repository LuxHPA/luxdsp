// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components;
using LuxDsp.Ui.Services;
using System.Globalization;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The language of the pages, kept in a cookie: the request localization gives each circuit the language of its
/// connection. A change reloads the pages with the chosen language, whose document keeps it in the cookie; a reload
/// the user refuses keeps nothing. The language in use is applied already
/// </summary>
public sealed class CookieLanguage : IUiLanguage
{
    #region Constants

    /// <summary>
    /// The cookie that keeps the language
    /// </summary>
    public const string CookieName = "luxdsp_language";

    #endregion

    #region Fields

    /// <summary>
    /// The navigation of the circuit, which reloads the pages
    /// </summary>
    private readonly NavigationManager _navigation;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the language of a circuit
    /// </summary>
    /// <param name="navigation">The navigation of the circuit</param>
    public CookieLanguage(NavigationManager navigation)
    {
        this._navigation = navigation;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task ChangeAsync(string code)
    {
        string language = UiLanguages.Find(code).Code;
        if (language != this.Current)
            this._navigation.NavigateTo(UiLanguages.ReloadAddress(this._navigation, language), forceLoad: true);
        return Task.CompletedTask;
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Current => UiLanguages.Find(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName).Code;

    #endregion
}
