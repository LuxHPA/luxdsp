// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Http.Headers;
using System.Text;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The web server of LMS
/// </summary>
/// <param name="Host">Host name or IP address</param>
/// <param name="Port">TCP port of the web server, 9000 on a default LMS</param>
/// <param name="Credentials">Sent with HTTP basic authentication, which LMS asks for when its password protection is on</param>
public sealed record WebServer(string Host, ushort Port, Credentials? Credentials)
{
    #region Internal methods

    /// <summary>
    /// The address of <paramref name="path"/> on this server
    /// </summary>
    /// <param name="path">The path on the server</param>
    /// <returns>The address</returns>
    internal Uri Endpoint(string path)
    {
        return new UriBuilder(Uri.UriSchemeHttp, this.Host, this.Port, path).Uri;
    }

    /// <summary>
    /// The basic authentication of the requests, when the server has credentials
    /// </summary>
    /// <returns>The authentication, or <see langword="null"/> without credentials</returns>
    internal AuthenticationHeaderValue? Authorization()
    {
        if (this.Credentials is null)
            return null;

        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{this.Credentials.Username}:{this.Credentials.Password}")));
    }

    #endregion
}
