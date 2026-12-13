namespace LuxDsp.Ui.Services;

/// <summary>
/// The choice of the interface language from its selectors. A selector shows the choice as soon as the user makes it;
/// a change that does not apply, as when leaving the page is refused, leaves it on the chosen language unless it
/// renders anew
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
    /// Changes the language to <paramref name="code"/> and counts the choice
    /// </summary>
    /// <param name="code">The code of a language of <see cref="UiLanguages.All"/></param>
    /// <returns>A task that completes when the change is applied or refused</returns>
    public async Task ChooseAsync(string code)
    {
        await this._language.ChangeAsync(code);
        this.Count++;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The number of choices made; a selector keyed on it renders anew after each choice, showing <see cref="IUiLanguage.Current"/>
    /// </summary>
    public int Count { get; private set; }

    #endregion
}
