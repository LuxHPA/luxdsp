// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Security;

/// <summary>
/// The session the API routes require: every request needs a valid session, and a request that may change
/// something, any method but <c>GET</c> and <c>HEAD</c>, also the <c>X-CSRF-Token</c> header of that session.
/// The session is available to the handlers as an <see cref="AuthenticatedSession"/> feature
/// </summary>
public sealed class SessionFilter : IEndpointFilter
{
    #region Fields

    /// <summary>
    /// The sessions of the API
    /// </summary>
    private readonly AuthService _auth;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the filter
    /// </summary>
    /// <param name="auth">The sessions of the API</param>
    public SessionFilter(AuthService auth)
    {
        this._auth = auth;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpRequest request = context.HttpContext.Request;
        AuthenticatedSession session = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
            ? await this._auth.RequireSessionAsync(request)
            : await this._auth.RequireCsrfAsync(request);
        context.HttpContext.Features.Set(session);
        return await next(context);
    }

    #endregion
}
