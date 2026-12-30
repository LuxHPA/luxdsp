// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.Plex;
using LuxHPA.Api.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A Plex server between the server and the API: the user types the code of a login at <c>plex.tv</c>, whose account
/// gives the token of the server
/// </summary>
public sealed class PlexSourceApi : LoginSourceApi<PlexSourceSettings, M.SourceUpdate.Plex>
{
    #region Fields

    /// <summary>
    /// Asks <c>plex.tv</c> and the servers
    /// </summary>
    private readonly PlexAccess _access;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    /// <param name="access">Asks <c>plex.tv</c> and the servers</param>
    public PlexSourceApi(IEnumerable<ISourceProvider> providers, PlexAccess access)
        : base(providers, PlexAccess.Search)
    {
        this._access = access;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override M.SourceSettings ToModel(SourceSettings settings)
    {
        PlexSourceSettings source = (PlexSourceSettings)settings;

        return new M.SourceSettings.Plex(
            source.Server.Address.OriginalString,
            source.Server.AcceptedCertificate,
            ToModels(source.MusicFolders));
    }

    /// <inheritdoc/>
    public override string Address(SourceSettings settings) =>
        ((PlexSourceSettings)settings).Server.Address.AbsoluteUri;

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override PlexSourceSettings KeepLogin(M.SourceUpdate.Plex source, PlexSourceSettings stored) =>
        new PlexSourceSettings(
            stored.Server with
            {
                Address = ParseAddress(source.Address),
                AcceptedCertificate = source.AcceptedCertificate,
            },
            stored.Login,
            ToFolders(source.Libraries));

    /// <inheritdoc/>
    protected override async Task<StartedLogin> StartLoginAsync(
        M.SourceUpdate.Plex source, CancellationToken cancellationToken)
    {
        PlexServer server = await this._access.GetServerAsync(
            ParseAddress(source.Address), source.AcceptedCertificate, cancellationToken);
        PlexPin pin = await this._access.StartPinAsync(cancellationToken);
        return new StartedLogin(
            new M.LoginCode(pin.Code, pin.Link.AbsoluteUri),
            server.AcceptedCertificate,
            async token => await this._access.FinishPinAsync(pin.Id, token) is string accountToken
                ? new PlexSourceSettings(
                    server,
                    await this._access.LogInAsync(server, accountToken, token),
                    ToFolders(source.Libraries))
                : null);
    }

    /// <inheritdoc/>
    protected override Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        PlexSourceSettings settings, CancellationToken cancellationToken) =>
        this._access.ReadMusicFoldersAsync(settings.Server, settings.Login, cancellationToken);

    /// <inheritdoc/>
    protected override string? AcceptedCertificate(PlexSourceSettings settings) => settings.Server.AcceptedCertificate;

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override JsonTypeInfo<M.SourceUpdate.Plex> UpdateJson => ApiJsonContext.Relaxed.SourceUpdatePlex;

    #endregion
}
