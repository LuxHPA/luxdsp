// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// The choice of the theme in a browser: the system, light or dark. The browser keeps the choice in its local storage and
/// the pages apply it when they start; inside LuxDroid the theme of the app applies and there is no choice
/// </summary>
public sealed class ThemeChoice
{
    #region Fields

    /// <summary>
    /// The scripts of the page, which keep and apply the theme
    /// </summary>
    private readonly PageScript _script;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the choice of a circuit
    /// </summary>
    /// <param name="script">The scripts of the page</param>
    public ThemeChoice(PageScript script)
    {
        this._script = script;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the theme the browser keeps; the pages call it once they run in the browser
    /// </summary>
    /// <returns>A task that completes when <see cref="Mode"/> holds the kept theme</returns>
    public async Task LoadAsync()
    {
        this.Mode = Enum.Parse<ThemeMode>(await this._script.ThemeModeAsync(), ignoreCase: true);
        this.Changed?.Invoke();
    }

    /// <summary>
    /// Applies <paramref name="mode"/>, which the browser keeps for the next visits
    /// </summary>
    /// <param name="mode">The chosen theme</param>
    /// <returns>A task that completes when the theme is applied</returns>
    public async Task ChooseAsync(ThemeMode mode)
    {
        await this._script.ChooseThemeAsync(mode.ToString().ToLowerInvariant());
        this.Mode = mode;
        this.Changed?.Invoke();
    }

    #endregion

    #region Properties

    /// <summary>
    /// All the themes to choose from
    /// </summary>
    public static IReadOnlyList<ThemeMode> All { get; } = [ThemeMode.System, ThemeMode.Light, ThemeMode.Dark];

    /// <summary>
    /// The chosen theme
    /// </summary>
    public ThemeMode Mode { get; private set; } = ThemeMode.System;

    #endregion

    #region Events

    /// <summary>
    /// Raised when <see cref="Mode"/> changes
    /// </summary>
    public event Action? Changed;

    #endregion
}
