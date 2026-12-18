// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Security;

/// <summary>
/// The connections of the circuits of the pages and of the live hub: a request with a session holds it while it runs,
/// so that the session does not expire under an open connection, and its revocation ends the connection
/// </summary>
public sealed class LongConnections
{
    #region Fields

    /// <summary>
    /// The next middleware
    /// </summary>
    private readonly RequestDelegate _next;

    /// <summary>
    /// The sessions
    /// </summary>
    private readonly AuthService _auth;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the middleware
    /// </summary>
    /// <param name="next">The next middleware</param>
    /// <param name="auth">The sessions</param>
    public LongConnections(RequestDelegate next, AuthService auth)
    {
        this._next = next;
        this._auth = auth;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs the request, holding its session when it has one
    /// </summary>
    /// <param name="context">The request</param>
    /// <returns>The handling of the request</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        AuthenticatedSession? session = await this._auth.FindSessionAsync(context.Request);
        using AuthService.SessionHold? hold = session is null ? null : await this._auth.HoldAsync(session);
        using CancellationTokenRegistration revoked = hold?.Revoked.Register(context.Abort) ?? default;
        await this._next(context);
    }

    #endregion
}
