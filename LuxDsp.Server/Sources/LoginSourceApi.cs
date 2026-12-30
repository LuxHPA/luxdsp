// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxHPA.Api.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A music server the user logs in to, between the server and the API: the search of the servers of the network and the
/// login with a code, which saves the source at once. The tokens never leave LuxDSP, and go only to the address they
/// were saved for.
/// </summary>
/// <typeparam name="TSettings">The settings of the source</typeparam>
/// <typeparam name="TUpdate">The source in a save</typeparam>
public abstract class LoginSourceApi<TSettings, TUpdate> : MusicServerSourceApi<TSettings, TUpdate>
    where TSettings : SourceSettings
    where TUpdate : M.SourceUpdate.MusicServer
{
    #region Fields

    /// <summary>
    /// The search of the servers of the network
    /// </summary>
    private readonly ServerSearch _search;

    /// <summary>
    /// The login the user approves, the one started last; <see langword="null"/> without one
    /// </summary>
    private volatile StartedLogin? _started;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    /// <param name="search">The search of the servers of the network</param>
    protected LoginSourceApi(IEnumerable<ISourceProvider> providers, ServerSearch search)
        : base(providers)
    {
        this._search = search;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    /// <exception cref="ApiError">
    /// No login is stored for the address of the save, with the code <c>{kind}_login_required</c>
    /// </exception>
    public override SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        TUpdate source = (TUpdate)update;
        if (stored is not TSettings saved || this.Address(saved) != ParseAddress(source.Address).AbsoluteUri)
            throw ApiError.Unprocessable($"{this.Kind}_login_required");
        return this.KeepLogin(source, saved);
    }

    /// <inheritdoc/>
    public override void Map(RouteGroupBuilder session)
    {
        base.Map(session);

        // The servers that answer on the networks of this machine
        session.MapGetAndHead($"/settings/{this.Kind}-servers", async (HttpContext http) =>
            TypedResults.Json(
                (await this._search.RunAsync(http.RequestAborted))
                    .Select(server => new M.FoundServer(server.Name, server.Address.OriginalString))
                    .ToList(),
                ApiJsonContext.Relaxed.ListFoundServer));

        // The code of a login, which the user approves where they are logged in
        session.MapPost($"/settings/{this.Kind}-code", async (HttpContext http) =>
        {
            TUpdate source = await ApiJson.ReadAsync(http, this.UpdateJson);
            CheckSource(source);
            StartedLogin started = await AskAsync(
                source.AcceptedCertificate, () => this.StartLoginAsync(source, http.RequestAborted));
            this._started = started;
            return TypedResults.Json(started.Code, ApiJsonContext.Relaxed.LoginCode);
        });

        // Asked every few seconds: logs in the user once they approved the code
        session.MapPost($"/settings/{this.Kind}-code/login", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            M.LoginCode request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.LoginCode);
            StartedLogin? started = this._started;
            if (started?.Code.Code != request.Code)
                throw ApiError.Unprocessable($"{this.Kind}_code_expired");

            M.RuntimeSettings? saved = null;
            if (await AskAsync(started.AcceptedCertificate, () => started.FinishAsync(http.RequestAborted))
                is TSettings source)
            {
                saved = await SaveAsync(source, settings, sources, logger);
                // Another login may have taken its place
                Interlocked.CompareExchange(ref this._started, null, started);
            }
            return TypedResults.Json(new M.LoginOutcome(saved), ApiJsonContext.Relaxed.LoginOutcome);
        });
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// The settings of a save at the address of the stored login
    /// </summary>
    /// <param name="source">The source in the save</param>
    /// <param name="stored">The stored settings</param>
    /// <returns>The settings, with the stored login</returns>
    protected abstract TSettings KeepLogin(TUpdate source, TSettings stored);

    /// <summary>
    /// Starts a login with a code
    /// </summary>
    /// <param name="source">The source to save with the login, valid but for it</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The login</returns>
    /// <exception cref="ControlException">The failures of <see cref="ServerCalls.AskAsync"/></exception>
    protected abstract Task<StartedLogin> StartLoginAsync(TUpdate source, CancellationToken cancellationToken);

    /// <summary>
    /// Refuses a source to log in to whose settings are not valid
    /// </summary>
    /// <param name="source">The source</param>
    /// <exception cref="SettingsUpdateException">The settings are not valid</exception>
    protected static void CheckSource(TUpdate source) =>
        Check(ServerAddress.Problem(ParseAddress(source.Address), source.AcceptedCertificate)
            ?? MusicFolder.Problem(ToFolders(source.Libraries)));

    #endregion

    #region Nested classes

    /// <summary>
    /// A login the user has not approved yet
    /// </summary>
    /// <param name="Code">The code, with the page it is typed at</param>
    /// <param name="AcceptedCertificate">
    /// The fingerprint of the certificate accepted for the server; <see langword="null"/> for none
    /// </param>
    /// <param name="FinishAsync">
    /// Logs in once the user approved the code, and gives the settings to save; <see langword="null"/> before it
    /// </param>
    protected sealed record StartedLogin(
        M.LoginCode Code, string? AcceptedCertificate, Func<CancellationToken, Task<TSettings?>> FinishAsync);

    #endregion
}
