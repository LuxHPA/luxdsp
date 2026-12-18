// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Admin;

/// <summary>
/// Sends the requests of the pages to the API with the origin and the session of their circuit
/// </summary>
public sealed class SessionForwarding : DelegatingHandler
{
    #region Fields

    /// <summary>
    /// The session of the circuit
    /// </summary>
    private readonly CircuitSession _session;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the handler of a circuit
    /// </summary>
    /// <param name="session">The session of the circuit</param>
    public SessionForwarding(CircuitSession session)
    {
        this._session = session;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        foreach (KeyValuePair<string, string> header in await this._session.HeadersAsync())
            request.Headers.Add(header.Key, header.Value);
        return await base.SendAsync(request, cancellationToken);
    }

    #endregion
}
