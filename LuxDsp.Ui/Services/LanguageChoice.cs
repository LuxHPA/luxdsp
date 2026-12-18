// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// The choice of the interface language from its selectors, which show the language in force: a change that does not
/// apply, as when leaving the page is refused, leaves them on it
/// </summary>
public sealed class LanguageChoice
{
    #region Fields

    /// <summary>
    /// The language of the interface
    /// </summary>
    private readonly IUiLanguage _language;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the choice of a circuit
    /// </summary>
    /// <param name="language">The language of the interface</param>
    public LanguageChoice(IUiLanguage language)
    {
        this._language = language;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Changes the language to <paramref name="code"/>
    /// </summary>
    /// <param name="code">The code of a language of <see cref="UiLanguages.All"/></param>
    /// <returns>A task that completes when the change is applied or refused</returns>
    public async Task ChooseAsync(string code)
    {
        await this._language.ChangeAsync(code);
    }

    #endregion
}
