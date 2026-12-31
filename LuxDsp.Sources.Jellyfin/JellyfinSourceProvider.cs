// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The provider of the Jellyfin music servers
/// </summary>
public sealed class JellyfinSourceProvider : MusicServerProvider<JellyfinSourceSettings>
{
    #region Constants

    /// <summary>
    /// The kind of the source
    /// </summary>
    public const string SourceKind = "jellyfin";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the provider
    /// </summary>
    /// <param name="logger">The log of the controls</param>
    public JellyfinSourceProvider(ILogger logger) : base(logger)
    {
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override MusicServerControl StartControl(JellyfinSourceSettings settings, ILogger logger) =>
        new JellyfinControl(settings, logger);

    /// <inheritdoc/>
    protected override string? AccessProblem(JellyfinSourceSettings settings)
    {
        if (settings.Server.DeviceId.Length == 0)
            return "source.device_id must not be empty";
        if (settings.Login.Token.Length == 0 || settings.Login.UserId.Length == 0)
            return "source.login must have a user and a token";

        return null;
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => SourceKind;

    /// <inheritdoc/>
    public override string Name => "Jellyfin";

    #endregion
}
