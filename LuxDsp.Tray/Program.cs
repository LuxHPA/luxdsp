// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Desktop;
using LuxHPA.Tray;
using System.Text.Json;

namespace LuxDsp.Tray;

/// <summary>
/// The entry point of the tray app
/// </summary>
public static class Program
{
    #region Public methods

    /// <summary>
    /// Runs the tray app of LuxDSP
    /// </summary>
    /// <param name="args">The arguments of the app, none</param>
    /// <returns>The exit code</returns>
    [STAThread]
    public static int Main(string[] args) =>
        TrayProgram.Run(new TrayProduct("LuxDSP", "luxdsp", 8790) { HealthPath = "api/health", Limit = EngineLimit }, args);

    #endregion

    #region Private methods

    /// <summary>
    /// The status while the server answers without a working DSP engine
    /// </summary>
    /// <param name="health">The answer of the health route</param>
    /// <returns>The status, or <see langword="null"/> while the engine works</returns>
    private static string? EngineLimit(string health)
    {
        using JsonDocument document = JsonDocument.Parse(health);
        return document.RootElement.GetProperty("audio_ready").GetBoolean()
            ? null
            : Texts.Of("Running, DSP engine unavailable", "In esecuzione, motore DSP non disponibile");
    }

    #endregion
}
