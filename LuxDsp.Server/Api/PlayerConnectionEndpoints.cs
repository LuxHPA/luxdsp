using LuxDsp.Engine.Players;
using LuxHPA.Protocol;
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
    /// Runs a connection of a player until it ends. A request that is not a WebSocket upgrade gets 400, and one that
    /// finds every handshake slot taken, or the server stopping, gets 503.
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
        // The address as the API shows it, without an IPv6 scope
        string address = context.Connection.RemoteIpAddress is IPAddress remote
            ? new IPAddress(remote.GetAddressBytes()).ToString()
            : string.Empty;
        if (!await transport.ServeAsync(control, address, context.WebSockets.AcceptWebSocketAsync, context.RequestAborted))
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    }

    #endregion
}
