// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// The outcomes of the actions, shown one at a time as a snackbar at the bottom of the page: a new outcome takes the
/// place of the one shown. An outcome stays two seconds, an error three and a half, as the short and the long snackbar
/// of Android; its action closes it at once. The body carries data, such as the error of the server, and is left out
/// when it is empty or repeats the title. The snackbar shows in the last host attached: the page, or the modal dialog
/// open over it, outside which nothing can be reached
/// </summary>
public sealed class Toasts : IDisposable
{
    #region Static fields

    /// <summary>
    /// Time an outcome stays shown
    /// </summary>
    private static readonly TimeSpan s_short = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Time an error stays shown
    /// </summary>
    private static readonly TimeSpan s_long = TimeSpan.FromSeconds(3.5);

    #endregion

    #region Fields

    /// <summary>
    /// The hosts of the snackbar, the last one on top
    /// </summary>
    private readonly List<object> _hosts = [];

    /// <summary>
    /// Ends the wait of the toast shown
    /// </summary>
    private CancellationTokenSource? _wait;

    #endregion

    #region Events

    /// <summary>
    /// Raised when a toast is shown or closed
    /// </summary>
    public event Action? Changed;

    #endregion

    #region Public methods

    /// <summary>
    /// Shows a success
    /// </summary>
    /// <param name="title">What succeeded</param>
    /// <returns>A task that completes when the toast is shown</returns>
    public Task SuccessAsync(string title) => this.Show(new Toast(ToastKind.Success, title, null, null, s_short));

    /// <summary>
    /// Shows a failure; errors interrupt the screen reader
    /// </summary>
    /// <param name="title">What failed</param>
    /// <param name="body">The error</param>
    /// <param name="action">A button that does something more than closing the toast</param>
    /// <returns>A task that completes when the toast is shown</returns>
    public Task ErrorAsync(string title, string? body = null, ToastAction? action = null) => this.Show(new Toast(ToastKind.Error, title, Body(title, body), action, s_long));

    /// <summary>
    /// Shows a warning
    /// </summary>
    /// <param name="title">The warning</param>
    /// <param name="body">Details</param>
    /// <returns>A task that completes when the toast is shown</returns>
    public Task WarningAsync(string title, string? body = null) => this.Show(new Toast(ToastKind.Warning, title, Body(title, body), null, s_long));

    /// <summary>
    /// Shows a piece of information
    /// </summary>
    /// <param name="title">The information</param>
    /// <returns>A task that completes when the toast is shown</returns>
    public Task InfoAsync(string title) => this.Show(new Toast(ToastKind.Info, title, null, null, s_short));

    /// <summary>
    /// Closes a toast, if it is still the one shown
    /// </summary>
    /// <param name="toast">The toast</param>
    public void Close(Toast toast)
    {
        if (this.Current != toast)
            return;

        this.Current = null;
        this.Changed?.Invoke();
    }

    /// <summary>
    /// Adds a host of the snackbar on top of the others
    /// </summary>
    /// <param name="host">The host</param>
    public void Attach(object host)
    {
        this._hosts.Add(host);
        this.Changed?.Invoke();
    }

    /// <summary>
    /// Removes a host of the snackbar
    /// </summary>
    /// <param name="host">The host</param>
    public void Detach(object host)
    {
        this._hosts.Remove(host);
        this.Changed?.Invoke();
    }

    /// <summary>
    /// Whether a host is the one that shows the snackbar
    /// </summary>
    /// <param name="host">The host</param>
    /// <returns><see langword="true"/> for the last host attached</returns>
    public bool Shows(object host) => this._hosts.Count > 0 && this._hosts[^1] == host;

    /// <inheritdoc />
    public void Dispose()
    {
        this._wait?.Cancel();
        this._wait?.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The body of a toast: left out when empty or equal to the title
    /// </summary>
    /// <param name="title">The title</param>
    /// <param name="body">The body</param>
    /// <returns>The body, or <see langword="null"/></returns>
    private static string? Body(string title, string? body) => string.IsNullOrEmpty(body) || body == title ? null : body;

    /// <summary>
    /// Shows a toast in place of the one shown
    /// </summary>
    /// <param name="toast">The toast</param>
    /// <returns>A task that completes when the toast is shown</returns>
    private Task Show(Toast toast)
    {
        this._wait?.Cancel();
        this._wait?.Dispose();
        this._wait = new CancellationTokenSource();
        this.Current = toast;
        this.Changed?.Invoke();
        _ = this.CloseLaterAsync(toast, this._wait.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Closes a toast when its time is over
    /// </summary>
    /// <param name="toast">The toast</param>
    /// <param name="cancellation">Cancelled when another toast takes its place</param>
    /// <returns>A task that completes when the toast is closed or replaced</returns>
    private async Task CloseLaterAsync(Toast toast, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(toast.Lifetime, cancellation);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        this.Close(toast);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The toast shown, if any
    /// </summary>
    public Toast? Current { get; private set; }

    #endregion
}

/// <summary>
/// The kinds of toast
/// </summary>
public enum ToastKind
{
    /// <summary>
    /// An action succeeded
    /// </summary>
    Success,

    /// <summary>
    /// A piece of information
    /// </summary>
    Info,

    /// <summary>
    /// A warning
    /// </summary>
    Warning,

    /// <summary>
    /// An action failed
    /// </summary>
    Error,
}

/// <summary>
/// An outcome shown as a snackbar
/// </summary>
/// <param name="Kind">The kind of outcome</param>
/// <param name="Title">The outcome</param>
/// <param name="Body">The details, if any</param>
/// <param name="Action">A button that does something more than closing the toast, if any</param>
/// <param name="Lifetime">The time the toast stays shown</param>
public sealed record Toast(ToastKind Kind, string Title, string? Body, ToastAction? Action, TimeSpan Lifetime);

/// <summary>
/// A button of a toast that does something more than closing it
/// </summary>
/// <param name="Label">The text of the button</param>
/// <param name="RunAsync">What the button does; the toast closes as soon as it starts</param>
public sealed record ToastAction(string Label, Func<Task> RunAsync);
