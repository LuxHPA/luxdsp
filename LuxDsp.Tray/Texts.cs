// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace LuxDsp.Tray;

/// <summary>
/// The texts of the menu, in Italian when the language of the system is Italian and in English otherwise
/// </summary>
public static class Texts
{
    #region Static fields

    /// <summary>
    /// Whether the language of the system is Italian
    /// </summary>
    private static readonly bool s_italian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "it";

    #endregion

    #region Public methods

    /// <summary>
    /// The status while the port of the server is taken by another program
    /// </summary>
    /// <param name="port">The port</param>
    /// <returns>The text</returns>
    public static string PortInUse(int port) =>
        s_italian ? $"Porta {port} già in uso" : $"Port {port} already in use";

    /// <summary>
    /// The status after the server stopped on its own
    /// </summary>
    /// <param name="exit">How the server ended</param>
    /// <returns>The text</returns>
    public static string Stopped(ServerExit exit)
    {
        if (exit.Error is not null)
            return s_italian ? $"Server fermo: {exit.Error}" : $"Server stopped: {exit.Error}";
        return s_italian ? $"Server fermo (codice {exit.Code})" : $"Server stopped (exit code {exit.Code})";
    }

    /// <summary>
    /// The status when the server could not start
    /// </summary>
    /// <param name="reason">Why it could not start</param>
    /// <returns>The text</returns>
    public static string StartFailed(string reason) =>
        s_italian ? $"Impossibile avviare il server: {reason}" : $"Could not start the server: {reason}";

    /// <summary>
    /// The version line
    /// </summary>
    /// <param name="version">The version of LuxDSP</param>
    /// <returns>The text</returns>
    public static string Version(string version) =>
        s_italian ? $"Versione {version}" : $"Version {version}";

    #endregion

    #region Properties

    /// <summary>
    /// The status until the server answers
    /// </summary>
    public static string Starting => s_italian ? "Avvio in corso…" : "Starting…";

    /// <summary>
    /// The status while the server answers
    /// </summary>
    public static string Running => s_italian ? "In esecuzione" : "Running";

    /// <summary>
    /// The status while the server answers without a working DSP engine
    /// </summary>
    public static string EngineUnavailable =>
        s_italian ? "In esecuzione, motore DSP non disponibile" : "Running, DSP engine unavailable";

    /// <summary>
    /// The status while the server stops
    /// </summary>
    public static string Stopping => s_italian ? "Arresto in corso…" : "Stopping…";

    /// <summary>
    /// The item that opens the interface in the browser
    /// </summary>
    public static string Open => s_italian ? "Apri LuxDSP" : "Open LuxDSP";

    /// <summary>
    /// The item that stops the server and closes the app
    /// </summary>
    public static string Quit => s_italian ? "Esci" : "Quit";

    #endregion
}
