// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using LuxDsp.Server.Data;
using LuxDsp.Server.Security;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using System.Net;

namespace LuxDsp.Server.Api;

/// <summary>
/// Login, refresh, session and logout
/// </summary>
public static class AuthEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the authentication
    /// </summary>
    /// <param name="api">The group of the public routes</param>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder session)
    {
        // A direct request opens a local session without checking anything. Through the proxy an app, which names its
        // device, receives the refresh token in the answer; a browser receives it in its cookie and is named by the
        // browser and the operating system of its user agent
        api.MapPost("/auth/login", async (HttpContext http, AuthService auth) =>
        {
            LoginRequest request = LoginBody.Read(await ApiJson.ReadJsonAsync(http));
            if (http.Origin() == RequestOrigin.Direct)
            {
                AuthenticatedSession local = await auth.OpenLocalAsync();
                http.Response.Headers.SetCookie = AuthService.SessionCookieHeader(local.Token, http.SecureCookies());
                return TypedResults.Json(new AuthSession(true, local.CsrfToken), ApiJsonContext.Relaxed.AuthSession);
            }

            string deviceName = request.DeviceName ?? UserAgentNames.Of(http.Request.Headers.UserAgent.ToString());
            RemoteLogin login = await auth.LoginRemoteAsync(http.Connection.RemoteIpAddress ?? IPAddress.None, request, deviceName);
            return Opened(http, login, request.DeviceName is not null);
        });

        api.MapPost("/auth/refresh", async (HttpContext http, AuthService auth) =>
        {
            RefreshRequest request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.RefreshRequest);
            string token = request.Token ?? AuthService.RefreshCookieToken(http.Request) ?? throw ApiError.Unauthorized();
            RemoteLogin login = await auth.RefreshAsync(token, http.Connection.RemoteIpAddress ?? IPAddress.None);
            return Opened(http, login, request.Token is not null);
        });

        session.MapGetAndHead("/auth/session", (HttpContext http) => TypedResults.Json(
            new AuthSession(true, http.Features.GetRequiredFeature<AuthenticatedSession>().CsrfToken),
            ApiJsonContext.Relaxed.AuthSession));

        session.MapPost("/auth/logout", async (HttpContext http, AuthService auth) =>
        {
            AuthenticatedSession closed = http.Features.GetRequiredFeature<AuthenticatedSession>();
            await auth.LogoutAsync(closed);
            http.Response.Headers.Append(HeaderNames.SetCookie, AuthService.ClearSessionCookieHeader(http.SecureCookies()));
            if (closed.Kind == SessionKind.Remote)
                http.Response.Headers.Append(HeaderNames.SetCookie, AuthService.ClearRefreshCookieHeader());
            return TypedResults.NoContent();
        });
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The answer of a remote session just opened: its cookie, and the refresh token in the answer for an app or in its
    /// cookie for a browser
    /// </summary>
    /// <param name="http">The request</param>
    /// <param name="login">The session and its refresh token</param>
    /// <param name="app">The client is an app</param>
    /// <returns>The answer</returns>
    private static IResult Opened(HttpContext http, RemoteLogin login, bool app)
    {
        http.Response.Headers.Append(HeaderNames.SetCookie, AuthService.SessionCookieHeader(login.Session.Token, http.SecureCookies()));
        if (!app)
            http.Response.Headers.Append(HeaderNames.SetCookie, AuthService.RefreshCookieHeader(login.RefreshToken));
        return TypedResults.Json(
            new AuthSession(true, login.Session.CsrfToken, app ? login.RefreshToken : null), ApiJsonContext.Relaxed.AuthSession);
    }

    #endregion
}
