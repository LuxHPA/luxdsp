// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// The colours of a <see cref="Tag"/> and of a <see cref="Node"/>
/// </summary>
public enum LuxTone
{
    /// <summary>
    /// A fact: text.2, or line for a node
    /// </summary>
    Neutral,

    /// <summary>
    /// The main text: text.1, as the steps of a chain the signal runs through
    /// </summary>
    Strong,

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
