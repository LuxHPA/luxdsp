// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;

namespace LuxDsp.Tray;

/// <summary>
/// The entry point of the tray app
/// </summary>
public static class Program
{
    #region Public methods

    /// <summary>
    /// Starts the tray app, once per user: a second start opens the interface of the running one and ends
    /// </summary>
    /// <param name="args">The arguments of the app, none</param>
    /// <returns>The exit code</returns>
    [STAThread]
    public static int Main(string[] args)
    {
        ServerSettings settings = ServerSettings.FromEnvironment();
        Directory.CreateDirectory(settings.DataDirectory);
        FileStream instance;
        try
        {
            instance = new FileStream(
                Path.Combine(settings.DataDirectory, "luxdsp-tray.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException)
        {
            App.OpenAdmin(settings.AdminUrl);
            return 0;
        }
        using (instance)
        {
            return AppBuilder.Configure(() => new App(settings))
                .UsePlatformDetect()
                .With(new MacOSPlatformOptions { ShowInDock = false })
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
    }

    #endregion
}
