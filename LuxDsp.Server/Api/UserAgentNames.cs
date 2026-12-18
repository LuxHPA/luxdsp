// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Api;

/// <summary>
/// The short name of the device of a browser, from its <c>User-Agent</c>: the browser and the operating system, such
/// as <c>Safari · macOS</c>
/// </summary>
public static class UserAgentNames
{
    #region Constants

    /// <summary>
    /// The longest name taken from a <c>User-Agent</c> that names no known browser or operating system, ellipsis
    /// included
    /// </summary>
    private const int MaxRawLength = 40;

    #endregion

    #region Static fields

    /// <summary>
    /// The browsers by the token of their <c>User-Agent</c>, in the order they are tried: the browsers built on
    /// Chromium name Chrome too, and Chrome names Safari
    /// </summary>
    private static readonly UserAgentToken[] s_browsers =
    [
        new UserAgentToken("Edg/", "Edge"),
        new UserAgentToken("EdgA/", "Edge"),
        new UserAgentToken("EdgiOS/", "Edge"),
        new UserAgentToken("OPR/", "Opera"),
        new UserAgentToken("OPiOS/", "Opera"),
        new UserAgentToken("SamsungBrowser/", "Samsung Internet"),
        new UserAgentToken("Firefox/", "Firefox"),
        new UserAgentToken("FxiOS/", "Firefox"),
        new UserAgentToken("CriOS/", "Chrome"),
        new UserAgentToken("Chrome/", "Chrome"),
        new UserAgentToken("Safari/", "Safari"),
    ];

    /// <summary>
    /// The operating systems by the token of their <c>User-Agent</c>, in the order they are tried: Android names Linux,
    /// and the iPhone and the iPad name Mac OS X
    /// </summary>
    private static readonly UserAgentToken[] s_systems =
    [
        new UserAgentToken("Windows NT", "Windows"),
        new UserAgentToken("Android", "Android"),
        new UserAgentToken("iPhone", "iOS"),
        new UserAgentToken("iPad", "iPadOS"),
        new UserAgentToken("CrOS", "ChromeOS"),
        new UserAgentToken("Macintosh", "macOS"),
        new UserAgentToken("Linux", "Linux"),
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// The name of the device of <paramref name="userAgent"/>: the browser and the operating system it names, else the
    /// <c>User-Agent</c> itself cut to <see cref="MaxRawLength"/> characters
    /// </summary>
    /// <param name="userAgent">The <c>User-Agent</c> of the request; empty without one</param>
    /// <returns>The name, empty for an empty <c>User-Agent</c></returns>
    public static string Of(string userAgent)
    {
        string? browser = s_browsers.FirstOrDefault(entry => userAgent.Contains(entry.Token, StringComparison.Ordinal))?.Name;
        string? system = s_systems.FirstOrDefault(entry => userAgent.Contains(entry.Token, StringComparison.Ordinal))?.Name;
        if (browser is not null && system is not null)
            return $"{browser} · {system}";

        string trimmed = userAgent.Trim();
        return trimmed.Length > MaxRawLength ? trimmed.Substring(0, MaxRawLength - 1) + "…" : trimmed;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A token of a <c>User-Agent</c> and the name of the browser or operating system it stands for
    /// </summary>
    /// <param name="Token">The text the <c>User-Agent</c> contains</param>
    /// <param name="Name">The name shown</param>
    private sealed record UserAgentToken(string Token, string Name);

    #endregion
}
