// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Players;
using LuxHPA.Protocol.Messages;
using System.Threading.Channels;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// What a stream reports to the playback actor. An event that carries an acknowledgement waits for the actor:
/// <see cref="TaskCompletionSource.TrySetResult()"/> acknowledges it, <see cref="TaskCompletionSource.TrySetCanceled()"/>
/// ends the stream with a failure.
/// </summary>
internal abstract record StreamEvent
{
    #region Constructor

    /// <summary>
    /// Only the nested events derive from it
    /// </summary>
    private StreamEvent()
    {
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A track source has been read to its end
    /// </summary>
    /// <param name="TrackId">The track</param>
    /// <param name="SourceBytes">The bytes received from its source</param>
    public sealed record SourceComplete(ulong TrackId, ulong SourceBytes) : StreamEvent;

    /// <summary>
    /// The next track has become the one being fed
    /// </summary>
    /// <param name="TrackId">The track</param>
    public sealed record Promoted(ulong TrackId) : StreamEvent;

    /// <summary>
    /// The stream is about to leave its epoch for <paramref name="Epoch"/>; it touches the player only once this is
    /// acknowledged
    /// </summary>
    /// <param name="Epoch">The epoch it moves to</param>
    /// <param name="Acknowledged">Completed by the actor</param>
    public sealed record Swapping(WireU64 Epoch, TaskCompletionSource Acknowledged) : StreamEvent;

    /// <summary>
    /// The swap came after the whole front was produced and did not happen
    /// </summary>
    /// <param name="Epoch">The epoch of the refused swap</param>
    public sealed record SwapRefused(WireU64 Epoch) : StreamEvent;

    /// <summary>
    /// The player holds enough audio to start, in the first epoch that gets that far
    /// </summary>
    public sealed record Buffered : StreamEvent;

    /// <summary>
    /// The player has prepared <paramref name="Epoch"/>; the stream feeds it once this is acknowledged
    /// </summary>
    /// <param name="Epoch">The epoch</param>
    /// <param name="Format">Its output format</param>
    /// <param name="Start">Playback starts as soon as it is prepared</param>
    /// <param name="Command">The command line of its chain; <see langword="null"/> for native DSD</param>
    /// <param name="Acknowledged">Completed by the actor</param>
    public sealed record Prepared(WireU64 Epoch, AudioFormat Format, bool Start, IReadOnlyList<string>? Command, TaskCompletionSource Acknowledged) : StreamEvent;

    #endregion
}

/// <summary>
/// How a stream ended: where its last epoch stopped and what it moved
/// </summary>
/// <param name="NextSequence">The sequence after the last block sent</param>
/// <param name="EndPosition">The output position after the last block sent</param>
/// <param name="OutputBytes">The bytes sent to the player</param>
/// <param name="SourceBytes">The bytes received from the sources</param>
/// <param name="Failure">The source that failed, after what it fed has gone to the player</param>
internal sealed record StreamOutcome(
    WireU64 NextSequence,
    WireU64 EndPosition,
    ulong OutputBytes,
    ulong SourceBytes,
    Exception? Failure);

/// <summary>
/// A request to continue the stream with another chain
/// </summary>
/// <param name="Epoch">The epoch to continue in</param>
/// <param name="Plan">The new chain</param>
/// <param name="Start">Playback starts once it is prepared</param>
internal sealed record Swap(WireU64 Epoch, StreamPlan Plan, bool Start);

/// <summary>
/// The actor's side of a running <see cref="Stream"/>
/// </summary>
internal sealed class StreamHandle
{
    #region Fields

    /// <summary>
    /// The commands of the feeder
    /// </summary>
    private readonly Channel<FeedCommand> _feed;

    /// <summary>
    /// The chain swaps the stream has yet to take
    /// </summary>
    private readonly Channel<Swap> _swaps;

    /// <summary>
    /// The tracks of the front
    /// </summary>
    private readonly Timeline _timeline;

    /// <summary>
    /// The front of the stream
    /// </summary>
    private readonly FrontBuffer _buffer;

    /// <summary>
    /// The feed takes no more commands: the actor let the stream go, or the feeder ended
    /// </summary>
    private volatile bool _feedClosed;

    /// <summary>
    /// The stream takes no more swaps: the actor let it go, or it ended
    /// </summary>
    private volatile bool _swapsClosed;

    #endregion

    #region Constructor

    /// <summary>
    /// The handle of the stream that these channels and this state belong to
    /// </summary>
    /// <param name="feed">The commands of the feeder</param>
    /// <param name="swaps">The chain swaps the stream has yet to take</param>
    /// <param name="timeline">The tracks of the front</param>
    /// <param name="buffer">The front of the stream</param>
    /// <param name="meters">The live measurements of the stream</param>
    internal StreamHandle(Channel<FeedCommand> feed, Channel<Swap> swaps, Timeline timeline, FrontBuffer buffer, StreamMeters meters)
    {
        this._feed = feed;
        this._swaps = swaps;
        this._timeline = timeline;
        this._buffer = buffer;
        this.Meters = meters;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Queues the track that follows the last one; a rejected track is shut down
    /// </summary>
    /// <param name="track">The next track</param>
    /// <exception cref="InvalidOperationException">The stream refused the track</exception>
    public async Task EnqueueAsync(PreparedTrack track)
    {
        if (!this._feed.Writer.TryWrite(new FeedCommand.Enqueue(track)))
        {
            string reason = this._feedClosed ? "channel closed" : "no available capacity";
            await track.ShutdownAsync();
            throw new InvalidOperationException($"stream queue rejected next track: {reason}");
        }
    }

    /// <summary>
    /// Tells the stream that no track follows the last one
    /// </summary>
    /// <exception cref="InvalidOperationException">The stream refused it</exception>
    public void Finish()
    {
        if (!this._feed.Writer.TryWrite(FeedCommand.Finish))
            throw new InvalidOperationException($"stream queue rejected finish: {(this._feedClosed ? "channel closed" : "no available capacity")}");
    }

    /// <summary>
    /// See <see cref="Feeder.WithdrawAsync"/>
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <returns>What is left of the stream</returns>
    /// <exception cref="InvalidOperationException">The stream has not started</exception>
    public Task<Withdrawal> WithdrawAsync(WireU64 epoch, ulong position)
    {
        Feeder feeder = this.Feeder ?? throw new InvalidOperationException("stream feeder not started");
        return feeder.WithdrawAsync(epoch, position);
    }

    /// <summary>
    /// Asks the stream to continue in <paramref name="epoch"/> with <paramref name="plan"/>, starting playback when
    /// <paramref name="start"/>
    /// </summary>
    /// <param name="epoch">The epoch to continue in</param>
    /// <param name="plan">The new chain</param>
    /// <param name="start">Playback starts once it is prepared</param>
    /// <exception cref="InvalidOperationException">The stream refused it</exception>
    public void Swap(WireU64 epoch, StreamPlan plan, bool start)
    {
        if (!this._swaps.Writer.TryWrite(new Swap(epoch, plan, start)))
            throw new InvalidOperationException($"stream rejected the chain swap: {(this._swapsClosed ? "channel closed" : "no available capacity")}");
    }

    /// <summary>
    /// The actor lets the stream go: no track follows the last one, and no swap comes. Later requests are refused as
    /// closed.
    /// </summary>
    public void Close()
    {
        this.CloseFeed();
        this.CloseSwaps();
    }

    /// <summary>
    /// See <see cref="Timeline.Elapsed"/>
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <returns>The units played of the current track, if known</returns>
    public ElapsedUnits? Elapsed(WireU64 epoch, ulong position) => this._timeline.Elapsed(epoch, position);

    /// <summary>
    /// See <see cref="FrontBuffer.StreamBuffer"/>
    /// </summary>
    /// <returns>The size and the fullness of the stream buffer, in bytes</returns>
    public StreamBufferLevel StreamBuffer() => this._buffer.StreamBuffer();

    /// <summary>
    /// See <see cref="Timeline.Observe"/>
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <param name="drained">The epoch played all its output</param>
    /// <returns>The events passed, in order</returns>
    public Observation Observe(WireU64 epoch, ulong position, bool drained) => this._timeline.Observe(epoch, position, drained);

    #endregion

    #region Internal methods

    /// <summary>
    /// Closes the feed: later tracks and finishes are refused as closed, even while commands are queued
    /// </summary>
    internal void CloseFeed()
    {
        this._feedClosed = true;
        this._feed.Writer.TryComplete();
    }

    /// <summary>
    /// Closes the swaps: later swaps are refused as closed, even while one is queued
    /// </summary>
    internal void CloseSwaps()
    {
        this._swapsClosed = true;
        this._swaps.Writer.TryComplete();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The live measurements of the stream
    /// </summary>
    public StreamMeters Meters { get; }

    /// <summary>
    /// The feeder of the stream, once it runs
    /// </summary>
    internal Feeder? Feeder { get; set; }

    #endregion
}

/// <summary>
/// A stream: the tracks of a gapless sequence fed once into a front, and the epochs that play it. Replacing the
/// chain stops the playing epoch, starts the new chain on the front a little before the last sample played, drops
/// what the new chain produces up to that sample and plays the rest in a new epoch.
/// </summary>
internal sealed class Stream
{
    #region Constants

    /// <summary>
    /// Seconds of front a new chain runs on before the first sample it plays
    /// </summary>
    private const ulong PrerollSeconds = 1;

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for the player to confirm a stop
    /// </summary>
    private static readonly TimeSpan s_stopReceipt = TimeSpan.FromSeconds(3);

    #endregion

    #region Fields

    /// <summary>
    /// The SoX of the chains
    /// </summary>
    private readonly Invocation _sox;

    /// <summary>
    /// The track the stream starts with
    /// </summary>
    private readonly PreparedTrack _first;

    /// <summary>
    /// The player the stream plays on
    /// </summary>
    private readonly PlayerHandle _player;

    /// <summary>
    /// Playback starts as soon as the first epoch is prepared
    /// </summary>
    private readonly bool _autoplay;

    /// <summary>
    /// Where the events for the actor go
    /// </summary>
    private readonly ChannelWriter<StreamEvent> _events;

    /// <summary>
    /// Stops the stream
    /// </summary>
    private readonly CancellationToken _cancel;

    /// <summary>
    /// The commands of the feeder: the tracks that follow and the finish
    /// </summary>
    private readonly Channel<FeedCommand> _feed = Channel.CreateBounded<FeedCommand>(2);

    /// <summary>
    /// The chain swaps the actor requested
    /// </summary>
    private readonly Channel<Swap> _swaps = Channel.CreateBounded<Swap>(1);

    /// <summary>
    /// The tracks of the front
    /// </summary>
    private readonly Timeline _timeline = new Timeline();

    /// <summary>
    /// The front the epochs read
    /// </summary>
    private readonly FrontBuffer _buffer;

    /// <summary>
    /// The measurements of the stream
    /// </summary>
    private readonly StreamMeters _meters;

    /// <summary>
    /// The log of the player
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The chain of the current epoch
    /// </summary>
    private StreamPlan _plan;

    /// <summary>
    /// The current epoch
    /// </summary>
    private WireU64 _epoch;

    #endregion

    #region Constructor

    /// <summary>
    /// A stream of <paramref name="first"/> and the tracks queued after it, played with <paramref name="plan"/> in
    /// <paramref name="epoch"/> on <paramref name="player"/>, starting playback as soon as the first epoch is prepared
    /// when <paramref name="autoplay"/>. It reports to <paramref name="events"/> and stops at <paramref name="cancel"/>.
    /// </summary>
    /// <param name="sox">The SoX of the chains</param>
    /// <param name="plan">The chain of the first epoch</param>
    /// <param name="first">The track the stream starts with</param>
    /// <param name="player">The player the stream plays on</param>
    /// <param name="epoch">The first epoch</param>
    /// <param name="autoplay">Playback starts as soon as the first epoch is prepared</param>
    /// <param name="events">Where the events for the actor go</param>
    /// <param name="logger">The log of the player</param>
    /// <param name="waveforms">Whether the stream measures the envelope of its tracks</param>
    /// <param name="cancel">Stops the stream</param>
    public Stream(
        Invocation sox,
        StreamPlan plan,
        PreparedTrack first,
        PlayerHandle player,
        WireU64 epoch,
        bool autoplay,
        ChannelWriter<StreamEvent> events,
        ILogger logger,
        Func<bool> waveforms,
        CancellationToken cancel)
    {
        this._sox = sox;
        this._logger = logger;
        this._plan = plan;
        this._first = first;
        this._player = player;
        this._epoch = epoch;
        this._autoplay = autoplay;
        this._events = events;
        this._cancel = cancel;
        this._buffer = new FrontBuffer(plan.Front);
        this._meters = new StreamMeters(this._buffer, first.TrackId, waveforms);
        this.Handle = new StreamHandle(this._feed, this._swaps, this._timeline, this._buffer, this._meters);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Plays the stream until its last epoch has sent all its output
    /// </summary>
    /// <returns>Where the last epoch stopped and what the stream moved</returns>
    /// <exception cref="InvalidOperationException">The stream failed</exception>
    public async Task<StreamOutcome> RunAsync()
    {
        Channel<StreamEvent> feedEvents = Channel.CreateBounded<StreamEvent>(16);
        JoinHandle<ulong> feeder = JoinHandle<ulong>.Spawn(
            token =>
            {
                Feeder feeding = new Feeder(
                    this._buffer,
                    this._timeline,
                    this._meters.Waveform,
                    this._feed.Reader,
                    this.Handle,
                    feedEvents.Writer,
                    token);
                this.Handle.Feeder = feeding;
                return feeding.RunAsync(this._first);
            },
            this._cancel);
        // Ends the waits on the channels that are pending when the stream ends
        using CancellationTokenSource waits = CancellationTokenSource.CreateLinkedTokenSource(this._cancel);
        Task<EpochOutcome> playing = this.PlayAsync(feedEvents.Reader, waits.Token);
        await ((Task)playing).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        waits.Cancel();
        // A failed source ends the feeder first: the epoch plays what it fed, and the feeder has the cause
        bool sourceFailed = feeder.IsFinished;
        if (!playing.IsCompletedSuccessfully)
            feeder.Abort();
        Task<ulong> fed = PipelineProcess.JoinAsync(feeder);
        await ((Task)fed).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        this.Handle.CloseSwaps();
        while (this._swaps.Reader.TryRead(out _))
        {
        }
        if (!playing.IsCompletedSuccessfully && !fed.IsCompletedSuccessfully && sourceFailed)
            await fed;
        EpochOutcome outcome = await playing;
        return new StreamOutcome(
            outcome.NextSequence,
            outcome.EndPosition,
            outcome.OutputBytes,
            fed.IsCompletedSuccessfully ? fed.Result : 0,
            fed.Exception?.InnerException);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Runs the epochs of the stream until the last one ends; <paramref name="waits"/> ends the pending waits on the
    /// channels
    /// </summary>
    /// <param name="feedEvents">The events of the feeder</param>
    /// <param name="waits">Ends the pending waits on the channels</param>
    /// <returns>The outcome of the last epoch</returns>
    private async Task<EpochOutcome> PlayAsync(ChannelReader<StreamEvent> feedEvents, CancellationToken waits)
    {
        // The content starts after the chain latency and the units the player's decoder drops
        Anchor anchor = new Anchor(this._epoch, this._plan.Latency + this._plan.CodecDelay, 0, this._plan.OutputRate, this._plan.Front.Rate);
        bool start = this._autoplay;
        ulong startPosition = 0;
        // The first epoch starts with the chain latency ahead of the content; after a change the new chain's latency
        // is discarded
        ulong latencyUnits = this._plan.Latency;
        ulong discard = 0;
        bool swapping = true;
        bool feeding = true;
        bool waitingBuffered = true;
        Task<bool>? feedWait = null;
        Task<bool>? swapWait = null;
        List<Task> branches = new List<Task>(4);
        while (true)
        {
            this._timeline.SetAnchor(anchor);
            await this.PrepareAsync(startPosition, latencyUnits);
            List<string>? command = this._plan.Command(this._sox, discard);
            TaskCompletionSource ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await this.SendAsync(new StreamEvent.Prepared(this._epoch, this._plan.Output, start, command, ready));
            await this.WaitAsync(ready);
            using CancellationTokenSource epochCancel = CancellationTokenSource.CreateLinkedTokenSource(this._cancel);
            // An epoch left before its player held enough passes the wait on to the next
            TaskCompletionSource<bool>? buffered = waitingBuffered
                ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
            Task<EpochOutcome> run = new Epoch
            {
                Command = command,
                Plan = this._plan,
                Buffer = this._buffer,
                Timeline = this._timeline,
                Player = this._player,
                Number = this._epoch,
                StartPosition = startPosition,
                Discard = discard,
                Buffered = buffered,
                Meters = this._meters,
                Logger = this._logger,
                Cancel = epochCancel.Token,
            }.RunAsync();
            try
            {
                while (true)
                {
                    if (feeding)
                        feedWait ??= feedEvents.WaitToReadAsync(waits).AsTask();
                    if (swapping)
                        swapWait ??= this._swaps.Reader.WaitToReadAsync(waits).AsTask();
                    branches.Clear();
                    branches.Add(run);
                    if (feeding)
                        branches.Add(feedWait!);
                    if (waitingBuffered)
                        branches.Add(buffered!.Task);
                    if (swapping)
                        branches.Add(swapWait!);
                    await Task.WhenAny(branches);
                    if (feeding && feedWait!.IsCompleted)
                    {
                        // A wait ended by the end of the stream is not a branch
                        if (!feedWait.IsCompletedSuccessfully)
                        {
                            feeding = false;
                            continue;
                        }
                        feeding = feedWait.Result;
                        feedWait = null;
                        if (feedEvents.TryRead(out StreamEvent? fedEvent))
                            await this.SendAsync(fedEvent);
                        continue;
                    }
                    if (waitingBuffered && buffered!.Task.IsCompleted)
                    {
                        waitingBuffered = false;
                        if (buffered.Task.Result)
                            await this.SendAsync(new StreamEvent.Buffered());
                        continue;
                    }
                    if (run.IsCompleted)
                    {
                        // The feeder reports a source before the front ends: what it reported is still queued
                        while (feedEvents.TryRead(out StreamEvent? fedEvent))
                        {
                            await this.SendAsync(fedEvent);
                        }
                        return await run;
                    }
                    if (!swapWait!.IsCompletedSuccessfully)
                    {
                        swapping = false;
                        continue;
                    }
                    swapping = swapWait.Result;
                    swapWait = null;
                    if (!this._swaps.Reader.TryRead(out Swap? swap))
                        continue;
                    if (this._buffer.Ended || swap.Plan.Front != this._plan.Front)
                    {
                        await this.SendAsync(new StreamEvent.SwapRefused(swap.Epoch));
                        continue;
                    }
                    ulong played = await this.LeaveEpochAsync(swap, run, epochCancel);
                    ulong located = this._timeline.Locate(this._epoch, played) ?? anchor.UnitOf(played);
                    Resumption resumption = this.Restart(located, played, anchor.OutputRate, swap.Plan, swap.Epoch);
                    anchor = resumption.Anchor;
                    discard = resumption.Discard;
                    startPosition = resumption.StartPosition;
                    latencyUnits = 0;
                    this._plan = swap.Plan;
                    this._epoch = swap.Epoch;
                    start = swap.Start;
                    break;
                }
            }
            finally
            {
                // An epoch left on a failure stops before the stream goes on
                epochCancel.Cancel();
                await ((Task)run).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>
    /// Announces <paramref name="swap"/> to the actor and, once it acknowledges, stops the playing epoch on the
    /// stream and on the player
    /// </summary>
    /// <param name="swap">The swap taken</param>
    /// <param name="run">The playing epoch</param>
    /// <param name="epochCancel">Stops the playing epoch</param>
    /// <returns>The output position the player stopped at</returns>
    /// <exception cref="InvalidOperationException">The stream was cancelled, or the player failed</exception>
    private async Task<ulong> LeaveEpochAsync(Swap swap, Task run, CancellationTokenSource epochCancel)
    {
        TaskCompletionSource acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await this.SendAsync(new StreamEvent.Swapping(swap.Epoch, acknowledged));
        await this.WaitAsync(acknowledged);
        // From here the old epoch is stopped whatever happens, so that the player never keeps an epoch the actor has
        // left
        epochCancel.Cancel();
        await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ulong played = await this.StopAsync();
        if (this._cancel.IsCancellationRequested)
            throw new InvalidOperationException("stream cancelled during the chain swap");
        return played;
    }

    /// <summary>
    /// Where the new chain starts on the front and what it drops: it runs on the preroll before the unit played last,
    /// and its output up to that unit, with its latency, is dropped. The new epoch continues the position of the old
    /// one, at the new rate: the units the player's decoder drops end where the old epoch stopped, so its content goes
    /// on from the unit played last on the same scale.
    /// </summary>
    /// <param name="located">The front unit played last</param>
    /// <param name="played">The output position the old epoch stopped at</param>
    /// <param name="oldOutputRate">Output units per second of the old epoch</param>
    /// <param name="plan">The new chain</param>
    /// <param name="epoch">The new epoch</param>
    /// <returns>Where the new epoch starts and what it drops</returns>
    private Resumption Restart(ulong located, ulong played, uint oldOutputRate, StreamPlan plan, WireU64 epoch)
    {
        Front front = plan.Front;
        ulong frontRate = front.Rate;
        ulong outputRate = plan.OutputRate;
        // The preroll is a whole number of output units: a multiple of the granule and of the front units spanned by
        // a whole number of output units
        ulong span = frontRate / Gcd(frontRate, outputRate);
        ulong step = front.Granule / Gcd(front.Granule, span) * span;
        ulong resume = located / front.Granule * front.Granule;
        ulong wanted = (plan.Settling + PrerollSeconds * frontRate + step - 1) / step * step;
        ulong held = this._buffer.Seek(resume > wanted ? resume - wanted : 0);
        ulong preroll = 0;
        if (held > resume)
        {
            resume = held;
        }
        else
        {
            preroll = (resume - held) / step * step;
            this._buffer.Seek(resume - preroll);
        }
        UInt128 output = (UInt128)played * outputRate / oldOutputRate;
        ulong stopped = output > ulong.MaxValue ? ulong.MaxValue : (ulong)output;
        ulong start = stopped - Math.Min(stopped, plan.CodecDelay);
        return new Resumption(
            new Anchor(epoch, start + plan.CodecDelay, resume, plan.OutputRate, front.Rate),
            preroll * outputRate / frontRate + plan.Latency,
            start);
    }

    /// <summary>
    /// Greatest common divisor
    /// </summary>
    /// <param name="left">The first number</param>
    /// <param name="right">The second number</param>
    /// <returns>The greatest number that divides both</returns>
    private static ulong Gcd(ulong left, ulong right)
    {
        while (right != 0)
        {
            ulong remainder = left % right;
            left = right;
            right = remainder;
        }
        return left;
    }

    /// <summary>
    /// Prepares the current epoch on the player and waits for the confirmation
    /// </summary>
    /// <param name="startPosition">The output position the epoch starts at</param>
    /// <param name="latencyUnits">The output units of chain latency ahead of the content</param>
    private async Task PrepareAsync(ulong startPosition, ulong latencyUnits)
    {
        PlayerEvents events;
        try
        {
            events = this._player.Prepare(
                this._epoch,
                this._plan.Output,
                new WireU64(startPosition),
                new WireU64(latencyUnits),
                new WireU64(this._plan.Processing));
            await this._player.WaitPreparedAsync(events, this._epoch, this._plan.Output, this._cancel);
        }
        catch (OperationCanceledException)
        {
            if (!this._cancel.IsCancellationRequested)
                throw;
            throw new InvalidOperationException("stream cancelled during prepare");
        }
        catch (PlayerHandleException error)
        {
            throw new InvalidOperationException($"player prepare failed: {error.Message}");
        }
    }

    /// <summary>
    /// Stops the current epoch on the player
    /// </summary>
    /// <returns>The output position the player stopped at</returns>
    private async Task<ulong> StopAsync()
    {
        PlayerFeed events = this._player.Feed();
        try
        {
            this._player.Stop(this._epoch);
        }
        catch (PlayerHandleException error)
        {
            throw new InvalidOperationException($"player stop failed: {error.Message}");
        }
        using CancellationTokenSource timeout = new CancellationTokenSource(s_stopReceipt);
        while (true)
        {
            ControlMessage message;
            try
            {
                message = await events.RecvAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("player stop receipt timed out");
            }
            catch (PlayerHandleException error)
            {
                throw new InvalidOperationException($"player events failed: {error.Message}");
            }
            switch (message)
            {
                case ControlMessage.Stopped stopped when stopped.Epoch == this._epoch:
                    return stopped.Position.Value;
                case ControlMessage.Error fatal when fatal.Fatal:
                    throw new InvalidOperationException($"player fatal error: {fatal.Message}");
            }
        }
    }

    /// <summary>
    /// Sends a stream event unless the stream is cancelled
    /// </summary>
    /// <param name="streamEvent">The event for the actor</param>
    private async Task SendAsync(StreamEvent streamEvent)
    {
        try
        {
            await this._events.WriteAsync(streamEvent, this._cancel);
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("stream cancelled");
        }
        catch (ChannelClosedException)
        {
            throw new InvalidOperationException("stream event receiver closed");
        }
    }

    /// <summary>
    /// Waits for the actor to acknowledge an event
    /// </summary>
    /// <param name="acknowledged">Completed by the actor</param>
    private async Task WaitAsync(TaskCompletionSource acknowledged)
    {
        try
        {
            await acknowledged.Task.WaitAsync(this._cancel);
        }
        catch (OperationCanceledException)
        {
            if (this._cancel.IsCancellationRequested)
                throw new InvalidOperationException("stream cancelled");
            throw new InvalidOperationException("stream event was not acknowledged");
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The actor's side of the stream
    /// </summary>
    public StreamHandle Handle { get; }

    #endregion

    #region Nested classes

    /// <summary>
    /// Where a new chain resumes the stream after a swap
    /// </summary>
    /// <param name="Anchor">Where the content of the new epoch starts on the front and on the output</param>
    /// <param name="Discard">The output units the new epoch drops first</param>
    /// <param name="StartPosition">The output position of the first unit the new epoch sends</param>
    private sealed record Resumption(Anchor Anchor, ulong Discard, ulong StartPosition);

    #endregion
}
