// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Net;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The functions of the page that have no .NET API, from the module <c>ui.js</c> of this library
/// </summary>
public sealed class PageScript : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The JavaScript runtime of the page
    /// </summary>
    private readonly IJSRuntime _js;

    /// <summary>
    /// The import of the module, started on first use
    /// </summary>
    private Task<IJSObjectReference>? _module;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the script of a circuit
    /// </summary>
    /// <param name="js">The JavaScript runtime of the page</param>
    public PageScript(IJSRuntime js)
    {
        this._js = js;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Makes leaving the page ask for a confirmation, or stop asking
    /// </summary>
    /// <param name="guard">Whether leaving asks for a confirmation</param>
    /// <returns>A task that completes when the page applied it</returns>
    public async Task GuardUnloadAsync(bool guard) => await (await this.ModuleAsync()).InvokeVoidAsync("guardUnload", guard);

    /// <summary>
    /// The theme the browser keeps
    /// </summary>
    /// <returns><c>system</c>, <c>light</c> or <c>dark</c></returns>
    public async Task<string> ThemeModeAsync() => await (await this.ModuleAsync()).InvokeAsync<string>("themeMode");

    /// <summary>
    /// Keeps a theme in the browser and applies it
    /// </summary>
    /// <param name="mode"><c>system</c>, <c>light</c> or <c>dark</c></param>
    /// <returns>A task that completes when the theme is applied</returns>
    public async Task ChooseThemeAsync(string mode) => await (await this.ModuleAsync()).InvokeVoidAsync("chooseTheme", mode);

    /// <summary>
    /// Opens a dialog as modal
    /// </summary>
    /// <param name="dialog">The dialog element</param>
    /// <returns>A task that completes when the dialog is open</returns>
    public async Task ShowDialogAsync(ElementReference dialog) => await (await this.ModuleAsync()).InvokeVoidAsync("showDialog", dialog);

    /// <summary>
    /// Closes a dialog, giving the focus back to what opened it
    /// </summary>
    /// <param name="dialog">The dialog element</param>
    /// <returns>A task that completes when the dialog is closed</returns>
    public async Task CloseDialogAsync(ElementReference dialog) => await (await this.ModuleAsync()).InvokeVoidAsync("closeDialog", dialog);

    /// <summary>
    /// Goes back one entry in the history of the browser
    /// </summary>
    /// <returns>A task that completes when the browser was asked to go back</returns>
    public async Task BackAsync() => await this._js.InvokeVoidAsync("history.back");

    /// <summary>
    /// Saves a text as a file the browser downloads
    /// </summary>
    /// <param name="fileName">The name of the file</param>
    /// <param name="contentType">The media type of the file</param>
    /// <param name="text">The content</param>
    /// <returns>A task that completes when the download started</returns>
    public async Task DownloadAsync(string fileName, string contentType, string text) => await (await this.ModuleAsync()).InvokeVoidAsync("download", fileName, contentType, text);

    /// <summary>
    /// Empties a file input, so that choosing the same file again raises a change; the files of the last choice stay readable
    /// </summary>
    /// <param name="id">The id of the input</param>
    /// <returns>A task that completes when the input is empty</returns>
    public async Task ClearFileInputAsync(string id) => await (await this.ModuleAsync()).InvokeVoidAsync("clearFileInput", id);

    /// <summary>
    /// Whether the viewport matches a media query now
    /// </summary>
    /// <param name="query">The media query, as <c>(width &lt; 600px)</c></param>
    /// <returns>Whether it matches</returns>
    public async Task<bool> MatchesMediaAsync(string query) => await (await this.ModuleAsync()).InvokeAsync<bool>("matchesMedia", query);

    /// <summary>
    /// Scrolls a list by the least amount that shows one of its children whole; a list or child not displayed stays as it is
    /// </summary>
    /// <param name="list">The scrolling list</param>
    /// <param name="index">The position of the child in the list</param>
    /// <returns>A task that completes when the list scrolled</returns>
    public async Task RevealChildAsync(ElementReference list, int index) => await (await this.ModuleAsync()).InvokeVoidAsync("revealChild", list, index);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // An import still under way or failed has no reference to release
        if (this._module is null || !this._module.IsCompletedSuccessfully)
            return;

        try
        {
            await this._module.Result.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // A page that is gone took the reference with it
        }
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Sends a JSON request from the browser, with its cookies, so that a cookie the answer sets stays in the browser;
    /// a server out of reach answers with status 0
    /// </summary>
    /// <param name="method">The method</param>
    /// <param name="uri">The address, relative to the pages</param>
    /// <param name="json">The JSON body, or <see langword="null"/> for none</param>
    /// <param name="csrfToken">The <c>X-CSRF-Token</c> of the session, or <see langword="null"/> for none</param>
    /// <returns>The answer, with its status and body</returns>
    internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, string uri, string? json, string? csrfToken)
    {
        BrowserAnswer answer = await (await this.ModuleAsync()).InvokeAsync<BrowserAnswer>("send", method.Method, uri, json, csrfToken);
        return new HttpResponseMessage((HttpStatusCode)answer.Status) { Content = new StringContent(answer.Body) };
    }

    /// <summary>
    /// Has the browser close the session at <paramref name="uri"/> and then load <paramref name="next"/>, on its own:
    /// the server ends the connection of the pages as it closes the session
    /// </summary>
    /// <param name="uri">The address of the logout, relative to the pages</param>
    /// <param name="csrfToken">The <c>X-CSRF-Token</c> of the session, or <see langword="null"/> for none</param>
    /// <param name="next">The address loaded afterwards</param>
    /// <returns>A task that completes when the browser has started</returns>
    internal async Task SignOutAsync(string uri, string? csrfToken, string next) =>
        await (await this.ModuleAsync()).InvokeVoidAsync("signOut", uri, csrfToken, next);

    #endregion

    #region Private methods

    /// <summary>
    /// The module, imported on first use
    /// </summary>
    /// <returns>The import of the module</returns>
    private Task<IJSObjectReference> ModuleAsync() => this._module ??= this._js.InvokeAsync<IJSObjectReference>("import", "./_content/LuxDsp.Ui/ui.js").AsTask();

    #endregion

    #region Nested classes

    /// <summary>
    /// The status and body of an answer to <see cref="SendAsync"/>
    /// </summary>
    /// <param name="Status">The HTTP status, 0 when the server is out of reach</param>
    /// <param name="Body">The body of the answer</param>
    private sealed record BrowserAnswer(int Status, string Body);

    #endregion
}
