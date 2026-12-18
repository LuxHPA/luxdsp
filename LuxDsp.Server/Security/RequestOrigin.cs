// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Security;

/// <summary>
/// Where a request comes from, decided on its connection before the headers of the proxy are applied
/// </summary>
public enum RequestOrigin
{
    /// <summary>
    /// A peer of the home network that is not a trusted proxy: no password is asked, and only its own sessions count
    /// </summary>
    Direct,

    /// <summary>
    /// A trusted reverse proxy: only a session opened with the password and the second factor, or with a refresh, counts
    /// </summary>
    Proxy,
}

/// <summary>
/// The origin of a request, as a feature of its context
/// </summary>
/// <param name="Origin">The origin of the request</param>
public sealed record OriginFeature(RequestOrigin Origin);

/// <summary>
/// The origin of a request and what follows from it
/// </summary>
public static class RequestOrigins
{
    #region Public methods

    /// <summary>
    /// The origin <see cref="OriginGate"/> decided for the request
    /// </summary>
    /// <param name="context">The request</param>
    /// <returns>The origin</returns>
    /// <exception cref="InvalidOperationException">The request did not pass through <see cref="OriginGate"/></exception>
    public static RequestOrigin Origin(this HttpContext context) =>
        context.Features.Get<OriginFeature>()?.Origin ?? throw new InvalidOperationException("the origin of the request is not decided");

    /// <summary>
    /// Whether the cookies of the answer carry the <c>Secure</c> attribute: the request came over HTTPS, as the proxy
    /// reports it, or through the proxy
    /// </summary>
    /// <param name="context">The request</param>
    /// <returns>Whether the cookies are secure</returns>
    public static bool SecureCookies(this HttpContext context) => context.Request.IsHttps || context.Origin() == RequestOrigin.Proxy;

    #endregion
}
