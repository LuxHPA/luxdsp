// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol;
using System.Text;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The user and password of the web interface of LMS, when its password protection is on
/// </summary>
/// <param name="Username">The user name, without <c>:</c></param>
/// <param name="Password">The password</param>
public sealed record Credentials(string Username, string Password)
{
    #region Constants

    /// <summary>
    /// Longest user name or password, in UTF-8 bytes
    /// </summary>
    private const int MaxTextBytes = ProtocolLimits.MaxInfoText;

    #endregion

    #region Public methods

    /// <summary>
    /// Why the credentials are out of bounds, or <see langword="null"/> when they hold: both
    /// non-empty, at most <see cref="MaxTextBytes"/> bytes and without control characters, and
    /// the user name without <c>:</c>, which HTTP basic authentication puts between the two
    /// </summary>
    /// <returns>The problem, or <see langword="null"/> when the credentials hold</returns>
    public string? Problem()
    {
        string problem = $"LMS username and password must be 1 to {MaxTextBytes} bytes without control characters, and the username without ':'";
        foreach (string text in new string[] { this.Username, this.Password })
        {
            if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > MaxTextBytes || text.Any(char.IsControl))
                return problem;
        }

        return this.Username.Contains(':') ? problem : null;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Lists the user name only: the password never reaches a log
    /// </summary>
    /// <param name="builder">The builder of the text of the record</param>
    /// <returns>Always <see langword="true"/>, since a member is listed</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Username = ").Append(this.Username);
        return true;
    }

    #endregion
}
