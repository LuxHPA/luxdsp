using Microsoft.AspNetCore.Http.Features;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Security;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using System.Net;

namespace LuxDsp.Server.Api;

/// <summary>
/// Login, session and logout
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
        api.MapPost("/auth/login", async (HttpContext http, AuthService auth, StartupConfig config) =>
        {
            LoginRequest request = LoginBody.Read(await ApiJson.ReadJsonAsync(http));
            AuthenticatedSession opened = await auth.LoginAsync(http.Connection.RemoteIpAddress ?? IPAddress.None, request.Password);
            http.Response.Headers.SetCookie = AuthService.SessionCookieHeader(opened.Token, config.SecureCookie);
            return TypedResults.Json(new AuthSession(true, opened.CsrfToken), ApiJsonContext.Relaxed.AuthSession);
        });

        session.MapGetAndHead("/auth/session", (HttpContext http) => TypedResults.Json(
            new AuthSession(true, http.Features.GetRequiredFeature<AuthenticatedSession>().CsrfToken),
            ApiJsonContext.Relaxed.AuthSession));

        session.MapPost("/auth/logout", async (HttpContext http, AuthService auth, StartupConfig config) =>
        {
            await auth.RevokeAsync(http.Features.GetRequiredFeature<AuthenticatedSession>().Token);
            http.Response.Headers.SetCookie = AuthService.ClearSessionCookieHeader(config.SecureCookie);
            return TypedResults.NoContent();
        });
    }

    #endregion
}
