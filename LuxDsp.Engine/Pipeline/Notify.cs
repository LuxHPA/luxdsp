// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading.Tasks.Sources;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// Wakes the one task that waits for a change of shared state. The waiter takes <see cref="Version"/> before it
/// checks the state, so a change notified between the check and the wait wakes it at once. The wait reuses one
/// completion source, so waking and waiting do not allocate.
/// </summary>
internal sealed class Notify : IValueTaskSource<bool>
{
    #region Fields

    /// <summary>
    /// Guards the version and the state of the wait
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// Completes the wait in progress: <see langword="true"/> on a change, <see langword="false"/> on cancellation
    /// </summary>
    private ManualResetValueTaskSourceCore<bool> _core = new ManualResetValueTaskSourceCore<bool>() { RunContinuationsAsynchronously = true };

    /// <summary>
    /// Grows with every notification
    /// </summary>
    private ulong _version;

    /// <summary>
    /// A wait is in progress and not yet completed
    /// </summary>
    private bool _waiting;

    /// <summary>
    /// Completes the wait in progress when its token is cancelled
    /// </summary>
    private CancellationTokenRegistration _registration;

    /// <summary>
    /// The token of the wait in progress: the registration of an earlier wait never cancels it
    /// </summary>
    private CancellationToken _cancellation;

    #endregion

    #region Public methods

    /// <summary>
    /// Records a change and wakes the waiter, if any
    /// </summary>
    public void NotifyWaiters()
    {
        lock (this._gate)
        {
            this._version++;
            if (!this._waiting)
                return;
            this._waiting = false;
        }
        this._core.SetResult(true);
    }

    /// <summary>
    /// Waits for a notification after <paramref name="seen"/>, the <see cref="Version"/> taken before the state was
    /// checked. Answers <see langword="false"/> once <paramref name="cancel"/> is cancelled.
    /// </summary>
    /// <param name="seen">The version taken before the state was checked</param>
    /// <param name="cancel">Ends the wait</param>
    /// <returns><see langword="true"/> on a change, <see langword="false"/> on cancellation</returns>
    /// <exception cref="InvalidOperationException">Another task is already waiting</exception>
    public ValueTask<bool> WaitAsync(ulong seen, CancellationToken cancel)
    {
        short token;
        lock (this._gate)
        {
            if (this._version != seen)
                return ValueTask.FromResult(true);
            if (cancel.IsCancellationRequested)
                return ValueTask.FromResult(false);
            if (this._waiting)
                throw new InvalidOperationException("a second task waits on the same notification");
            this._core.Reset();
            token = this._core.Version;
            this._waiting = true;
            this._cancellation = cancel;
        }
        // A notification that lands before the registration has completed the wait already: the callback then
        // finds nobody waiting
        this._registration = cancel.UnsafeRegister(static state => ((Notify)state!).Cancel(), this);
        return new ValueTask<bool>(this, token);
    }

    /// <inheritdoc/>
    public bool GetResult(short token)
    {
        this._registration.Dispose();
        return this._core.GetResult(token);
    }

    /// <inheritdoc/>
    public ValueTaskSourceStatus GetStatus(short token) => this._core.GetStatus(token);

    /// <inheritdoc/>
    public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        this._core.OnCompleted(continuation, state, token, flags);

    #endregion

    #region Private methods

    /// <summary>
    /// Completes the wait in progress as cancelled, when its own token is
    /// </summary>
    private void Cancel()
    {
        lock (this._gate)
        {
            if (!this._waiting || !this._cancellation.IsCancellationRequested)
                return;
            this._waiting = false;
        }
        this._core.SetResult(false);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The count of notifications so far, to take before checking the state
    /// </summary>
    public ulong Version
    {
        get
        {
            lock (this._gate)
            {
                return this._version;
            }
        }
    }

    #endregion
}

/// <summary>
/// The <see cref="Notify"/> instances to wake at the next change of a shared state. The owner of the state registers
/// them and wakes them under its own lock, so a waiter that registers after finding no change misses none.
/// </summary>
internal sealed class Waiters
{
    #region Fields

    /// <summary>
    /// The instances registered since the last <see cref="WakeAll"/>
    /// </summary>
    private readonly List<Notify> _waiting = new List<Notify>(4);

    #endregion

    #region Public methods

    /// <summary>
    /// Wakes <paramref name="wake"/> at the next <see cref="WakeAll"/>, once however often it registers
    /// </summary>
    /// <param name="wake">The waiter to wake</param>
    public void Add(Notify wake)
    {
        if (!this._waiting.Contains(wake))
            this._waiting.Add(wake);
    }

    /// <summary>
    /// Wakes every registered waiter and forgets them
    /// </summary>
    public void WakeAll()
    {
        foreach (Notify wake in this._waiting)
            wake.NotifyWaiters();
        this._waiting.Clear();
    }

    #endregion
}
