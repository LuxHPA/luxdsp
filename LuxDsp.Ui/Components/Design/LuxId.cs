// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// The ids the controls give their parts, so that labels, messages and popups name them
/// </summary>
public static class LuxId
{
    #region Public methods

    /// <summary>
    /// An id unique in the page
    /// </summary>
    /// <returns>The id</returns>
    public static string New() => "lux-" + Guid.NewGuid().ToString("N")[..12];

    #endregion
}
