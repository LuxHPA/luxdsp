// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net.Http.Headers;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// An interface of Plex over HTTP, of a server or of <c>plex.tv</c>: every request tells which program asks
/// </summary>
internal abstract class PlexHttp : ServerClient
{
    #region Constants

    /// <summary>
    /// The header of the token
    /// </summary>
    public const string TokenHeader = "X-Plex-Token";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client
    /// </summary>
    /// <param name="server">The name of the server in the messages</param>
    /// <param name="address">The address of the server</param>
    /// <param name="clientId">The id LuxDSP has among the devices of the account</param>
    /// <param name="http">The client the requests go through</param>
    protected PlexHttp(string server, Uri address, string clientId, HttpClient http) : base(server, address, http)
    {
        HttpRequestHeaders headers = http.DefaultRequestHeaders;
        headers.Add("Accept", "application/json");
        headers.Add("X-Plex-Client-Identifier", clientId);
        headers.Add("X-Plex-Product", ClientName);
        headers.Add("X-Plex-Device-Name", ClientName);
        headers.Add("X-Plex-Version", ClientVersion);
    }

    #endregion
}
