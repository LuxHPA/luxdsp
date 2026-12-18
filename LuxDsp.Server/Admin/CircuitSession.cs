// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components.Authorization;
using LuxDsp.Server.Live;
using LuxDsp.Server.Security;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The origin and the session the pages of a circuit started with, as the browser's connection had them: the circuit
/// sends them to the API and to the live hub of this server with the secret of the circuits, so that its requests count
/// with the origin of the browser and not with their own address. A circuit started without a session shows the login
/// </summary>
public sealed class CircuitSession
{
    #region Fields

    /// <summary>
    /// The authentication state of the circuit, whose user carries the origin and the session token
    /// </summary>
    private readonly AuthenticationStateProvider _authentication;

    /// <summary>
    /// The secret of the circuits
    /// </summary>
    private readonly CircuitSecret _secret;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the session of the circuit
    /// </summary>
    /// <param name="authentication">The authentication state of the circuit</param>
    /// <param name="secret">The secret of the circuits</param>
    public CircuitSession(AuthenticationStateProvider authentication, CircuitSecret secret)
    {
        this._authentication = authentication;
        this._secret = secret;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The headers of a request of the circuit: the secret, the origin and, with a session, its <c>Cookie</c>
    /// </summary>
    /// <returns>The headers by name</returns>
    /// <exception cref="InvalidOperationException">The circuit has no origin</exception>
    public async Task<Dictionary<string, string>> HeadersAsync()
    {
        AuthenticationState state = await this._authentication.GetAuthenticationStateAsync();
        Dictionary<string, string> headers = new Dictionary<string, string>
        {
            [CircuitSecret.SecretHeader] = this._secret.Value,
            [CircuitSecret.OriginHeader] = state.User.FindFirst(SessionAuthentication.OriginClaim)?.Value
                ?? throw new InvalidOperationException("the circuit has no origin"),
        };
        string? token = state.User.FindFirst(SessionAuthentication.TokenClaim)?.Value;
        if (token is not null)
            headers["Cookie"] = AuthService.SessionCookieValue(token);
        return headers;
    }

    #endregion
}
