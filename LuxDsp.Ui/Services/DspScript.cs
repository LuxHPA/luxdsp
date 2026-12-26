// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Design.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Net;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The functions of the page LuxDSP uses besides those of the components, from the module <c>ui.js</c> of this library
/// </summary>
public sealed class DspScript : PageModule
{
    #region Constructor

    /// <summary>
    /// Creates the script of a circuit
    /// </summary>
    /// <param name="js">The JavaScript runtime of the page</param>
    public DspScript(IJSRuntime js)
        : base(js, "./_content/LuxDsp.Ui/ui.js")
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Goes back one entry in the history of the browser
    /// </summary>
    /// <returns>A task that completes when the browser was asked to go back</returns>
    public Task BackAsync() => this.RunAsync("back");

    /// <summary>
    /// Saves a text as a file the browser downloads
    /// </summary>
    /// <param name="fileName">The name of the file</param>
    /// <param name="contentType">The media type of the file</param>
    /// <param name="text">The content</param>
    /// <returns>A task that completes when the download started</returns>
    public Task DownloadAsync(string fileName, string contentType, string text) => this.RunAsync("download", fileName, contentType, text);

    /// <summary>
    /// Empties a file input, so that choosing the same file again raises a change; the files of the last choice stay readable
    /// </summary>
    /// <param name="id">The id of the input</param>
    /// <returns>A task that completes when the input is empty</returns>
    public Task ClearFileInputAsync(string id) => this.RunAsync("clearFileInput", id);

    /// <summary>
    /// Whether the viewport matches a media query now
    /// </summary>
    /// <param name="query">The media query, as <c>(width &lt; 600px)</c></param>
    /// <returns>Whether it matches</returns>
    public Task<bool> MatchesMediaAsync(string query) => this.AskAsync<bool>("matchesMedia", query);

    /// <summary>
    /// Scrolls a list by the least amount that shows one of its children whole; a list or child not displayed stays as it is
    /// </summary>
    /// <param name="list">The scrolling list</param>
    /// <param name="index">The position of the child in the list</param>
    /// <returns>A task that completes when the list scrolled</returns>
    public Task RevealChildAsync(ElementReference list, int index) => this.RunAsync("revealChild", list, index);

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
        BrowserAnswer answer = await this.AskAsync<BrowserAnswer>("send", method.Method, uri, json, csrfToken);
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
    internal Task SignOutAsync(string uri, string? csrfToken, string next) =>
        this.RunAsync("signOut", uri, csrfToken, next);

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
