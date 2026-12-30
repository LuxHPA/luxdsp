// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The provider of the Plex music servers
/// </summary>
public sealed class PlexSourceProvider : MusicServerProvider<PlexSourceSettings>
{
    #region Constants

    /// <summary>
    /// The kind of the source
    /// </summary>
    public const string SourceKind = "plex";

    #endregion

    #region Fields

    /// <summary>
    /// The log of the controls
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The addresses of plex.tv
    /// </summary>
    private readonly PlexTvAddresses _plexTv;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the provider
    /// </summary>
    /// <param name="logger">The log of the controls</param>
    public PlexSourceProvider(ILogger logger) : this(logger, PlexTvAddresses.Real)
    {
    }

    /// <summary>
    /// Creates the provider with other addresses of plex.tv
    /// </summary>
    /// <param name="logger">The log of the controls</param>
    /// <param name="plexTv">The addresses of plex.tv</param>
    internal PlexSourceProvider(ILogger logger, PlexTvAddresses plexTv)
    {
        this._logger = logger;
        this._plexTv = plexTv;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override MusicServerControl StartControl(PlexSourceSettings settings) =>
        new PlexControl(settings, this._plexTv, this._logger);

    /// <inheritdoc/>
    protected override string? ServerProblem(PlexSourceSettings settings)
    {
        if (settings.Server.Id.Length == 0 || settings.Server.ClientId.Length == 0)
            return "source.server must have the ids of the server and of LuxDSP";
        if (settings.Login is PlexLogin login && (login.AccountToken.Length == 0 || login.ServerToken.Length == 0))
            return "source.login must have the tokens of the account and of the server";

        return ServerAddress.Problem(settings.Server.Address, settings.Server.AcceptedCertificate);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => SourceKind;

    /// <inheritdoc/>
    public override string Name => "Plex";

    #endregion
}
