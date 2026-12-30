// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The provider of the music servers with the OpenSubsonic interface, of which Navidrome is the one tested
/// </summary>
public sealed class OpenSubsonicSourceProvider : MusicServerProvider<OpenSubsonicSourceSettings>
{
    #region Constants

    /// <summary>
    /// The kind of the source
    /// </summary>
    public const string SourceKind = "opensubsonic";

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
    public OpenSubsonicSourceProvider(ILogger logger)
    {
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the music libraries of a server, with settings not saved yet
    /// </summary>
    /// <param name="settings">The settings, without a problem</param>
    /// <param name="cancellationToken">Cancels the reading</param>
    /// <returns>The libraries the user has access to</returns>
    /// <exception cref="ControlException">
    /// The failures of <see cref="ServerCalls.AskAsync"/>
    /// </exception>
    public static async Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        OpenSubsonicSourceSettings settings, CancellationToken cancellationToken)
    {
        using OpenSubsonicClient client = new OpenSubsonicClient(settings);
        return await ServerCalls.AskAsync(SourceKind, client.GetMusicFoldersAsync, cancellationToken);
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override MusicServerControl StartControl(OpenSubsonicSourceSettings settings) =>
        new OpenSubsonicControl(settings, this._logger);

    /// <inheritdoc/>
    protected override string? ServerProblem(OpenSubsonicSourceSettings settings) =>
        ServerAddress.Problem(settings.Address, settings.AcceptedCertificate)
        ?? settings.Credentials.Problem(this.Name, basic: false);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => SourceKind;

    /// <inheritdoc/>
    public override string Name => "Navidrome / OpenSubsonic";

    #endregion
}
