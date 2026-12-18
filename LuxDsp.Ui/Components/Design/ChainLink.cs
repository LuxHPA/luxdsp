// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// Where a <see cref="BypassNode"/> stands on the ribbon of its chain
/// </summary>
public enum ChainLink
{
    /// <summary>
    /// The first step: the ribbon starts at its node
    /// </summary>
    First,

    /// <summary>
    /// A step the ribbon runs through
    /// </summary>
    Step,

    /// <summary>
    /// The place of a step still to add, at the end: the ribbon ends at its dashed node
    /// </summary>
    Add,
}
