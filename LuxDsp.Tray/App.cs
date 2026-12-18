// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;

namespace LuxDsp.Tray;

/// <summary>
/// The tray app: an icon in the notification area on Windows and in the menu bar on macOS, no window. It starts the
/// server as a child process, shows its status, opens the interface in the browser and stops the server on Quit
/// </summary>
public sealed class App : Application
{
    #region Static fields

    /// <summary>
    /// The interval between two reads of the health of the server
    /// </summary>
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The time the server has to stop in order on Quit: its own shutdown takes at most twice ten seconds
    /// </summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(25);

    #endregion

    #region Fields

    /// <summary>
    /// The environment and the addresses of the server
    /// </summary>
    private readonly ServerSettings _settings;

    /// <summary>
    /// Ends the reads of the health on Quit
    /// </summary>
    private readonly CancellationTokenSource _quit = new CancellationTokenSource();

    /// <summary>
    /// The status line of the menu
    /// </summary>
    private readonly NativeMenuItem _status = new NativeMenuItem { IsEnabled = false };

    /// <summary>
    /// The server, <see langword="null"/> when it could not start
    /// </summary>
    private ServerProcess? _server;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the app for the server described by <paramref name="settings"/>
    /// </summary>
    /// <param name="settings">The environment and the addresses of the server</param>
    public App(ServerSettings settings)
    {
        this._settings = settings;
        this.Name = "LuxDSP";
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Opens the interface of the server in the default browser
    /// </summary>
    /// <param name="url">The address of the interface</param>
    public static void OpenAdmin(Uri url) =>
        Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose();

    /// <summary>
    /// Loads the theme: on Windows the menu of the icon is an Avalonia window, whose items have no look without one
    /// </summary>
    public override void Initialize() =>
        this.Styles.Add(new FluentTheme());

    /// <summary>
    /// Builds the icon and its menu, then starts the server
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        // The app runs only with the desktop lifetime that Program starts
        if (this.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("the tray app needs the classic desktop lifetime");
        this._status.Header = Texts.Starting;
        NativeMenuItem open = new NativeMenuItem(Texts.Open);
        open.Click += (_, _) => OpenAdmin(this._settings.AdminUrl);
        NativeMenuItem version = new NativeMenuItem(Texts.Version(
            typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion))
        {
            IsEnabled = false,
        };
        NativeMenuItem quit = new NativeMenuItem(Texts.Quit);
        quit.Click += async (_, _) => await this.QuitAsync(desktop);

        // On macOS the icon is a template: the menu bar draws it in its own colors
        TrayIcon tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri(OperatingSystem.IsMacOS()
                ? "avares://luxdsp-tray/Assets/tray-macos.png"
                : "avares://luxdsp-tray/Assets/luxdsp.ico"))),
            ToolTipText = "LuxDSP",
            Menu = [this._status, open, new NativeMenuItemSeparator(), version, new NativeMenuItemSeparator(), quit],
        };
        MacOSProperties.SetIsTemplateIcon(tray, true);
        // On Windows the left click opens the interface and the right click the menu; on macOS a click opens the menu
        if (OperatingSystem.IsWindows())
            tray.Clicked += (_, _) => OpenAdmin(this._settings.AdminUrl);
        TrayIcon.SetIcons(this, [tray]);

        // Opening the app again while it runs, which macOS turns into a reopen of this one, opens the interface
        IActivatableLifetime? activation = this.TryGetFeature<IActivatableLifetime>();
        if (activation is not null)
        {
            activation.Activated += (_, activated) =>
            {
                if (activated.Kind == ActivationKind.Reopen)
                    OpenAdmin(this._settings.AdminUrl);
            };
        }

        string executable = Path.Combine(AppContext.BaseDirectory, "server", OperatingSystem.IsWindows() ? "luxdsp.exe" : "luxdsp");
        try
        {
            this._server = ServerProcess.Start(executable, this._settings);
        }
        catch (Exception error)
        {
            this._status.Header = Texts.StartFailed(error.Message);
            base.OnFrameworkInitializationCompleted();
            return;
        }
        _ = this.WatchAsync(this._server);
        base.OnFrameworkInitializationCompleted();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Shows the status of the server: its health while it runs, then why it stopped
    /// </summary>
    /// <param name="server">The running server</param>
    private async Task WatchAsync(ServerProcess server)
    {
        Task<ServerExit> exited = server.WaitForExitAsync();
        using HttpClient http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = HealthInterval };
        while (!exited.IsCompleted && !this._quit.IsCancellationRequested)
        {
            try
            {
                using JsonDocument health = JsonDocument.Parse(await http.GetStringAsync(this._settings.HealthUrl, this._quit.Token));
                this.SetStatus(health.RootElement.GetProperty("audio_ready").GetBoolean() ? Texts.Running : Texts.EngineUnavailable);
            }
            catch (HttpRequestException)
            {
                // The server is not listening yet, or no longer
            }
            catch (TaskCanceledException)
            {
                // A read past the interval, or Quit
            }
            await Task.WhenAny(exited, Task.Delay(HealthInterval, this._quit.Token));
        }
        ServerExit exit = await exited;
        if (this._quit.IsCancellationRequested)
            return;
        // The server reports every failure with exit code 1: a port taken by another program is told apart here, so
        // the status names it in the language of the menu
        IPEndPoint? listener = this._settings.Listener;
        this.SetStatus(exit.Code != 0 && listener is not null && IsTaken(listener) ? Texts.PortInUse(listener.Port) : Texts.Stopped(exit));
    }

    /// <summary>
    /// Whether another program listens on <paramref name="listener"/>
    /// </summary>
    /// <param name="listener">The listener of the server</param>
    /// <returns>Whether the address is taken</returns>
    private static bool IsTaken(IPEndPoint listener)
    {
        TcpListener probe = new TcpListener(listener);
        try
        {
            probe.Start();
            return false;
        }
        catch (SocketException error)
        {
            return error.SocketErrorCode == SocketError.AddressAlreadyInUse;
        }
        finally
        {
            probe.Stop();
        }
    }

    /// <summary>
    /// Shows <paramref name="text"/> in the status line
    /// </summary>
    /// <param name="text">The status</param>
    private void SetStatus(string text) =>
        Dispatcher.UIThread.Post(() => this._status.Header = text);

    /// <summary>
    /// Stops the server in order and closes the app
    /// </summary>
    /// <param name="desktop">The lifetime of the app</param>
    private async Task QuitAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (this._quit.IsCancellationRequested)
            return;
        await this._quit.CancelAsync();
        this._status.Header = Texts.Stopping;
        if (this._server is not null)
            await this._server.StopAsync(StopTimeout);
        desktop.Shutdown();
    }

    #endregion
}
