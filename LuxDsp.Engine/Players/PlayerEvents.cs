// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Pipeline;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The messages of one player, delivered to every subscriber. A subscriber that falls more than
/// <see cref="Capacity"/> messages behind loses the oldest and learns how many.
/// </summary>
internal sealed class EventBroadcast
{
    #region Constants

    /// <summary>
    /// Messages kept for the subscribers that have not read them
    /// </summary>
    public const int Capacity = 64;

    #endregion

    #region Fields

    /// <summary>
    /// The lock of the ring, the counters and the waiters
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The last <see cref="Capacity"/> messages, each at its number modulo the capacity
    /// </summary>
    private readonly ControlMessage[] _ring = new ControlMessage[Capacity];

    /// <summary>
    /// The subscribers that found no message, woken by the next one or by the disconnect
    /// </summary>
    private readonly Waiters _waiters = new Waiters();

    /// <summary>
    /// The number of the next message sent
    /// </summary>
    private ulong _tail;

    /// <summary>
    /// The player disconnected
    /// </summary>
    private bool _closed;

    #endregion

    #region Constructor

    /// <summary>
    /// The messages of a player whose connections end with <paramref name="disconnected"/>
    /// </summary>
    /// <param name="disconnected">Fires when the player disconnects</param>
    public EventBroadcast(CancellationToken disconnected)
    {
        disconnected.UnsafeRegister(
            static state =>
            {
                // The disconnect wakes the subscribers waiting for a message
                EventBroadcast broadcast = (EventBroadcast)state!;
                lock (broadcast._gate)
                {
                    broadcast._closed = true;
                    broadcast._waiters.WakeAll();
                }
            },
            this);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Delivers <paramref name="message"/> to the subscribers
    /// </summary>
    /// <param name="message">The message of the player</param>
    public void Send(ControlMessage message)
    {
        lock (this._gate)
        {
            this._ring[this._tail % Capacity] = message;
            this._tail++;
            this._waiters.WakeAll();
        }
    }

    /// <summary>
    /// The message numbered <paramref name="next"/>, which advances past it. When it is gone, <paramref name="next"/>
    /// moves to the oldest kept and <paramref name="lagged"/> counts the lost ones. When it is not sent yet,
    /// <paramref name="closed"/> tells whether the player disconnected; if not, <paramref name="wake"/> is woken by
    /// the next message or the disconnect.
    /// </summary>
    /// <param name="next">The number of the message to receive</param>
    /// <param name="wake">Woken by the next message or the disconnect</param>
    /// <param name="lagged">The messages lost</param>
    /// <param name="closed">The player disconnected</param>
    /// <returns>The message; <see langword="null"/> when it is gone or not sent yet</returns>
    public ControlMessage? TryReceive(ref ulong next, Notify wake, out ulong lagged, out bool closed)
    {
        lock (this._gate)
        {
            lagged = 0;
            closed = false;
            ulong oldest = this._tail > Capacity ? this._tail - Capacity : 0;
            if (next < oldest)
            {
                lagged = oldest - next;
                next = oldest;
                return null;
            }
            if (next != this._tail)
                return this._ring[next++ % Capacity];
            closed = this._closed;
            if (!closed)
                this._waiters.Add(wake);
            return null;
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The number of the next message sent, where a new subscription starts
    /// </summary>
    public ulong Tail
    {
        get
        {
            lock (this._gate)
            {
                return this._tail;
            }
        }
    }

    #endregion
}

/// <summary>
/// The messages of one player from the subscription on, ending when it disconnects
/// </summary>
internal sealed class PlayerEvents
{
    #region Fields

    /// <summary>
    /// The player's messages
    /// </summary>
    private readonly EventBroadcast _broadcast;

    /// <summary>
    /// Woken when a message arrives after a receive found none
    /// </summary>
    private readonly Notify _wake;

    /// <summary>
    /// The number of the next message to deliver
    /// </summary>
    private ulong _next;

    #endregion

    #region Constructor

    /// <summary>
    /// The messages of <paramref name="broadcast"/> from <paramref name="start"/> on
    /// </summary>
    /// <param name="broadcast">The player's messages</param>
    /// <param name="start">The number of the first message delivered</param>
    /// <param name="wake">Woken when a message arrives after a receive found none</param>
    public PlayerEvents(EventBroadcast broadcast, ulong start, Notify wake)
    {
        this._broadcast = broadcast;
        this._next = start;
        this._wake = wake;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The next message without waiting: <see langword="null"/> when none is there yet, and the next one wakes the
    /// <see cref="Notify"/> of the subscription; <paramref name="lagged"/> counts the messages lost instead. After a
    /// disconnect, those already received and then <see cref="HandleError.Disconnected"/>.
    /// </summary>
    /// <param name="lagged">The messages lost</param>
    /// <returns>The message; <see langword="null"/> when none is there yet or messages were lost</returns>
    /// <exception cref="PlayerHandleException"><see cref="HandleError.Disconnected"/> once the player is gone</exception>
    public ControlMessage? TryRecv(out ulong lagged)
    {
        ControlMessage? message = this._broadcast.TryReceive(ref this._next, this._wake, out lagged, out bool closed);
        if (message is null && closed)
            throw PlayerHandleException.Of(HandleError.Disconnected);
        return message;
    }

    /// <summary>
    /// The next message; after a disconnect, those already received and then <see cref="HandleError.Disconnected"/>
    /// </summary>
    /// <param name="cancellation">Cancels the wait</param>
    /// <returns>The message</returns>
    /// <exception cref="PlayerHandleException">
    /// <see cref="HandleError.EventLagged"/> when messages were lost, <see cref="HandleError.Disconnected"/> once the
    /// player is gone
    /// </exception>
    public async Task<ControlMessage> RecvAsync(CancellationToken cancellation)
    {
        while (true)
        {
            ulong seen = this._wake.Version;
            ControlMessage? message = this.TryRecv(out ulong lagged);
            if (message is not null)
                return message;
            if (lagged > 0)
                throw PlayerHandleException.EventLagged(lagged);
            if (!await this._wake.WaitAsync(seen, cancellation))
                throw new OperationCanceledException(cancellation);
        }
    }

    #endregion
}

/// <summary>
/// The messages of one player, as <see cref="PlayerEvents"/>, surviving a lag: after one it goes on with the latest
/// status, the device volume the source does not hold yet, the terminal receipts and the control results the flow
/// has applied, then with the messages that follow. A message may then arrive twice.
/// </summary>
internal sealed partial class PlayerFeed
{
    #region Fields

    /// <summary>
    /// The player
    /// </summary>
    private readonly PlayerHandle _handle;

    /// <summary>
    /// Woken when a message arrives after a receive found none
    /// </summary>
    private readonly Notify _wake;

    /// <summary>
    /// The log of the lags
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Recent messages still to deliver after a lag
    /// </summary>
    private readonly Queue<ControlMessage> _replay = new Queue<ControlMessage>();

    /// <summary>
    /// The current subscription, replaced after every lag
    /// </summary>
    private PlayerEvents _events;

    #endregion

    #region Constructor

    /// <summary>
    /// The feed of <paramref name="handle"/>, starting with <paramref name="events"/>
    /// </summary>
    /// <param name="handle">The player</param>
    /// <param name="events">The subscription taken with the feed</param>
    /// <param name="wake">Woken when a message arrives after a receive found none</param>
    /// <param name="logger">The log of the lags</param>
    public PlayerFeed(PlayerHandle handle, PlayerEvents events, Notify wake, ILogger logger)
    {
        this._handle = handle;
        this._events = events;
        this._wake = wake;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The next message without waiting: <see langword="null"/> when none is there yet, and the next one wakes the
    /// <see cref="Notify"/> of the feed
    /// </summary>
    /// <returns>The message; <see langword="null"/> when none is there yet</returns>
    /// <exception cref="PlayerHandleException"><see cref="HandleError.Disconnected"/> once the player is gone</exception>
    public ControlMessage? TryRecv()
    {
        while (true)
        {
            if (this._replay.TryDequeue(out ControlMessage? replayed))
                return replayed;
            ControlMessage? message = this._events.TryRecv(out ulong lagged);
            if (message is not null)
                return message;
            if (lagged == 0)
                return null;
            LogLagged(this._logger, lagged);
            Resubscription resubscription = this._handle.Resubscribe(this._wake);
            this._events = resubscription.Events;
            foreach (ControlMessage kept in resubscription.Recent)
                this._replay.Enqueue(kept);
        }
    }

    /// <summary>
    /// The next message; a cancelled receive loses nothing
    /// </summary>
    /// <param name="cancellation">Cancels the wait</param>
    /// <returns>The message</returns>
    /// <exception cref="PlayerHandleException"><see cref="HandleError.Disconnected"/> once the player is gone</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled</exception>
    public async Task<ControlMessage> RecvAsync(CancellationToken cancellation)
    {
        while (true)
        {
            // Taken before the subscription is looked at: a message from here on ends the wait below at once
            ulong seen = this._wake.Version;
            ControlMessage? message = this.TryRecv();
            if (message is not null)
                return message;
            if (!await this._wake.WaitAsync(seen, cancellation))
                throw new OperationCanceledException(cancellation);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Logs that the feed lost messages and resynchronizes from the flow
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="count">The messages lost</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Debug, Message = "player events lagged; resynchronizing from the flow count={Count}")]
    private static partial void LogLagged(ILogger logger, ulong count);

    #endregion
}
