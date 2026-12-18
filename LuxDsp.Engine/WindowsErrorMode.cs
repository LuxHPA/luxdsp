// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LuxDsp.Engine;

/// <summary>
/// The Windows error mode of the server, which the sox_ng2 processes inherit: with critical errors failing instead of
/// showing a dialog, a sox_ng2 whose DLL is missing exits with <c>STATUS_DLL_NOT_FOUND</c> instead of waiting on a
/// dialog of the loader
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsErrorMode
{
    #region Constants

    /// <summary>
    /// <c>SEM_FAILCRITICALERRORS</c>
    /// </summary>
    private const uint FAIL_CRITICAL_ERRORS = 0x0001;

    #endregion

    #region Public methods

    /// <summary>
    /// Adds <c>SEM_FAILCRITICALERRORS</c> to the error mode of the process, keeping the other flags
    /// </summary>
    public static void FailCriticalErrors() => SetErrorMode(GetErrorMode() | FAIL_CRITICAL_ERRORS);

    #endregion

    #region Private methods

    /// <summary>
    /// <c>GetErrorMode</c>
    /// </summary>
    /// <returns>The error mode of the process</returns>
    [DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    /// <summary>
    /// <c>SetErrorMode</c>
    /// </summary>
    /// <param name="mode">The error mode of the process</param>
    /// <returns>The previous error mode</returns>
    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    #endregion
}
