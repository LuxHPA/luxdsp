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
    /// The server cannot be reached, with the code <c>opensubsonic_unreachable</c>, its certificate is not recognised,
    /// <c>opensubsonic_certificate_refused</c>, or it refuses the credentials,
    /// <c>opensubsonic_credentials_refused</c>
    /// </exception>
    public static async Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        OpenSubsonicSourceSettings settings, CancellationToken cancellationToken)
    {
        using OpenSubsonicClient client = new OpenSubsonicClient(settings);
        try
        {
            SubsonicResponse response = (await client.CallAsync("getMusicFolders", cancellationToken)).Response;
            return [.. (response.MusicFolders?.Items ?? []).Select(
                folder => new MusicFolder($"{folder.Id}", folder.Name ?? $"{folder.Id}"))];
        }
        catch (Exception error)
        {
            if (cancellationToken.IsCancellationRequested || !ServerConnection.IsFailure(error))
                throw;

            string code = error switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "opensubsonic_credentials_refused",
                HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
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
        if (!server.Address.IsAbsoluteUri || (
            server.Address.Scheme != Uri.UriSchemeHttp && server.Address.Scheme != Uri.UriSchemeHttps))
            return "source.address must be an http or https address";
        if (server.Address.UserInfo.Length > 0 || server.Address.Query.Length > 0 || server.Address.Fragment.Length > 0)
            return "source.address must have no user, query or fragment";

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

/// <summary>
/// A music library of the server
/// </summary>
/// <param name="Id">The id, as in <see cref="OpenSubsonicSourceSettings.MusicFolders"/></param>
/// <param name="Name">The name</param>
public sealed record MusicFolder(string Id, string Name);
