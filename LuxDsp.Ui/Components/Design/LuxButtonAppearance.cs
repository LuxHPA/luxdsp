// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// The kinds of <see cref="LuxButton"/>
/// </summary>
public enum LuxButtonAppearance
{
    /// <summary>
    /// The main action: filled with the accent
    /// </summary>
    Primary,

    /// <summary>
    /// A main action that destroys something: filled with the error colour
    /// </summary>
    Danger,

    /// <summary>
    /// A secondary action: text over a hairline
    /// </summary>
    Ghost,

    /// <summary>
    /// A small secondary action, such as «show all»
    /// </summary>
    GhostSmall,

    /// <summary>
    /// A secondary action that destroys something: text in the error colour over a hairline
    /// </summary>
    GhostDanger,
}
