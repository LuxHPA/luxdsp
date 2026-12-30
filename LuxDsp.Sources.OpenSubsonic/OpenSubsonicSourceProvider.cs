// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The provider of the music servers with the OpenSubsonic interface, of which Navidrome is the one tested
/// </summary>
public sealed class OpenSubsonicSourceProvider : ISourceProvider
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
        return await ServerCalls.AskAsync(
            SourceKind,
            async token =>
            {
                SubsonicResponse response = (await client.CallAsync("getMusicFolders", token)).Response;
                return (IReadOnlyList<MusicFolder>)[.. (response.MusicFolders?.Items ?? []).Select(
                    folder => new MusicFolder($"{folder.Id}", folder.Name ?? $"{folder.Id}"))];
            },
            cancellationToken);
    }

    /// <inheritdoc/>
    public ISource Start(SourceSettings settings)
    {
        if (settings is not OpenSubsonicSourceSettings server)
            throw new ArgumentException(
                $"OpenSubsonic does not take the settings of {settings.Kind}", nameof(settings));

        return new MusicServerSource(SourceKind, new OpenSubsonicControl(server, this._logger));
    }

    /// <inheritdoc/>
    public string? Problem(SourceSettings settings)
    {
        if (settings is not OpenSubsonicSourceSettings server)
            return $"OpenSubsonic does not take the settings of {settings.Kind}";
        return ServerAddress.Problem(server.Address) ?? server.Credentials.Problem(this.Name, basic: false);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => SourceKind;

    /// <inheritdoc/>
    public string Name => "Navidrome / OpenSubsonic";

    /// <inheritdoc/>
    public IReadOnlyList<TransportKind> Transports { get; } = [];

    #endregion
}
