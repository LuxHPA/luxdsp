using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using LuxDsp.Server.Api;
using LuxDsp.Server.Security;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace LuxDsp.Server.Live;

/// <summary>
/// The authentication of the live hub: the session cookie of the API. The ticket carries the session token, which
/// the hub checks again before every message it sends. The outcome of each request is not logged
/// </summary>
public sealed class SessionAuthentication : AuthenticationHandler<AuthenticationSchemeOptions>
{
    #region Constants

    /// <summary>
    /// The name of the authentication scheme
    /// </summary>
    public const string SchemeName = "Session";

    /// <summary>
    /// The claim with the session token
    /// </summary>
    public const string TokenClaim = "session_token";

    #endregion

    #region Fields

    /// <summary>
    /// The sessions of the API
    /// </summary>
    private readonly AuthService _auth;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the handler of a request
    /// </summary>
    /// <param name="options">The options of the scheme</param>
    /// <param name="encoder">The URL encoder</param>
    /// <param name="auth">The sessions of the API</param>
    public SessionAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, UrlEncoder encoder, AuthService auth)
        : base(options, NullLoggerFactory.Instance, encoder)
    {
        this._auth = auth;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        AuthenticatedSession session;
        try
        {
            session = await this._auth.RequireSessionAsync(this.Request);
        }
        catch (ApiError)
        {
            return AuthenticateResult.NoResult();
        }
        ClaimsIdentity identity = new ClaimsIdentity([new Claim(TokenClaim, session.Token)], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    #endregion
}
