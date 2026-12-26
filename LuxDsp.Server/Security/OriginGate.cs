// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Configuration;
using LuxDsp.Sources;
using LuxHPA.Web.Hosting;
using System.Net;

namespace LuxDsp.Server.Security;

/// <summary>
/// The first middleware: it decides the <see cref="RequestOrigin"/> of each request from the peer of its connection,
/// before the headers of the proxy replace the address, and fails closed. A request with the secret of the circuits
/// takes the origin the circuit sent. Otherwise a peer among the trusted proxies is <see cref="RequestOrigin.Proxy"/>;
/// a peer that is not one passes as <see cref="HomeGate"/> lets it, and is <see cref="RequestOrigin.Direct"/>. Through
/// the proxy, the opening of a WebSocket of the players or of the live hub gets 403 when its <c>Origin</c> is another
/// host
/// </summary>
public sealed class OriginGate : HomeGate
{
    #region Fields

    /// <summary>
    /// The trusted reverse proxies
    /// </summary>
    private readonly IReadOnlyList<IPNetwork> _proxies;

    /// <summary>
    /// The secret of the circuits
    /// </summary>
    private readonly CircuitSecret _secret;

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
        : base(next, local, logger)
    {
        this._proxies = config.TrustedProxies;
        this._secret = secret;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override string? Admit(HttpContext context, IPAddress peer)
    {
        HttpRequest request = context.Request;
        RequestOrigin origin;
        string? secret = request.Headers[CircuitSecret.SecretHeader];
        if (secret is not null)
        {
            if (!this._secret.Matches(secret))
                return "wrong circuit secret";
            switch (request.Headers[CircuitSecret.OriginHeader].ToString())
            {
                case "direct":
                    origin = RequestOrigin.Direct;
                    break;
                case "proxy":
                    origin = RequestOrigin.Proxy;
                    break;
                default:
                    return "circuit without origin";
            }
        }
        else if (this._proxies.Any(network => network.Contains(peer)))
        {
            origin = RequestOrigin.Proxy;
        }
        else if (base.Admit(context, peer) is string refusal)
        {
            return refusal;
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
                return "WebSocket opened from another host";
        }

        context.Features.Set(new OriginFeature(origin));
        return null;
    }

    /// <inheritdoc/>
    protected override void LogRefusal(string reason, string peer, PathString path) =>
        this.Logger.LogLimited(LogLevel.Warning, $"request refused: {reason} peer={peer}", $"request refused: {reason} peer={peer} path={path.Value}");

    #endregion
}
