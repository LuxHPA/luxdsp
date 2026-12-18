// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http.Features;
using LuxDsp.Server.Configuration;
using LuxDsp.Sources;
using System.Net;

namespace LuxDsp.Server.Security;

/// <summary>
/// The first middleware: it decides the <see cref="RequestOrigin"/> of each request from the peer of its connection,
/// before the headers of the proxy replace the address, and fails closed. A request with the secret of the circuits
/// takes the origin the circuit sent. Otherwise a peer among the trusted proxies is <see cref="RequestOrigin.Proxy"/>;
/// a peer that is not one gets 403 when it sends headers of a proxy or when its address is public, and is
/// <see cref="RequestOrigin.Direct"/> otherwise. Through the proxy, the opening of a WebSocket of the players or of the
/// live hub gets 403 when its <c>Origin</c> is another host
/// </summary>
public sealed class OriginGate
{
    #region Fields

    /// <summary>
    /// The next middleware
    /// </summary>
    private readonly RequestDelegate _next;

    /// <summary>
    /// The trusted reverse proxies
    /// </summary>
    private readonly IReadOnlyList<IPNetwork> _proxies;

    /// <summary>
    /// The networks that are not public
    /// </summary>
    private readonly LocalNetworks _local;

    /// <summary>
    /// The secret of the circuits
    /// </summary>
    private readonly CircuitSecret _secret;

    /// <summary>
    /// The log of the refused requests
    /// </summary>
    private readonly ILogger<OriginGate> _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the middleware
    /// </summary>
    /// <param name="next">The next middleware</param>
    /// <param name="config">The startup configuration with the trusted proxies</param>
    /// <param name="local">The networks that are not public</param>
    /// <param name="secret">The secret of the circuits</param>
    /// <param name="logger">The log of the refused requests</param>
    public OriginGate(RequestDelegate next, StartupConfig config, LocalNetworks local, CircuitSecret secret, ILogger<OriginGate> logger)
    {
        this._next = next;
        this._proxies = config.TrustedProxies;
        this._local = local;
        this._secret = secret;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Decides the origin of the request and passes it on, or refuses it
    /// </summary>
    /// <param name="context">The request</param>
    /// <returns>The handling of the request</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        HttpRequest request = context.Request;
        IPAddress? peer = context.Features.Get<IHttpConnectionFeature>()?.RemoteIpAddress;
        if (peer is null)
        {
            this.Refuse(context, "no peer address", "none");
            return;
        }
        peer = LocalNetworks.Canonical(peer);

        RequestOrigin origin;
        string? secret = request.Headers[CircuitSecret.SecretHeader];
        if (secret is not null)
        {
            if (!this._secret.Matches(secret))
            {
                this.Refuse(context, "wrong circuit secret", peer.ToString());
                return;
            }
            switch (request.Headers[CircuitSecret.OriginHeader].ToString())
            {
                case "direct":
                    origin = RequestOrigin.Direct;
                    break;
                case "proxy":
                    origin = RequestOrigin.Proxy;
                    break;
                default:
                    this.Refuse(context, "circuit without origin", peer.ToString());
                    return;
            }
        }
        else if (this._proxies.Any(network => network.Contains(peer)))
        {
            origin = RequestOrigin.Proxy;
        }
        else if (request.Headers.Keys.Any(name => name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
                     || name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase)))
        {
            this.Refuse(context, "proxy headers from a peer that is not a trusted proxy", peer.ToString());
            return;
        }
        else if (!this._local.Contains(peer))
        {
            this.Refuse(context, "public address without the proxy", peer.ToString());
            return;
        }
        else
        {
            origin = RequestOrigin.Direct;
        }

        if (origin == RequestOrigin.Proxy && secret is null
            && (request.Path.StartsWithSegments("/player", StringComparison.OrdinalIgnoreCase)
                || request.Path.StartsWithSegments("/hubs/live", StringComparison.OrdinalIgnoreCase)))
        {
            string? sentBy = request.Headers.Origin;
            if (sentBy is not null && (!Uri.TryCreate(sentBy, UriKind.Absolute, out Uri? page)
                                       || !string.Equals(page.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)))
            {
                this.Refuse(context, "WebSocket opened from another host", peer.ToString());
                return;
            }
        }

        context.Features.Set(new OriginFeature(origin));
        await this._next(context);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Answers 403 and logs why
    /// </summary>
    /// <param name="context">The request</param>
    /// <param name="reason">Why the request is refused</param>
    /// <param name="peer">The address of the peer</param>
    private void Refuse(HttpContext context, string reason, string peer)
    {
        this._logger.LogLimited(
            LogLevel.Warning, $"request refused: {reason} peer={peer}", $"request refused: {reason} peer={peer} path={context.Request.Path.Value}");
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
    }

    #endregion
}
