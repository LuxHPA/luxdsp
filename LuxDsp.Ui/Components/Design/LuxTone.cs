namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// The colours of a <see cref="Tag"/> and of a <see cref="StatusDot"/>
/// </summary>
public enum LuxTone
{
    /// <summary>
    /// A fact: text.2, or line for a dot
    /// </summary>
    Neutral,

    /// <summary>
    /// Something active: the accent
    /// </summary>
    Accent,

    /// <summary>
    /// Something that works: good
    /// </summary>
    Good,

    /// <summary>
    /// Something that needs attention: warning
    /// </summary>
    Warning,

    /// <summary>
    /// Something that failed: error
    /// </summary>
    Error,
}
