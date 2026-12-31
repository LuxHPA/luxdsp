// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Impulses;

/// <summary>
/// The origin of a FIR: its nominal centre, the tap whose delay the SoX <c>fir</c> effect compensates
/// </summary>
internal static class FirOrigin
{
    #region Public methods

    /// <summary>
    /// The index of the origin
    /// </summary>
    /// <param name="taps">The taps of the FIR</param>
    /// <returns>The index, from 0</returns>
    public static int Index(int taps) => taps - 1 - TapsAfter(taps);

    /// <summary>
    /// The taps past the origin
    /// </summary>
    /// <param name="taps">The taps of the FIR</param>
    /// <returns>The taps</returns>
    public static int TapsAfter(int taps) => taps >> 1;

    #endregion
}
