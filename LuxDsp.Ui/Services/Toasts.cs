using Microsoft.FluentUI.AspNetCore.Components;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The outcomes of the actions, shown as Fluent toasts at the top end of the page. Every toast closes after two
/// seconds, the one with an action too, whose action closes it at once; the time runs on while the pointer is over the
/// toast and while the page is in the background, and stops only while the focus is within the toast. The body carries
/// data, such as the error of the server, and is left out when it is empty or repeats the title
/// </summary>
public sealed class Toasts
{
    #region Static fields

    /// <summary>
    /// Time a toast stays open
    /// </summary>
    private static readonly TimeSpan s_lifetime = TimeSpan.FromSeconds(2);

    #endregion

    #region Fields

    /// <summary>
    /// The Fluent notification service
    /// </summary>
    private readonly INotificationService _notifications;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the toasts of a circuit
    /// </summary>
    /// <param name="notifications">The Fluent notification service</param>
    public Toasts(INotificationService notifications)
    {
        this._notifications = notifications;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Shows a success
    /// </summary>
    /// <param name="title">What succeeded</param>
    /// <returns>A task that completes when the toast is queued</returns>
    public Task SuccessAsync(string title) => this.ShowAsync(ToastIntent.Success, title, null, null);

    /// <summary>
    /// Shows a failure; errors interrupt the screen reader
    /// </summary>
    /// <param name="title">What failed</param>
    /// <param name="body">The error</param>
    /// <param name="action">A button that does something more than closing the toast</param>
    /// <returns>A task that completes when the toast is queued</returns>
    public Task ErrorAsync(string title, string? body = null, ToastAction? action = null) => this.ShowAsync(ToastIntent.Error, title, body, action);

    /// <summary>
    /// Shows a warning
    /// </summary>
    /// <param name="title">The warning</param>
    /// <param name="body">Details</param>
    /// <returns>A task that completes when the toast is queued</returns>
    public Task WarningAsync(string title, string? body = null) => this.ShowAsync(ToastIntent.Warning, title, body, null);

    /// <summary>
    /// Shows a piece of information
    /// </summary>
    /// <param name="title">The information</param>
    /// <returns>A task that completes when the toast is queued</returns>
    public Task InfoAsync(string title) => this.ShowAsync(ToastIntent.Info, title, null, null);

    #endregion

    #region Private methods

    /// <summary>
    /// Queues a toast
    /// </summary>
    /// <param name="intent">The kind of outcome</param>
    /// <param name="title">The title</param>
    /// <param name="body">The details, left out when empty or equal to the title</param>
    /// <param name="action">A button that does something more than closing the toast, or <see langword="null"/></param>
    /// <returns>A task that completes when the toast is queued</returns>
    private async Task ShowAsync(ToastIntent intent, string title, string? body, ToastAction? action)
    {
        await this._notifications.ShowToastAsync(options =>
        {
            options.Intent = intent;
            options.Title = title;
            options.Message = string.IsNullOrEmpty(body) || body == title ? null : body;
            options.Politeness = intent == ToastIntent.Error ? ToastPoliteness.Assertive : ToastPoliteness.Polite;
            options.Lifetime = s_lifetime;
            options.ResultTiming = ToastResultTiming.Queued;
            if (action is not null)
            {
                options.QuickAction1.Label = action.Label;
                options.QuickAction1.OnClickAsync = async click =>
                {
                    Task running = action.RunAsync();
                    await click.Instance.CloseAsync(ToastCloseReason.QuickAction, null);
                    await running;
                };
            }
        });
    }

    #endregion
}

/// <summary>
/// A button of a toast that does something more than closing it
/// </summary>
/// <param name="Label">The text of the button</param>
/// <param name="RunAsync">What the button does; the toast closes as soon as it starts</param>
public sealed record ToastAction(string Label, Func<Task> RunAsync);
