// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using LuxHPA.Api;
using LuxHPA.Api.Client;
using LuxHPA.Api.Json;
using System.Net;
using System.Text.Json;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The administrator session and the first-start state. The session is an HttpOnly cookie of the browser: the host's
/// <see cref="HttpClient"/> sends the session the pages started with, and the login and the logout run in the browser,
/// which keeps the cookie they set, before the pages start again. The CSRF token is kept in memory only
/// </summary>
public sealed class AuthState
{
    #region Fields

    /// <summary>
    /// The client of the server API, with the session of the pages
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// The browser, which sends the login and the logout
    /// </summary>
    private readonly DspScript _page;

    /// <summary>
    /// The navigation of the pages, which start again when a session ended
    /// </summary>
    private readonly NavigationManager _navigation;

    /// <summary>
    /// Where an unreachable server is reported
    /// </summary>
    private readonly ILogger<AuthState> _logger;

    /// <summary>
    /// The restore in flight, shared by the calls made meanwhile
    /// </summary>
    private Task? _restoring;

    /// <summary>
    /// The pages have had a session since they started
    /// </summary>
    private bool _opened;

    /// <summary>
    /// The session ended and the pages asked the browser to start again: until they do, no session is restored
    /// </summary>
    private bool _reloading;

    /// <summary>
    /// The browser already tried its refresh cookie since the pages started
    /// </summary>
    private bool _refreshed;

    #endregion

    #region Constructor

    /// <summary>
    /// Builds the session state of the pages
    /// </summary>
    /// <param name="http">The client of the server API, with the session of the pages</param>
    /// <param name="page">The browser, which sends the login and the logout</param>
    /// <param name="navigation">The navigation of the pages, which start again when a session ended</param>
    /// <param name="logger">Where an unreachable server is reported</param>
    public AuthState(HttpClient http, DspScript page, NavigationManager navigation, ILogger<AuthState> logger)
    {
        this._http = http;
        this._page = page;
        this._navigation = navigation;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Restores the session and tells whether one exists; with the server out of reach it keeps the last known answer.
    /// Pages that are starting again have none
    /// </summary>
    /// <returns>Whether a session exists</returns>
    public async Task<bool> EnsureAuthenticatedAsync()
    {
        await this.RestoreSessionAsync();
        return this.Authenticated && !this._reloading;
    }

    /// <summary>
    /// Opens a session with the password of the remote access and the code of the second factor from the browser, which keeps
    /// its cookies, the refresh one among them; the pages then start again to use it
    /// </summary>
    /// <param name="password">The password</param>
    /// <param name="code">The code of the second factor</param>
    /// <returns>A task that completes when the session is open</returns>
    /// <exception cref="ApiException">
    /// The server refused the password or the code, both with the code <c>wrong_credentials</c>, failed or was out of reach
    /// </exception>
    public async Task LoginAsync(string password, string code)
    {
        using HttpResponseMessage response = await this._page.SendAsync(
            HttpMethod.Post, "api/auth/login", JsonSerializer.Serialize(new LoginRequest(password, code), ApiJsonContext.Default.LoginRequest), null);
        await ApiException.EnsureSuccessAsync(response, ApiJsonContext.Default.Options, CancellationToken.None);
    }

    /// <summary>
    /// Signs out, unless the open editor refuses to be left: the browser closes the session and drops its cookie, and
    /// the pages start again at the login
    /// </summary>
    /// <param name="drafts">The draft keeper, which asks the open editor whether it may be left</param>
    /// <returns>A task that completes when the pages were asked to reload</returns>
    public async Task SignOutAsync(ProfileDraft drafts)
    {
        if (!await drafts.LeaveEditorAsync())
            return;

        await this._page.SignOutAsync("api/auth/logout", this.CsrfToken, this._navigation.ToAbsoluteUri("login").AbsoluteUri);
    }

    /// <summary>
    /// Ends the session here, as when the server refused it
    /// </summary>
    public void ClearSession()
    {
        this.Authenticated = false;
        this.CsrfToken = null;
        this.Changed?.Invoke();
    }

    /// <summary>
    /// Records that the first-start procedure has been completed on the server
    /// </summary>
    public void CompleteWizard()
    {
        this.WizardRequired = false;
        this.Changed?.Invoke();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads the setup state and the current session; calls made meanwhile share the restore in flight. Only a server
    /// that answers and refuses the session ends it: a server out of reach leaves the session as it was. A direct
    /// request opens a session for the pages as they start, so the end of one starts the pages again, once. Through the
    /// proxy the browser refreshes the session with its refresh cookie, once, and the pages start again with the new
    /// session
    /// </summary>
    /// <returns>A task that completes with the restore</returns>
    private Task RestoreSessionAsync()
    {
        if (this._reloading)
            return Task.CompletedTask;
        if (this._restoring is not null)
            return this._restoring;

        Task restore = this.RestoreAsync();
        this._restoring = restore.IsCompleted ? null : restore;
        return restore;
    }

    /// <summary>
    /// Reads the setup state and the session, and raises <see cref="Changed"/> when done
    /// </summary>
    /// <returns>A task that completes with the restore</returns>
    private async Task RestoreAsync()
    {
        try
        {
            using HttpResponseMessage setupResponse = await this._http.GetAsync("api/setup");
            SetupState setup = await ApiException.ReadAsync(setupResponse, ApiJsonContext.Default.SetupState, CancellationToken.None);
            this.LoginRequired = setup.LoginRequired;
            this.WizardRequired = setup.WizardRequired;

            using HttpResponseMessage sessionResponse = await this._http.GetAsync("api/auth/session");
            if (sessionResponse.StatusCode == HttpStatusCode.Unauthorized && !setup.LoginRequired && this._opened)
            {
                this._reloading = true;
                this._navigation.Refresh(forceReload: true);
                return;
            }
            if (sessionResponse.StatusCode == HttpStatusCode.Unauthorized && setup.LoginRequired && !this._refreshed)
            {
                this._refreshed = true;
                using HttpResponseMessage refreshResponse = await this._page.SendAsync(HttpMethod.Post, "api/auth/refresh", "{}", null);
                if (refreshResponse.IsSuccessStatusCode)
                {
                    this._reloading = true;
                    this._navigation.Refresh(forceReload: true);
                    return;
                }
            }

            AuthSession session = await ApiException.ReadAsync(sessionResponse, ApiJsonContext.Default.AuthSession, CancellationToken.None);
            this.Authenticated = session.Authenticated;
            this.CsrfToken = session.CsrfToken;
            this._opened |= this.Authenticated;
        }
        catch (ApiException error)
        {
            if (error.Status == HttpStatusCode.Unauthorized)
            {
                this.Authenticated = false;
                this.CsrfToken = null;
            }
            else
            {
                this._logger.LogWarning(error, "Session unavailable");
            }
        }
        catch (Exception error)
        {
            if (!(error is HttpRequestException || error is JsonException))
                throw;
            this._logger.LogWarning(error, "Session unavailable");
        }
        finally
        {
            this._restoring = null;
            this.Initializing = false;
            this.Changed?.Invoke();
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// A session exists
    /// </summary>
    public bool Authenticated { get; private set; }

    /// <summary>
    /// The pages came through the proxy: a session needs the login, and the password and the second factor are not changed
    /// </summary>
    public bool LoginRequired { get; private set; } = true;

    /// <summary>
    /// The first-start procedure has not been completed
    /// </summary>
    public bool WizardRequired { get; private set; }

    /// <summary>
    /// True until the first session restore completes
    /// </summary>
    public bool Initializing { get; private set; } = true;

    /// <summary>
    /// The <c>X-CSRF-Token</c> of the session, sent by every request that changes state
    /// </summary>
    internal string? CsrfToken { get; private set; }

    #endregion

    #region Events

    /// <summary>
    /// Raised when any of the properties changes
    /// </summary>
    public event Action? Changed;

    #endregion
}
