using Microsoft.FluentUI.AspNetCore.Components;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The choice of the theme in a browser: the system, light or dark. Fluent keeps the choice in the local storage of the
/// browser and applies it when the pages start; inside LuxDroid the theme of the app applies and there is no choice
/// </summary>
public sealed class ThemeChoice
{
    #region Fields

    /// <summary>
    /// The theme of the pages
    /// </summary>
    private readonly IThemeService _themes;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the choice of a circuit
    /// </summary>
    /// <param name="themes">The theme of the pages</param>
    public ThemeChoice(IThemeService themes)
    {
        this._themes = themes;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the theme the browser keeps; the pages call it once they run in the browser
    /// </summary>
    /// <returns>A task that completes when <see cref="Mode"/> holds the kept theme</returns>
    public async Task LoadAsync()
    {
        ThemeSettings? settings = await this._themes.GetThemeSettingsAsync();
        this.Mode = settings?.Mode ?? ThemeMode.System;
        this.Changed?.Invoke();
    }

    /// <summary>
    /// Applies <paramref name="mode"/>, which the browser keeps for the next visits
    /// </summary>
    /// <param name="mode">The chosen theme</param>
    /// <returns>A task that completes when the theme is applied</returns>
    public async Task ChooseAsync(ThemeMode mode)
    {
        await this._themes.SetThemeAsync(mode);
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
