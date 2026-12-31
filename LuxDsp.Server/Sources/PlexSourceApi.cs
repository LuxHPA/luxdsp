// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Plex;
using LuxHPA.Api.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A Plex server between the server and the API: the user types the code of a login at <c>plex.tv</c>, whose account
/// gives the token of the server. A login without an address gives the servers of the account, and the choice of one
/// saves the source.
/// </summary>
public sealed class PlexSourceApi : LoginSourceApi<PlexSourceSettings, M.SourceUpdate.Plex>
{
    #region Fields

    /// <summary>
    /// Asks <c>plex.tv</c> and the servers
    /// </summary>
    private readonly PlexAccess _access;

    /// <summary>
    /// The account whose server is to be chosen, of the login approved last; <see langword="null"/> without one
    /// </summary>
    private ApprovedAccount? _account;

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
            source.Address.OriginalString,
            source.AcceptedCertificate,
            ToModels(source.MusicFolders));
    }

    /// <inheritdoc/>
    public override void Map(RouteGroupBuilder session)
    {
        base.Map(session);

        // The server chosen among those of the account; the account stays for another choice until one is saved
        session.MapPost("/settings/plex-login", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            M.PlexServerLogin request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlexServerLogin);
            CheckSource(request.Source);
            ApprovedAccount? account = Volatile.Read(ref this._account);
            if (account?.Code != request.Code.Code)
                throw ApiError.Unprocessable("plex_code_expired");

            PlexSourceSettings source = await AskAsync(request.Source.AcceptedCertificate, async () =>
                await this.LogInAsync(
                    await this._access.ChooseServerAsync(
                        ParseAddress(request.Source.Address),
                        request.Source.AcceptedCertificate,
                        account.Token,
                        http.RequestAborted),
                    account.Token,
                    request.Source,
                    http.RequestAborted));
            M.RuntimeSettings saved = await SaveAsync(source, settings, sources, logger);
            Interlocked.CompareExchange(ref this._account, null, account);
            return TypedResults.Json(saved, ApiJsonContext.Relaxed.RuntimeSettings);
        });
    }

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
        M.SourceUpdate.Plex source, SourceSettings? stored, CancellationToken cancellationToken)
    {
        PlexServer? server = null;
        if (source.Address.Length > 0)
        {
            CheckSource(source);
            // A server chosen among those of the account keeps its other addresses
            server = this.StoredFor(source, stored) is { Server.OtherAddresses.Count: > 0 } saved
                ? await this._access.ReachServerAsync(this.KeepLogin(source, saved).Server, cancellationToken)
                : await this._access.GetServerAsync(
                    ParseAddress(source.Address), source.AcceptedCertificate, cancellationToken);
        }
        PlexPin pin = await this._access.StartPinAsync(cancellationToken);
        return new StartedLogin(
            new M.LoginCode(pin.Code, pin.Link.AbsoluteUri),
            source.AcceptedCertificate,
            async token =>
            {
                if (await this._access.FinishPinAsync(pin.Id, token) is not string accountToken)
                    return null;
                if (server is not null)
                    return new ApprovedLogin(await this.LogInAsync(server, accountToken, source, token));

                IReadOnlyList<FoundServer> servers = await this._access.GetServersAsync(accountToken, token);
                Volatile.Write(ref this._account, new ApprovedAccount(pin.Code, accountToken));
                return new ApprovedLogin(null, servers);
            });
    }

    /// <inheritdoc/>
    protected override Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        PlexSourceSettings settings, CancellationToken cancellationToken) =>
        this._access.ReadMusicFoldersAsync(settings.Server, settings.Login, cancellationToken);

    #endregion

    #region Private methods

    /// <summary>
    /// Logs an account in to the server of a source
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="accountToken">The token of the account</param>
    /// <param name="source">The source</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The settings of the source</returns>
    private async Task<PlexSourceSettings> LogInAsync(
        PlexServer server, string accountToken, M.SourceUpdate.Plex source, CancellationToken cancellationToken) =>
        new PlexSourceSettings(
            server,
            await this._access.LogInAsync(server, accountToken, cancellationToken),
            ToFolders(source.Libraries));

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override JsonTypeInfo<M.SourceUpdate.Plex> UpdateJson => ApiJsonContext.Relaxed.SourceUpdatePlex;

    #endregion

    #region Nested classes

    /// <summary>
    /// An account the user approved the login of
    /// </summary>
    /// <param name="Code">The code of the login</param>
    /// <param name="Token">The token of the account</param>
    private sealed record ApprovedAccount(string Code, string Token);

    #endregion
}
