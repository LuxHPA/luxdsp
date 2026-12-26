// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Players;
using LuxDsp.Server.Security;
using LuxHPA.Protocol;
using LuxHPA.Web.Hosting;
using System.Net;

namespace LuxDsp.Server.Api;

/// <summary>
/// The WebSocket routes of the players: one for the control connection and one for the audio connection
/// </summary>
public static class PlayerConnectionEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps <see cref="PlayerPaths.Control"/> and <see cref="PlayerPaths.Audio"/> to the connections of
    /// <paramref name="transport"/>
    /// </summary>
    /// <param name="app">The routes of the server</param>
    /// <param name="transport">The transport that runs the connections</param>
    public static void Map(IEndpointRouteBuilder app, PlayerTransport transport)
    {
        app.Map(PlayerPaths.Control, context => ConnectAsync(context, transport, true));
        app.Map(PlayerPaths.Audio, context => ConnectAsync(context, transport, false));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Runs a connection of a player until it ends. A request that is not a WebSocket upgrade gets 400; through the
    /// proxy, one without a session gets 401. A session holds while the connection runs, and its revocation ends the
    /// connection. A request that finds every handshake slot taken, or the server stopping, gets 503.
    /// </summary>
    /// <param name="context">The request</param>
    /// <param name="transport">The transport that runs the connection</param>
    /// <param name="control">The route is the control one, otherwise the audio one</param>
    private static async Task ConnectAsync(HttpContext context, PlayerTransport transport, bool control)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        AuthService auth = context.RequestServices.GetRequiredService<AuthService>();
        AuthenticatedSession? session = await auth.FindSessionAsync(context.Request);
        using AuthService.SessionHold? hold = session is null ? null : await auth.HoldAsync(session);
        if (hold is null && context.Origin() == RequestOrigin.Proxy)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        using CancellationTokenRegistration revoked = hold?.Revoked.Register(context.Abort) ?? default;

        string address = string.Empty;
        if (context.Connection.RemoteIpAddress is IPAddress remote)
            address = LocalNetworks.Canonical(remote).ToString();
        // Every peer of the home network is one client; through the proxy, each logged-in device is one, across the
        // refreshes of its session
        string client = context.Origin() == RequestOrigin.Proxy ? $"device:{session!.FamilyId ?? session.Token}" : "home";
        if (!await transport.ServeAsync(control, address, client, context.WebSockets.AcceptWebSocketAsync, context.RequestAborted))
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    }

    #endregion
}
