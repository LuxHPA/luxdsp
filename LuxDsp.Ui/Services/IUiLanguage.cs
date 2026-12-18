// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components;
using System.Web;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The language of the interface, chosen by the user and kept by the host
/// </summary>
public interface IUiLanguage
{
    /// <summary>
    /// The code of the language in use, one of <see cref="UiLanguages.All"/>
    /// </summary>
    string Current { get; }

    /// <summary>
    /// Keeps <paramref name="code"/> as the language and shows the interface in it
    /// </summary>
    /// <param name="code">The code of a language of <see cref="UiLanguages.All"/></param>
    /// <returns>A task that completes when the language is applied</returns>
    Task ChangeAsync(string code);
}

/// <summary>
/// The languages of the interface
/// </summary>
public static class UiLanguages
{
    #region Constants

    /// <summary>
    /// The language used when none was chosen
    /// </summary>
    public const string Default = "en";

    /// <summary>
    /// The query parameter that carries a chosen language into the reload of the pages that applies it
    /// </summary>
    public const string ReloadParameter = "language";

    #endregion

    #region Public methods

    /// <summary>
    /// The language of <paramref name="code"/>, or the default one
    /// </summary>
    /// <param name="code">A language code, possibly unknown or absent</param>
    /// <returns>The language</returns>
    public static UiLanguage Find(string? code) => All.FirstOrDefault(language => language.Code == code) ?? All[0];

    /// <summary>
    /// The address that reloads the current page in <paramref name="code"/>. The host keeps the language when the pages
    /// start from it, as <see cref="Chosen"/> tells: a reload the user refuses, to keep unsaved changes, keeps nothing
    /// </summary>
    /// <param name="navigation">The navigation of the pages</param>
    /// <param name="code">The code of a language of <see cref="All"/></param>
    /// <returns>The absolute address</returns>
    public static string ReloadAddress(NavigationManager navigation, string code) => navigation.GetUriWithQueryParameter(ReloadParameter, code);

    /// <summary>
    /// The language chosen for the reload the pages started from; none when the pages started otherwise
    /// </summary>
    /// <param name="navigation">The navigation of the pages, as they start</param>
    /// <returns>The code of a language of <see cref="All"/>, or <see langword="null"/></returns>
    public static string? Chosen(NavigationManager navigation)
    {
        string? code = ReloadValue(navigation);
        return All.FirstOrDefault(language => language.Code == code)?.Code;
    }

    /// <summary>
    /// Removes the language chosen for the reload from the address, once the pages have started from it
    /// </summary>
    /// <param name="navigation">The navigation of the pages, with their router running</param>
    public static void ClearChosen(NavigationManager navigation)
    {
        if (ReloadValue(navigation) is not null)
            navigation.NavigateTo(navigation.GetUriWithQueryParameter(ReloadParameter, (string?)null), replace: true);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The value of the parameter of the reload in the current address
    /// </summary>
    /// <param name="navigation">The navigation of the pages</param>
    /// <returns>The value, or <see langword="null"/> when the address has none</returns>
    private static string? ReloadValue(NavigationManager navigation) => HttpUtility.ParseQueryString(new Uri(navigation.Uri).Query)[ReloadParameter];

    #endregion

    #region Properties

    /// <summary>
    /// The selectable languages, each named in its own language
    /// </summary>
    public static IReadOnlyList<UiLanguage> All { get; } = [new UiLanguage("en", "English", "en-US"), new UiLanguage("it", "Italiano", "it-IT")];

    #endregion
}

/// <summary>
/// A language of the interface
/// </summary>
/// <param name="Code">The code of its texts, as <c>it</c></param>
/// <param name="Name">Its name in its own language</param>
/// <param name="Culture">The culture that formats numbers and dates in it</param>
public sealed record UiLanguage(string Code, string Name, string Culture);
