using System.Collections;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Tray;

/// <summary>
/// The environment the tray app gives the server: the three listeners on all interfaces, data and log in the folder
/// of the user, and the stop of the server when the tray app closes its standard input. A <c>LUXDSP_*</c> variable
/// already in the environment of the user takes precedence over these values, except
/// <c>LUXDSP_EXIT_ON_STDIN_CLOSE</c>. The password of the interface is the <c>LUXDSP_ADMIN_PASSWORD</c> of the
/// environment of the user, when it holds one
/// </summary>
public sealed class ServerSettings
{
    #region Constants

    /// <summary>
    /// The listener of the interface and the API
    /// </summary>
    private const string BIND = "LUXDSP_BIND";

    /// <summary>
    /// The listener of the control connections of the players
    /// </summary>
    private const string PLAYER_CONTROL_BIND = "LUXDSP_PLAYER_CONTROL_BIND";

    /// <summary>
    /// The listener of the audio connections of the players
    /// </summary>
    private const string PLAYER_AUDIO_BIND = "LUXDSP_PLAYER_AUDIO_BIND";

    /// <summary>
    /// The folder of the database and the files of the server
    /// </summary>
    private const string DATA_DIR = "LUXDSP_DATA_DIR";

    /// <summary>
    /// The file the server also writes its log to
    /// </summary>
    private const string LOG_FILE = "LUXDSP_LOG_FILE";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the settings from the variables the server receives
    /// </summary>
    /// <param name="variables">The variables the server receives, by name</param>
    private ServerSettings(IReadOnlyDictionary<string, string> variables)
    {
        this.Variables = variables;
        this.DataDirectory = variables[DATA_DIR];
        this.Listeners =
        [
            ParseEndPoint(variables[BIND]),
            ParseEndPoint(variables[PLAYER_CONTROL_BIND]),
            ParseEndPoint(variables[PLAYER_AUDIO_BIND]),
        ];
        // The interface answers on the loopback address when the server listens on all interfaces
        IPEndPoint? http = this.Listeners[0];
        string host;
        if (http is null || http.Address.Equals(IPAddress.Any))
            host = "127.0.0.1";
        else if (http.Address.Equals(IPAddress.IPv6Any))
            host = "[::1]";
        else if (http.Address.AddressFamily == AddressFamily.InterNetworkV6)
            host = $"[{http.Address}]";
        else
            host = http.Address.ToString();
        this.AdminUrl = new Uri($"http://{host}:{http?.Port ?? 8790}/");
        this.HealthUrl = new Uri(this.AdminUrl, "api/health");
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the settings from the environment of this process
    /// </summary>
    /// <returns>The settings</returns>
    public static ServerSettings FromEnvironment()
    {
        string data = Environment.GetEnvironmentVariable(DATA_DIR)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuxDSP");
        Dictionary<string, string> variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [BIND] = "0.0.0.0:8790",
            [PLAYER_CONTROL_BIND] = "0.0.0.0:8791",
            [PLAYER_AUDIO_BIND] = "0.0.0.0:8792",
            [DATA_DIR] = data,
            [LOG_FILE] = Path.Combine(data, "luxdsp.log"),
        };
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            string name = (string)entry.Key;
            if (name.StartsWith("LUXDSP_", StringComparison.Ordinal))
                variables[name] = (string?)entry.Value ?? string.Empty;
        }
        // The server stops when the tray app closes its standard input or ends
        variables["LUXDSP_EXIT_ON_STDIN_CLOSE"] = "true";
        return new ServerSettings(variables);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The socket address in <paramref name="text"/>
    /// </summary>
    /// <param name="text">A socket address such as <c>0.0.0.0:8790</c></param>
    /// <returns>The address, or <see langword="null"/> when the text is not one: the server then reports the error</returns>
    private static IPEndPoint? ParseEndPoint(string text) =>
        IPEndPoint.TryParse(text, out IPEndPoint? endPoint) ? endPoint : null;

    #endregion

    #region Properties

    /// <summary>
    /// The variables the server receives on top of the environment of the tray app, by name
    /// </summary>
    public IReadOnlyDictionary<string, string> Variables { get; }

    /// <summary>
    /// The folder of the database, the log and the files of the server
    /// </summary>
    public string DataDirectory { get; }

    /// <summary>
    /// The three listeners of the server, interface, player control and player audio; <see langword="null"/> for one
    /// whose address does not parse
    /// </summary>
    public IReadOnlyList<IPEndPoint?> Listeners { get; }

    /// <summary>
    /// The address of the interface in the browser of this computer
    /// </summary>
    public Uri AdminUrl { get; }

    /// <summary>
    /// The address of the health route
    /// </summary>
    public Uri HealthUrl { get; }

    #endregion
}
