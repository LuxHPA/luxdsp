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
    #region Static fields

    /// <summary>
    /// The time between two questions whether the user approved a code
    /// </summary>
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(2);

    #endregion

    #region Fields

    /// <summary>
    /// The search of the servers of the network
    /// </summary>
    private readonly ServerSearch _search;

    /// <summary>
    /// The login that waits for the user, the one started last; <see langword="null"/> without one
    /// </summary>
    private WaitingLogin? _waiting;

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
        if (stored is not TSettings saved || this.Address(saved) != AddressOf(ParseAddress(source.Address)))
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

        // The code of a login, which the user approves where they are logged in. The source is saved once they do, also
        // when no page asks any more: from then on the server may refuse the token in use.
        session.MapPost($"/settings/{this.Kind}-code", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            TUpdate source = await ApiJson.ReadAsync(http, this.UpdateJson);
            CheckSource(source);
            StartedLogin started = await AskAsync(
                source.AcceptedCertificate, () => this.StartLoginAsync(source, http.RequestAborted));
            CancellationTokenSource stop = new CancellationTokenSource();
            WaitingLogin waiting = new WaitingLogin(
                started.Code, stop, CompleteAsync(started, settings, sources, logger, stop.Token));
            Interlocked.Exchange(ref this._waiting, waiting)?.Stop.Cancel();
            return TypedResults.Json(started.Code, ApiJsonContext.Relaxed.LoginCode);
        });

        // Asked every few seconds: what became of the login
        session.MapPost($"/settings/{this.Kind}-code/login", async (HttpContext http) =>
        {
            WaitingLogin waiting = await this.ReadWaitingAsync(http)
                ?? throw ApiError.Unprocessable($"{this.Kind}_code_expired");
            M.RuntimeSettings? saved = null;
            if (waiting.Saving.IsCompleted)
            {
                // Another login may have taken its place
                Interlocked.CompareExchange(ref this._waiting, null, waiting);
                saved = await waiting.Saving;
            }
            return TypedResults.Json(new M.LoginOutcome(saved), ApiJsonContext.Relaxed.LoginOutcome);
        });

        // The user no longer wants the login
        session.MapPost($"/settings/{this.Kind}-code/cancel", async (HttpContext http) =>
        {
            if (await this.ReadWaitingAsync(http) is WaitingLogin waiting)
            {
                Interlocked.CompareExchange(ref this._waiting, null, waiting);
                await waiting.Stop.CancelAsync();
            }
            return TypedResults.NoContent();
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

    #region Private methods

    /// <summary>
    /// Waits for the user to approve a login, and saves its source
    /// </summary>
    /// <param name="started">The login</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <param name="logger">The log of the saves</param>
    /// <param name="cancellationToken">Ends the wait</param>
    /// <returns>The settings saved</returns>
    private static async Task<M.RuntimeSettings> CompleteAsync(
        StartedLogin started,
        SettingsStore settings,
        SourceApis sources,
        ILogger<SettingsStore> logger,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            if (await AskAsync(started.AcceptedCertificate, () => started.FinishAsync(cancellationToken))
                is TSettings source)
                return await SaveAsync(source, settings, sources, logger);

            await Task.Delay(s_interval, cancellationToken);
        }
    }

    /// <summary>
    /// The login that waits with the code of a request
    /// </summary>
    /// <param name="http">The request</param>
    /// <returns>The login; <see langword="null"/> when none waits with the code</returns>
    private async Task<WaitingLogin?> ReadWaitingAsync(HttpContext http)
    {
        M.LoginCode request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.LoginCode);
        WaitingLogin? waiting = Volatile.Read(ref this._waiting);
        return waiting?.Code.Code == request.Code ? waiting : null;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A login that waits for the user
    /// </summary>
    /// <param name="Code">The code</param>
    /// <param name="Stop">Ends the wait</param>
    /// <param name="Saving">The wait, which gives the settings saved</param>
    private sealed record WaitingLogin(
        M.LoginCode Code, CancellationTokenSource Stop, Task<M.RuntimeSettings> Saving);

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
