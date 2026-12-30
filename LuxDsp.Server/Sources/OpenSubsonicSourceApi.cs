// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.OpenSubsonic;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// An OpenSubsonic server between the server and the API: the password stays in the server, and goes only to the
/// address it was saved for. The read of the music libraries lets the user choose among them, and tells the certificate
/// to accept.
/// </summary>
public sealed class OpenSubsonicSourceApi : ISourceApi
{
    #region Fields

    /// <summary>
    /// The provider, which tells the settings that are not valid
    /// </summary>
    private readonly ISourceProvider _provider;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    public OpenSubsonicSourceApi(IEnumerable<ISourceProvider> providers)
    {
        this._provider = providers.Single(provider => provider.Kind == this.Kind);
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public M.SourceSettings ToModel(SourceSettings settings)
    {
        OpenSubsonicSourceSettings server = (OpenSubsonicSourceSettings)settings;

        return new M.SourceSettings.OpenSubsonic(
            server.Address.OriginalString,
            server.Credentials.Username,
            server.AcceptedCertificate,
            Libraries(server.MusicFolders));
    }

    /// <inheritdoc/>
    public SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        M.SourceUpdate.OpenSubsonic server = (M.SourceUpdate.OpenSubsonic)update;
        if (!Uri.TryCreate(server.Address, UriKind.Absolute, out Uri? address))
            throw new SettingsUpdateException("source.address must be an address", false);

        OpenSubsonicSourceSettings? same = stored as OpenSubsonicSourceSettings;
        if (same?.Address != address)
            same = null;
        return new OpenSubsonicSourceSettings(
            address,
            server.Credentials.ToDomain(same?.Credentials),
            server.AcceptedCertificate,
            [.. server.Libraries.Select(library => new MusicFolder(library.Id, library.Name))]);
    }

    /// <inheritdoc/>
    public string Address(SourceSettings settings) => ((OpenSubsonicSourceSettings)settings).Address.AbsoluteUri;

    /// <inheritdoc/>
    public void Map(RouteGroupBuilder session)
    {
        // The music libraries of a server, saved or not, to choose the ones to show from
        session.MapPost("/settings/opensubsonic-libraries", async (HttpContext http, SettingsStore settings) =>
        {
            M.SourceUpdate.OpenSubsonic update =
                await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.SourceUpdateOpenSubsonic);
            OpenSubsonicSourceSettings server =
                (OpenSubsonicSourceSettings)this.ToDomain(update, settings.Current.Source);
            if (this._provider.Problem(server) is string problem)
                throw new SettingsUpdateException(problem, false);
            try
            {
                return TypedResults.Json(
                    Libraries(await OpenSubsonicSourceProvider.ReadMusicFoldersAsync(server, http.RequestAborted)),
                    ApiJsonContext.Relaxed.ListMusicLibrary);
            }
            catch (ControlException error)
            {
                List<ErrorParameter> parameters = new List<ErrorParameter>();
                if (error.GetBaseException() is CertificateRefusedException refused)
                {
                    parameters.Add(new ErrorParameter("certificate", refused.Fingerprint));
                    if (server.AcceptedCertificate is not null)
                        parameters.Add(new ErrorParameter("reason", "changed"));
                }
                throw ApiError.Unprocessable(error.Message, [.. parameters]);
            }
        });
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The models of music libraries
    /// </summary>
    /// <param name="folders">The libraries</param>
    /// <returns>The models</returns>
    private static List<M.MusicLibrary> Libraries(IReadOnlyList<MusicFolder> folders) =>
        [.. folders.Select(folder => new M.MusicLibrary(folder.Id, folder.Name))];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => OpenSubsonicSourceProvider.SourceKind;

    #endregion
}
