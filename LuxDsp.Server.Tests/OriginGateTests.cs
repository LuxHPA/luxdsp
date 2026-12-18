// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Security;
using System.Net;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The origin of a request, decided on the address of the connection: the trusted proxy, the home network, the
/// circuits of the pages with their secret, and the refusals of everything else
/// </summary>
[Collection(TrustedProxiesEnvironment.Name)]
public sealed class OriginGateTests
{
    #region Constants

    /// <summary>
    /// The trusted proxy of the tests, a public address
    /// </summary>
    private const string Proxy = "203.0.113.7";

    #endregion

    #region Static fields

    /// <summary>
    /// The configuration with <see cref="Proxy"/> as the trusted proxy
    /// </summary>
    private static readonly StartupConfig s_config = ConfigWithProxy();

    #endregion

    #region Fields

    /// <summary>
    /// The secret of the circuits
    /// </summary>
    private readonly CircuitSecret _secret = new CircuitSecret();

    #endregion

    #region Public methods

    /// <summary>
    /// The trusted proxy is the proxy, also as an IPv4-mapped address; the home network is direct; a public address
    /// is refused, and so are the headers of a proxy from any other peer
    /// </summary>
    /// <param name="peer">The address of the connection</param>
    /// <param name="forwarded">Whether the request carries <c>X-Forwarded-For</c></param>
    /// <param name="expected">The origin, or <see langword="null"/> for a refusal</param>
    [Theory]
    [InlineData(Proxy, true, RequestOrigin.Proxy)]
    [InlineData("::ffff:" + Proxy, false, RequestOrigin.Proxy)]
    [InlineData("192.168.1.20", false, RequestOrigin.Direct)]
    [InlineData("::ffff:192.168.1.20", false, RequestOrigin.Direct)]
    [InlineData("127.0.0.1", false, RequestOrigin.Direct)]
    [InlineData("::1", false, RequestOrigin.Direct)]
    [InlineData("fe80::1%3", false, RequestOrigin.Direct)]
    [InlineData("fd00::5", false, RequestOrigin.Direct)]
    [InlineData("192.168.1.20", true, null)]
    [InlineData("8.8.8.8", false, null)]
    [InlineData("100.64.0.1", false, null)]
    [InlineData("2001:4860:4860::8888", false, null)]
    public async Task ThePeerDecidesTheOrigin(string peer, bool forwarded, RequestOrigin? expected)
    {
        DefaultHttpContext context = Context(peer);
        if (forwarded)
            context.Request.Headers["X-Forwarded-For"] = "8.8.8.8";

        RequestOrigin? origin = await this.RunAsync(context);

        Assert.Equal(expected, origin);
        Assert.Equal(expected is null ? StatusCodes.Status403Forbidden : StatusCodes.Status200OK, context.Response.StatusCode);
    }

    /// <summary>
    /// A request of a circuit takes the origin it carries with the right secret; a wrong secret or a missing origin
    /// is refused
    /// </summary>
    /// <param name="secret">Whether the request carries the right secret</param>
    /// <param name="sentOrigin">The origin header, or <see langword="null"/> for none</param>
    /// <param name="expected">The origin, or <see langword="null"/> for a refusal</param>
    [Theory]
    [InlineData(true, "proxy", RequestOrigin.Proxy)]
    [InlineData(true, "direct", RequestOrigin.Direct)]
    [InlineData(true, null, null)]
    [InlineData(false, "direct", null)]
    public async Task ACircuitCarriesTheOriginOfItsBrowser(bool secret, string? sentOrigin, RequestOrigin? expected)
    {
        DefaultHttpContext context = Context("127.0.0.1");
        context.Request.Headers[CircuitSecret.SecretHeader] = secret ? this._secret.Value : "wrong";
        if (sentOrigin is not null)
            context.Request.Headers[CircuitSecret.OriginHeader] = sentOrigin;

        Assert.Equal(expected, await this.RunAsync(context));
    }

    /// <summary>
    /// Through the proxy, a WebSocket of the players opened by a page of another host is refused
    /// </summary>
    /// <param name="pageOrigin">The <c>Origin</c> header, or <see langword="null"/> for none</param>
    /// <param name="accepted">Whether the request passes</param>
    [Theory]
    [InlineData(null, true)]
    [InlineData("https://lux.example.org", true)]
    [InlineData("https://evil.example.net", false)]
    public async Task APlayerSocketFromAnotherHostIsRefused(string? pageOrigin, bool accepted)
    {
        DefaultHttpContext context = Context(Proxy);
        context.Request.Host = new HostString("lux.example.org");
        context.Request.Path = "/player/control";
        if (pageOrigin is not null)
            context.Request.Headers.Origin = pageOrigin;

        Assert.Equal(accepted, await this.RunAsync(context) is not null);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The configuration of the environment with <see cref="Proxy"/> as the trusted proxy
    /// </summary>
    /// <returns>The configuration</returns>
    private static StartupConfig ConfigWithProxy()
    {
        Environment.SetEnvironmentVariable("LUXDSP_TRUSTED_PROXIES", Proxy);
        try
        {
            return StartupConfig.FromEnvironment();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LUXDSP_TRUSTED_PROXIES", null);
        }
    }

    /// <summary>
    /// A request from <paramref name="peer"/>
    /// </summary>
    /// <param name="peer">The address of the connection</param>
    /// <returns>The request</returns>
    private static DefaultHttpContext Context(string peer)
    {
        DefaultHttpContext context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        return context;
    }

    /// <summary>
    /// Runs the gate on <paramref name="context"/>
    /// </summary>
    /// <param name="context">The request</param>
    /// <returns>The origin the gate passed on, or <see langword="null"/> when it refused the request</returns>
    private async Task<RequestOrigin?> RunAsync(DefaultHttpContext context)
    {
        RequestOrigin? passed = null;
        OriginGate gate = new OriginGate(
            request => { passed = request.Origin(); return Task.CompletedTask; },
            s_config,
            new LocalNetworks(),
            this._secret,
            NullLogger<OriginGate>.Instance);
        await gate.InvokeAsync(context);
        return passed;
    }

    #endregion
}
