// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The provider of the music servers of a kind whose players LuxDSP keeps the queues of
/// </summary>
/// <typeparam name="TSettings">The settings of a server</typeparam>
public abstract class MusicServerProvider<TSettings> : ISourceProvider where TSettings : MusicServerSettings
{
    #region Fields

    /// <summary>
    /// The log of the controls
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the provider
    /// </summary>
    /// <param name="logger">The log of the controls</param>
    protected MusicServerProvider(ILogger logger)
    {
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISource Start(SourceSettings settings)
    {
        if (settings is not TSettings server)
            throw new ArgumentException(this.Mismatch(settings), nameof(settings));

        return new MusicServerSource(this.Kind, this.StartControl(server, this._logger));
    }

    /// <inheritdoc/>
    public string? Problem(SourceSettings settings) => settings is TSettings server
        ? ServerAddress.Problem(server.Address, server.AcceptedCertificate)
            ?? this.AccessProblem(server)
            ?? MusicFolder.Problem(server.MusicFolders)
        : this.Mismatch(settings);

    #endregion

    #region Protected methods

    /// <summary>
    /// Starts the control of a server
    /// </summary>
    /// <param name="settings">The settings, without a problem</param>
    /// <param name="logger">The log of the control</param>
    /// <returns>The control, which connects in the background</returns>
    protected abstract MusicServerControl StartControl(TSettings settings, ILogger logger);

    /// <summary>
    /// Why settings do not give an access to their server
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <returns>The problem; <see langword="null"/> without one</returns>
    protected abstract string? AccessProblem(TSettings settings);

    #endregion

    #region Private methods

    /// <summary>
    /// The problem of the settings of another kind
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <returns>The problem</returns>
    private string Mismatch(SourceSettings settings) => $"{this.Name} does not take the settings of {settings.Kind}";

    #endregion

    #region Properties

    /// <inheritdoc/>
    public abstract string Kind { get; }

    /// <inheritdoc/>
    public abstract string Name { get; }

    /// <inheritdoc/>
    public IReadOnlyList<TransportKind> Transports { get; } = [];

    #endregion
}
