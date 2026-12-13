using Microsoft.FluentUI.AspNetCore.Components;
using System.Globalization;
using System.Resources;

namespace LuxDsp.Ui.Localization;

/// <summary>
/// The texts that FluentUI components render on their own, such as the close button of a toast, read from
/// <see cref="Strings"/> under <c>fluentui.</c> followed by the FluentUI key; a key without an entry keeps the
/// FluentUI text
/// </summary>
internal sealed class FluentTexts : IFluentLocalizer
{
    #region Fields

    /// <summary>
    /// The texts of the interface
    /// </summary>
    private readonly ResourceManager _resources = new ResourceManager(typeof(Strings));

    #endregion

    #region Properties

    /// <inheritdoc />
    public string this[string key, params object[] arguments]
    {
        get
        {
            string? text = this._resources.GetString("fluentui." + key, CultureInfo.CurrentUICulture);
            if (text is null)
                return IFluentLocalizer.GetDefault(key, arguments);
            return string.Format(CultureInfo.CurrentCulture, text, arguments);
        }
    }

    #endregion
}
