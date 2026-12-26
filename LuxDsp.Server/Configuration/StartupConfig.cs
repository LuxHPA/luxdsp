// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxHPA.Web.Hosting;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Server.Configuration;

/// <summary>
/// Server configuration fixed at startup, read from the <c>LUXDSP_*</c> environment variables
/// </summary>
public sealed class StartupConfig
{
    #region Constants

    /// <summary>
    /// Shortest accepted interval between two player heartbeats, in milliseconds
    /// </summary>
    private const ulong MinHeartbeatMs = 250;

    /// <summary>
    /// Longest accepted interval between two player heartbeats, in milliseconds
    /// </summary>
    private const ulong MaxHeartbeatMs = 60_000;

    /// <summary>
    /// Longest player timeout, in milliseconds; the shortest is three heartbeat intervals
    /// </summary>
    private const ulong MaxPlayerTimeoutMs = 300_000;

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the configuration; an invalid value stops the start with the reason
    /// </summary>
    /// <returns>The configuration</returns>
    /// <exception cref="InvalidOperationException">A variable holds an invalid value</exception>
    public static StartupConfig FromEnvironment()
    {
        IPEndPoint bind = EnvironmentVariables.Socket("LUXDSP_BIND", "127.0.0.1:8790");

        ulong heartbeatMs = EnvironmentVariables.Unsigned("LUXDSP_PLAYER_HEARTBEAT_INTERVAL_MS", 2_000);
        ulong timeoutMs = EnvironmentVariables.Unsigned("LUXDSP_PLAYER_TIMEOUT_MS", 10_000);
        if (heartbeatMs < MinHeartbeatMs || heartbeatMs > MaxHeartbeatMs)
        {
            throw new InvalidOperationException(
                $"LUXDSP_PLAYER_HEARTBEAT_INTERVAL_MS must be between {MinHeartbeatMs} and {MaxHeartbeatMs}");
        }
        if (timeoutMs < heartbeatMs * 3 || timeoutMs > MaxPlayerTimeoutMs)
        {
            throw new InvalidOperationException(
                $"LUXDSP_PLAYER_TIMEOUT_MS must be at least three heartbeat intervals and at most {MaxPlayerTimeoutMs}");
        }

        List<IPNetwork> trustedProxies = new List<IPNetwork>();
        foreach (string entry in (Environment.GetEnvironmentVariable("LUXDSP_TRUSTED_PROXIES") ?? string.Empty)
                     .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(entry, out IPAddress? single) && !entry.Contains('/'))
            {
                IPAddress address = LocalNetworks.Canonical(single);
                trustedProxies.Add(new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128));
            }
            else if (IPNetwork.TryParse(entry, out IPNetwork network))
            {
                trustedProxies.Add(network);
            }
            else
            {
                throw new InvalidOperationException(
                    "LUXDSP_TRUSTED_PROXIES must list IP addresses or networks such as 192.168.1.2 or 10.0.0.0/8, separated by commas");
            }
        }

        bool exitOnStdinClose = EnvironmentVariables.Switch("LUXDSP_EXIT_ON_STDIN_CLOSE");

        return new StartupConfig
        {
            Bind = bind,
            PlayerHeartbeatInterval = TimeSpan.FromMilliseconds(heartbeatMs),
            PlayerTimeout = TimeSpan.FromMilliseconds(timeoutMs),
            DataDirectory = Environment.GetEnvironmentVariable("LUXDSP_DATA_DIR") ?? "data",
            SoxPath = Environment.GetEnvironmentVariable("LUXDSP_SOX_PATH") ?? SoxEngine.DefaultPath("sox_ng2"),
            TrustedProxies = trustedProxies,
            ExitOnStdinClose = exitOnStdinClose,
        };
    }

    #endregion

    #region Properties

    /// <summary>
    /// Listener of the HTTP API, the UI and the WebSocket connections of the players
    /// </summary>
    public required IPEndPoint Bind { get; init; }

    /// <summary>
    /// Interval between two player heartbeats
    /// </summary>
    public required TimeSpan PlayerHeartbeatInterval { get; init; }

    /// <summary>
    /// Time without a heartbeat after which a player is lost
    /// </summary>
    public required TimeSpan PlayerTimeout { get; init; }

    /// <summary>
    /// The directory of the database and the files of the server
    /// </summary>
    public required string DataDirectory { get; init; }

    /// <summary>
    /// The path of the SoX executable
    /// </summary>
    public required string SoxPath { get; init; }

    /// <summary>
    /// The reverse proxies whose requests come from outside the home: a request whose peer is in one of these networks
    /// needs a session opened with the password and the second factor
    /// </summary>
    public required IReadOnlyList<IPNetwork> TrustedProxies { get; init; }

    /// <summary>
    /// Stops the server when its standard input closes, as the tray app that starts it as a child process asks
    /// </summary>
    public required bool ExitOnStdinClose { get; init; }

    #endregion
}
