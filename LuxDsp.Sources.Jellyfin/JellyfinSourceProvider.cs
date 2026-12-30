// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The provider of the Jellyfin music servers
/// </summary>
public sealed class JellyfinSourceProvider : ISourceProvider
{
    #region Constants

    /// <summary>
    /// The kind of the source
    /// </summary>
    public const string SourceKind = "jellyfin";

    #endregion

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
    public JellyfinSourceProvider(ILogger logger)
    {
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISource Start(SourceSettings settings)
    {
        if (settings is not JellyfinSourceSettings server)
            throw new ArgumentException($"Jellyfin does not take the settings of {settings.Kind}", nameof(settings));

        return new MusicServerSource(SourceKind, new JellyfinControl(server, this._logger));
    }

    /// <inheritdoc/>
    public string? Problem(SourceSettings settings)
    {
        if (settings is not JellyfinSourceSettings server)
            return $"Jellyfin does not take the settings of {settings.Kind}";
        if (server.Server.DeviceId.Length == 0)
            return "source.device_id must not be empty";
        if (server.Login.Token.Length == 0 || server.Login.UserId.Length == 0)
            return "source.login must have a user and a token";

        return ServerAddress.Problem(server.Server.Address, server.Server.AcceptedCertificate)
            ?? MusicFolder.Problem(server.MusicFolders);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => SourceKind;

    /// <inheritdoc/>
    public string Name => "Jellyfin";

    /// <inheritdoc/>
    public IReadOnlyList<TransportKind> Transports { get; } = [];

    #endregion
}
