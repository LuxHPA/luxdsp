// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.Queue;

namespace LuxDsp.Server.Settings;

/// <summary>
/// The source of the stored settings, started by the provider of its kind; none while the settings have no source. A
/// change of the source stops it and starts the new one the first time it is asked for, so that a player or a session that comes right after a change gets the
/// new source; the service asks for it at every change of the settings, so that the new source connects at once.
/// <see cref="Changed"/> is published when the source changes, and when the state or the players of its control change
/// </summary>
public sealed partial class SourceHost : BackgroundService
{
    #region Fields

    /// <summary>
    /// The providers of the sources, by kind
    /// </summary>
    private readonly Dictionary<string, ISourceProvider> _providers;

    /// <summary>
    /// The stored settings, which name the source
    /// </summary>
    private readonly SettingsStore _settings;

    /// <summary>
    /// The log of the changes of source
    /// </summary>
    private readonly ILogger<SourceHost> _logger;

    /// <summary>
    /// Serializes the change of source
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The settings <see cref="_active"/> was started with, <see langword="null"/> without a source
    /// </summary>
    private SourceSettings? _running;

    /// <summary>
    /// The settings of <see cref="_active"/> with the access its music server renewed, with which it goes on also when
    /// it is asked for right after they are stored; <see langword="null"/> without a renewed access
    /// </summary>
    private SourceSettings? _renewed;

    /// <summary>
    /// The source started last, or <see langword="null"/> before the first one and without a source
    /// </summary>
    private ISource? _active;

    #endregion

    #region Constructor

    /// <summary>
    /// The sources the stored settings may name
    /// </summary>
    /// <param name="providers">The providers of the sources, one per kind</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="logger">The log of the changes of source</param>
    public SourceHost(IEnumerable<ISourceProvider> providers, SettingsStore settings, ILogger<SourceHost> logger)
    {
        this._providers = providers.ToDictionary(provider => provider.Kind);
        this._settings = settings;
        this._logger = logger;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                ulong settings = this._settings.Playback.Current.Version;
                IPlayerControl? control = this.Control;
                List<Task> changes = new List<Task> { this._settings.Playback.ChangedSince(settings) };
                if (control is not null)
                {
                    changes.Add(control.State.ChangedSince(control.State.Current.Version));
                    changes.Add(control.Players.ChangedSince(control.Players.Current.Version));
                }
                Task changed = await Task.WhenAny(changes).WaitAsync(stoppingToken);
                if (changed != changes[0])
                    this.Changed.Publish(this.Changed.Current.Value + 1);
            }
        }
        catch (OperationCanceledException)
        {
            if (!stoppingToken.IsCancellationRequested)
                throw;
            // The source stays the active one, stopped: nothing starts another after the shutdown
            ISource? active;
            lock (this._gate)
            {
                active = this._active;
            }
            if (active is not null)
                await active.DisposeAsync();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Raises <see cref="PlayerChanged"/> for a player of the control of the active source
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    private void OnPlayerChanged(string playerId) => this.PlayerChanged?.Invoke(playerId);

    /// <summary>
    /// Stores the access the music server of a source renewed, with which the source goes on
    /// </summary>
    /// <param name="source">The source</param>
    /// <param name="renewed">Its settings with the renewed access</param>
    private async Task RenewAsync(ISource source, SourceSettings renewed)
    {
        SourceSettings running;
        lock (this._gate)
        {
            if (this._active != source)
                return;

            running = this._running!;
            this._renewed = renewed;
        }
        try
        {
            await this._settings.RenewSourceAsync(running, renewed);
            lock (this._gate)
            {
                if (this._running == running)
                    this._running = renewed;
            }
        }
        catch (Exception error)
        {
            LogAccessNotStored(this._logger, error.Message);
        }
    }

    /// <summary>
    /// Logs a renewed access that was not stored: the source goes on with it until it stops
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "renewed access to the source not stored error={Error}")]
    private static partial void LogAccessNotStored(ILogger logger, string error);

    /// <summary>
    /// Logs the start of a new source
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="source">The kind of the source</param>
    /// <param name="control">Whether the source has a control</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "source of the server changed source={Source} control={Control}")]
    private static partial void LogSourceChanged(ILogger logger, string source, bool control);

    /// <summary>
    /// Logs a source that failed while it stopped
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "source of the server not stopped cleanly error={Error}")]
    private static partial void LogSourceNotStopped(ILogger logger, string error);

    #endregion

    #region Properties

    /// <summary>
    /// Published when the source changes, and when the state or the players of its control change
    /// </summary>
    public Watch<ulong> Changed { get; } = new Watch<ulong>(0);

    /// <summary>
    /// The source of the stored settings, or <see langword="null"/> while they have none
    /// </summary>
    public ISource? Active
    {
        get
        {
            ISource? stopped;
            ISource? active;
            lock (this._gate)
            {
                SourceSettings? source = this._settings.Current.Source;
                if (source is not null && source == this._renewed)
                    this._running = source;
                if (source == this._running)
                    return this._active;

                stopped = this._active;
                if ((stopped as IControlSource)?.Control is IPlayerControl previous)
                    previous.PlayerChanged -= this.OnPlayerChanged;
                this._running = source;
                this._renewed = null;
                active = source is null ? null : this._providers[source.Kind].Start(source);
                this._active = active;
                if (active is MusicServerSource server)
                    server.Renewed += renewed => _ = this.RenewAsync(server, renewed);
                if ((active as IControlSource)?.Control is IPlayerControl control)
                    control.PlayerChanged += this.OnPlayerChanged;
            }

            if (active is not null)
                LogSourceChanged(this._logger, active.Kind, (active as IControlSource)?.Control is not null);
            if (stopped is not null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await stopped.DisposeAsync();
                    }
                    catch (Exception error)
                    {
                        LogSourceNotStopped(this._logger, error.Message);
                    }
                });
            }
            this.Changed.Publish(this.Changed.Current.Value + 1);
            return active;
        }
    }

    /// <summary>
    /// The name of the music server of the active source, as the interfaces show it; <see langword="null"/> without a
    /// source
    /// </summary>
    public string? MusicServerName => this.Active is ISource active ? this._providers[active.Kind].Name : null;

    /// <summary>
    /// The control of the active source, or <see langword="null"/> when it has none or there is no source
    /// </summary>
    public IPlayerControl? Control => (this.Active as IControlSource)?.Control;

    /// <summary>
    /// The state of the control, <see cref="ControlState.None"/> without one
    /// </summary>
    public ControlState State => this.Control?.State.Current.Value ?? ControlState.None;

    #endregion

    #region Events

    /// <summary>
    /// Raised with the id of a followed player of the control of the active source whose snapshot changed
    /// </summary>
    public event Action<string>? PlayerChanged;

    #endregion
}
