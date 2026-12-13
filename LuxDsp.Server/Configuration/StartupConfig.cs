using LuxDsp.Engine;
using LuxHPA.Api.Json;
using System.Globalization;
using System.Net;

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

    #region Fields

    /// <summary>
    /// The administrator password, until <see cref="TakeAdminPassword"/> hands it over
    /// </summary>
    private string? _adminPassword;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the configuration that holds <paramref name="adminPassword"/> until it is taken
    /// </summary>
    /// <param name="adminPassword">The administrator password, or <see langword="null"/> without one</param>
    private StartupConfig(string? adminPassword)
    {
        this._adminPassword = adminPassword;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the configuration; an invalid value stops the start with the reason
    /// </summary>
    /// <returns>The configuration</returns>
    /// <exception cref="InvalidOperationException">A variable holds an invalid value</exception>
    public static StartupConfig FromEnvironment()
    {
        string? adminPassword = Environment.GetEnvironmentVariable("LUXDSP_ADMIN_PASSWORD");
        if (adminPassword?.Length == 0)
            throw new InvalidOperationException("LUXDSP_ADMIN_PASSWORD must not be empty when set");

        IPEndPoint bind = SocketVariable("LUXDSP_BIND", "127.0.0.1:8790");
        IPEndPoint playerControlBind = SocketVariable("LUXDSP_PLAYER_CONTROL_BIND", "127.0.0.1:8791");
        IPEndPoint playerAudioBind = SocketVariable("LUXDSP_PLAYER_AUDIO_BIND", "127.0.0.1:8792");
        if (bind.Equals(playerControlBind) || bind.Equals(playerAudioBind) || playerControlBind.Equals(playerAudioBind))
            throw new InvalidOperationException("HTTP, player control, and player audio listeners must use distinct addresses");

        ulong heartbeatMs = UnsignedVariable("LUXDSP_PLAYER_HEARTBEAT_INTERVAL_MS", 2_000);
        ulong timeoutMs = UnsignedVariable("LUXDSP_PLAYER_TIMEOUT_MS", 10_000);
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

        bool secureCookie = BooleanVariable("LUXDSP_SECURE_COOKIE");
        bool exitOnStdinClose = BooleanVariable("LUXDSP_EXIT_ON_STDIN_CLOSE");

        return new StartupConfig(adminPassword)
        {
            Bind = bind,
            PlayerControlBind = playerControlBind,
            PlayerAudioBind = playerAudioBind,
            PlayerHeartbeatInterval = TimeSpan.FromMilliseconds(heartbeatMs),
            PlayerTimeout = TimeSpan.FromMilliseconds(timeoutMs),
            DataDirectory = Environment.GetEnvironmentVariable("LUXDSP_DATA_DIR") ?? "data",
            SoxPath = Environment.GetEnvironmentVariable("LUXDSP_SOX_PATH") ?? SoxEngine.DefaultPath("sox_ng2"),
            SecureCookie = secureCookie,
            ExitOnStdinClose = exitOnStdinClose,
        };
    }

    /// <summary>
    /// The administrator password, which the configuration hands over once; without it the API opens a session without one
    /// </summary>
    /// <returns>The password the first time, then <see langword="null"/></returns>
    public string? TakeAdminPassword()
    {
        string? password = this._adminPassword;
        this._adminPassword = null;
        return password;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The socket address in the variable <paramref name="name"/>, or <paramref name="fallback"/> when it is not set
    /// </summary>
    /// <param name="name">The name of the variable</param>
    /// <param name="fallback">The address when the variable is not set</param>
    /// <returns>The socket address</returns>
    private static IPEndPoint SocketVariable(string name, string fallback) =>
        SocketAddressConverter.Parse(Environment.GetEnvironmentVariable(name) ?? fallback)
        ?? throw new InvalidOperationException($"{name} must be a socket address such as {fallback}");

    /// <summary>
    /// The unsigned integer in the variable <paramref name="name"/>, or <paramref name="fallback"/> when it is not set
    /// </summary>
    /// <param name="name">The name of the variable</param>
    /// <param name="fallback">The value when the variable is not set</param>
    /// <returns>The unsigned integer</returns>
    private static ulong UnsignedVariable(string name, ulong fallback)
    {
        string? text = Environment.GetEnvironmentVariable(name);
        if (text is null)
            return fallback;
        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
            throw new InvalidOperationException($"{name} must be an unsigned integer");
        return value;
    }

    /// <summary>
    /// The switch in the variable <paramref name="name"/>: off when it is not set
    /// </summary>
    /// <param name="name">The name of the variable</param>
    /// <returns>Whether the switch is on</returns>
    private static bool BooleanVariable(string name)
    {
        switch (Environment.GetEnvironmentVariable(name))
        {
            case null:
            case "0":
            case "false":
            case "FALSE":
            case "no":
            case "NO":
                return false;
            case "1":
            case "true":
            case "TRUE":
            case "yes":
            case "YES":
                return true;
            default:
                throw new InvalidOperationException($"{name} must be true/false or 1/0");
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// HTTP API and UI listener
    /// </summary>
    public required IPEndPoint Bind { get; init; }

    /// <summary>
    /// Listener of the control connections of the players
    /// </summary>
    public required IPEndPoint PlayerControlBind { get; init; }

    /// <summary>
    /// Listener of the audio connections of the players
    /// </summary>
    public required IPEndPoint PlayerAudioBind { get; init; }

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
    /// Sets the <c>Secure</c> attribute on the session cookie
    /// </summary>
    public required bool SecureCookie { get; init; }

    /// <summary>
    /// Stops the server when its standard input closes, as the tray app that starts it as a child process asks
    /// </summary>
    public required bool ExitOnStdinClose { get; init; }

    #endregion
}
