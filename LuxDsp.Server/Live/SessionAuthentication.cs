// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using LuxDsp.Server.Security;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace LuxDsp.Server.Live;

/// <summary>
/// The authentication of the live hub and of the circuits of the pages: the session cookie of the API that counts for
/// the origin of the request. The user always carries the origin, and the session token when there is a session; only
/// a user with a session is authenticated. The hub checks the token again before every message it sends. The outcome of
/// each request is not logged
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

    /// <summary>
    /// The claim with the origin of the request, <c>direct</c> or <c>proxy</c>
    /// </summary>
    public const string OriginClaim = "origin";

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
        AuthenticatedSession? session = await this._auth.FindSessionAsync(this.Request);
        List<Claim> claims = [new Claim(OriginClaim, this.Context.Origin() == RequestOrigin.Proxy ? "proxy" : "direct")];
        if (session is not null)
            claims.Add(new Claim(TokenClaim, session.Token));
        ClaimsIdentity identity = new ClaimsIdentity(claims, session is null ? null : SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    /// <inheritdoc/>
    /// <remarks>A user without a session gets 401, as a request without the cookie: only a session can be forbidden</remarks>
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        this.Response.StatusCode = this.Context.User.Identity?.IsAuthenticated == true ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    #endregion
}
