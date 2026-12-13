using Microsoft.AspNetCore.Components.Authorization;
using LuxDsp.Server.Live;
using LuxDsp.Server.Security;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The session the pages of a circuit started with: the session cookie of the browser's connection, which the circuit
/// sends to the API and to the live hub of this server. A circuit started without one shows the login
/// </summary>
public sealed class CircuitSession
{
    #region Fields

    /// <summary>
    /// The authentication state of the circuit, whose user carries the session token
    /// </summary>
    private readonly AuthenticationStateProvider _authentication;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the session of the circuit
    /// </summary>
    /// <param name="authentication">The authentication state of the circuit</param>
    public CircuitSession(AuthenticationStateProvider authentication)
    {
        this._authentication = authentication;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The <c>Cookie</c> value of the session, or <see langword="null"/> without one
    /// </summary>
    /// <returns>The <c>Cookie</c> value, or <see langword="null"/> without a session</returns>
    public async Task<string?> CookieAsync()
    {
        AuthenticationState state = await this._authentication.GetAuthenticationStateAsync();
        string? token = state.User.FindFirst(SessionAuthentication.TokenClaim)?.Value;
        if (token is null)
            return null;
        return AuthService.SessionCookieValue(token);
    }

    #endregion
}
