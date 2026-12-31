// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Queue;
using LuxHPA.Api.Json;
using System.Diagnostics;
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
    where TSettings : MusicServerSettings
    where TUpdate : M.SourceUpdate.MusicServer
{
    #region Static fields

    /// <summary>
    /// The time between two questions whether the user approved a code
    /// </summary>
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The longest wait for a server that does not answer, beyond the time the servers keep a code
    /// </summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromMinutes(15);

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
        return this.StoredFor(source, stored) is TSettings saved
            ? this.KeepLogin(source, saved)
            : throw ApiError.Unprocessable($"{this.Kind}_login_required");
    }

    /// <inheritdoc/>
    public override void Map(RouteGroupBuilder session)
    {
        base.Map(session);

        // The servers that answer on the networks of this machine
        session.MapGetAndHead($"/settings/{this.Kind}-servers", async (HttpContext http) =>
            TypedResults.Json(
                ToModels(await this._search.RunAsync(http.RequestAborted)),
                ApiJsonContext.Relaxed.ListFoundServer));

        // The code of a login, which the user approves where they are logged in. The source is saved once they do, also
        // when no page asks any more: from then on the server may refuse the token in use.
        session.MapPost($"/settings/{this.Kind}-code", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            TUpdate source = await ApiJson.ReadAsync(http, this.UpdateJson);
            StartedLogin started = await AskAsync(
                source.AcceptedCertificate,
                () => this.StartLoginAsync(source, settings.Current.Source, http.RequestAborted));
            CancellationTokenSource stop = new CancellationTokenSource();
            WaitingLogin waiting = new WaitingLogin(
                started.Code, stop, this.CompleteAsync(started, settings, sources, logger, stop.Token));
            Interlocked.Exchange(ref this._waiting, waiting)?.Stop.Cancel();
            return TypedResults.Json(started.Code, ApiJsonContext.Relaxed.LoginCode);
        });

        // Asked every few seconds: what became of the login
        session.MapPost($"/settings/{this.Kind}-code/login", async (HttpContext http) =>
        {
            WaitingLogin waiting = await this.ReadWaitingAsync(http)
                ?? throw ApiError.Unprocessable($"{this.Kind}_code_expired");
            M.LoginOutcome outcome = new M.LoginOutcome(null);
            if (waiting.Outcome.IsCompleted)
            {
                // Another login may have taken its place
                Interlocked.CompareExchange(ref this._waiting, null, waiting);
                outcome = await waiting.Outcome;
            }
            return TypedResults.Json(outcome, ApiJsonContext.Relaxed.LoginOutcome);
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
    /// Starts a login with a code, for a source <see cref="CheckSource"/> takes
    /// </summary>
    /// <param name="source">The source to save with the login</param>
    /// <param name="stored">The stored settings; <see langword="null"/> without a source</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The login</returns>
    /// <exception cref="ControlException">The failures of <see cref="ServerCalls.AskAsync"/></exception>
    /// <exception cref="SettingsUpdateException">The settings are not valid</exception>
    protected abstract Task<StartedLogin> StartLoginAsync(
        TUpdate source, SourceSettings? stored, CancellationToken cancellationToken);

    /// <summary>
    /// The stored settings of the kind of a source, at its address
    /// </summary>
    /// <param name="source">The source</param>
    /// <param name="stored">The stored settings; <see langword="null"/> without a source</param>
    /// <returns>The settings; <see langword="null"/> when the stored ones are of another server</returns>
    protected TSettings? StoredFor(TUpdate source, SourceSettings? stored) =>
        stored is TSettings saved && this.Address(saved) == AddressOf(ParseAddress(source.Address)) ? saved : null;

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
    /// Waits for the user to approve a login, and saves its source. A server that does not answer is asked again, as it
    /// may already have revoked the token in use; the failure that ends the wait is logged, since the page may be gone.
    /// </summary>
    /// <param name="started">The login</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <param name="logger">The log of the saves</param>
    /// <param name="cancellationToken">Ends the wait</param>
    /// <returns>The settings saved, or the servers of the account</returns>
    private async Task<M.LoginOutcome> CompleteAsync(
        StartedLogin started,
        SettingsStore settings,
        SourceApis sources,
        ILogger<SettingsStore> logger,
        CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            while (true)
            {
                switch (await AskAsync(started.AcceptedCertificate, FinishAsync))
                {
                    case { Source: TSettings source }:
                        return new M.LoginOutcome(await SaveAsync(source, settings, sources, logger));
                    case { Servers: IReadOnlyList<FoundServer> servers }:
                        return new M.LoginOutcome(null, ToModels(servers));
                }

                await Task.Delay(s_interval, cancellationToken);
            }
        }
        catch (ApiError error)
        {
            logger.LogWarning("login failed kind={Kind} error={Error}", this.Kind, error.Code);
            throw;
        }

        async Task<ApprovedLogin?> FinishAsync()
        {
            try
            {
                return await started.FinishAsync(cancellationToken);
            }
            catch (ControlException error)
            {
                if (error.Reason != ControlException.Unreachable || Stopwatch.GetElapsedTime(start) > s_patience)
                    throw;

                logger.LogLimited(
                    LogLevel.Warning,
                    $"login waits kind={this.Kind}",
                    $"login waits for the server kind={this.Kind} error={error.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// The models of servers to choose among
    /// </summary>
    /// <param name="servers">The servers</param>
    /// <returns>The models</returns>
    private static List<M.FoundServer> ToModels(IReadOnlyList<FoundServer> servers) =>
        [.. servers.Select(server => new M.FoundServer(server.Name, server.Address.OriginalString))];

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
    /// <param name="Outcome">The wait, which gives what became of the login</param>
    private sealed record WaitingLogin(M.LoginCode Code, CancellationTokenSource Stop, Task<M.LoginOutcome> Outcome);

    /// <summary>
    /// A login the user has not approved yet
    /// </summary>
    /// <param name="Code">The code, with the page it is typed at</param>
    /// <param name="AcceptedCertificate">
    /// The fingerprint of the certificate accepted for the server; <see langword="null"/> for none
    /// </param>
    /// <param name="FinishAsync">
    /// Logs in once the user approved the code; <see langword="null"/> before it
    /// </param>
    protected sealed record StartedLogin(
        M.LoginCode Code, string? AcceptedCertificate, Func<CancellationToken, Task<ApprovedLogin?>> FinishAsync);

    /// <summary>
    /// A login the user approved: the source to save, or the servers of the account
    /// </summary>
    /// <param name="Source">The settings to save; <see langword="null"/> while the server is to be chosen</param>
    /// <param name="Servers">The servers to choose among; <see langword="null"/> with a source</param>
    protected sealed record ApprovedLogin(TSettings? Source, IReadOnlyList<FoundServer>? Servers = null);

    #endregion
}
