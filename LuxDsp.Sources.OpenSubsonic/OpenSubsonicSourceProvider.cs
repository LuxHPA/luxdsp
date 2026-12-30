// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging;
using System.Net;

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
    /// The server cannot be reached, with the code <c>opensubsonic_unreachable</c>, its certificate is not accepted,
    /// <c>opensubsonic_certificate_refused</c> with a <see cref="CertificateRefusedException"/> as its base, or it
    /// refuses the credentials, <c>opensubsonic_credentials_refused</c>
    /// </exception>
    public static async Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        OpenSubsonicSourceSettings settings, CancellationToken cancellationToken)
    {
        using OpenSubsonicClient client = new OpenSubsonicClient(settings);
        try
        {
            return await client.GetMusicFoldersAsync(cancellationToken);
        }
        catch (Exception error)
        {
            if (cancellationToken.IsCancellationRequested || !ServerConnection.IsFailure(error))
                throw;

            string code = error switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "opensubsonic_credentials_refused",
                HttpRequestException when error.GetBaseException() is CertificateRefusedException =>
                    "opensubsonic_certificate_refused",
                _ => "opensubsonic_unreachable",
            };
            throw new ControlException(ControlErrorKind.Unavailable, code, error);
        }
    }

    /// <inheritdoc/>
    public ISource Start(SourceSettings settings)
    {
        if (settings is not OpenSubsonicSourceSettings server)
            throw new ArgumentException(
                $"OpenSubsonic does not take the settings of {settings.Kind}", nameof(settings));

        return new OpenSubsonicSource(server, this._logger);
    }

    /// <inheritdoc/>
    public string? Problem(SourceSettings settings)
    {
        if (settings is not OpenSubsonicSourceSettings server)
            return $"OpenSubsonic does not take the settings of {settings.Kind}";
        if (!ServerHttp.IsHttp(server.Address))
            return "source.address must be an http or https address";
        if (server.Address.UserInfo.Length > 0 || server.Address.Query.Length > 0 || server.Address.Fragment.Length > 0)
            return "source.address must have no user, query or fragment";
        if (server.AcceptedCertificate is string certificate && !CertificateFingerprint.IsValid(certificate))
            return "source.accepted_certificate must be a SHA-256 fingerprint";
        if (server.MusicFolders.Any(folder => string.IsNullOrEmpty(folder.Id))
            || server.MusicFolders.DistinctBy(folder => folder.Id).Count() < server.MusicFolders.Count)
            return "source.libraries must have different ids";

        return server.Credentials.Problem(this.Name, basic: false);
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
