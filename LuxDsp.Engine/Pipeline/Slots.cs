// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// The streams that may play at once, across players
/// </summary>
internal sealed class PipelineSlots
{
    #region Fields

    /// <summary>
    /// Guards the count and the wake-up
    /// </summary>
    private readonly Lock _state = new Lock();

    /// <summary>
    /// The streams allowed at once
    /// </summary>
    private int _limit;

    /// <summary>
    /// The slots in use
    /// </summary>
    private int _used;

    /// <summary>
    /// Completes at the next release or resize
    /// </summary>
    private TaskCompletionSource _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    #endregion

    #region Constructor

    /// <summary>
    /// Slots for <paramref name="limit"/> streams at once
    /// </summary>
    /// <param name="limit">The streams allowed at once</param>
    public PipelineSlots(int limit)
    {
        this._limit = limit;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Changes the limit; slots in use above it stay until disposed
    /// </summary>
    /// <param name="limit">The streams allowed at once</param>
    public void Resize(int limit)
    {
        TaskCompletionSource released;
        lock (this._state)
        {
            this._limit = limit;
            released = this._released;
            this._released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        released.SetResult();
    }

    /// <summary>
    /// A free slot now, if there is one
    /// </summary>
    /// <returns>The slot taken, or <see langword="null"/> when all are in use</returns>
    public PipelineSlot? TryAcquire()
    {
        lock (this._state)
        {
            if (this._used >= this._limit)
                return null;
            this._used++;
            return new PipelineSlot(this);
        }
    }

    /// <summary>
    /// Waits for a free slot until <paramref name="cancel"/>
    /// </summary>
    /// <param name="cancel">Ends the wait</param>
    /// <returns>The slot taken</returns>
    /// <exception cref="InvalidOperationException">Cancelled while waiting</exception>
    public async Task<PipelineSlot> AcquireAsync(CancellationToken cancel)
    {
        while (true)
        {
            Task released;
            lock (this._state)
            {
                // The wake-up is taken before the check, so a release in between is not missed
                released = this._released.Task;
            }
            PipelineSlot? slot = this.TryAcquire();
            if (slot is not null)
                return slot;
            try
            {
                await released.WaitAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("cancelled while waiting for a pipeline slot");
            }
        }
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Frees a slot in use
    /// </summary>
    internal void Release()
    {
        TaskCompletionSource released;
        lock (this._state)
        {
            this._used--;
            released = this._released;
            this._released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        released.SetResult();
    }

    #endregion
}

/// <summary>
/// One playing stream; the slot frees on dispose
/// </summary>
internal sealed class PipelineSlot : IDisposable
{
    #region Fields

    /// <summary>
    /// The slots it belongs to
    /// </summary>
    private readonly PipelineSlots _slots;

    /// <summary>
    /// Set once the slot is freed
    /// </summary>
    private int _disposed;

    #endregion

    #region Constructor

    /// <summary>
    /// A slot of <paramref name="slots"/>
    /// </summary>
    /// <param name="slots">The slots it belongs to</param>
    public PipelineSlot(PipelineSlots slots)
    {
        this._slots = slots;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Frees the slot, once
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this._disposed, 1) == 0)
            this._slots.Release();
    }

    #endregion
}
