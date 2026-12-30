// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// A session of a player with its queue. The engine reports events without the track they belong to: the session
/// follows the commands the engine carried out and tells the queue which start each event is of.
/// </summary>
/// <param name="queue">The queue</param>
internal sealed class QueueSession(PlayerQueue queue) : InProcessSession
{
    #region Fields

    /// <summary>
    /// The starts the engine has not carried out yet, in order
    /// </summary>
    private readonly ConcurrentQueue<QueuePlayback> _sent = new ConcurrentQueue<QueuePlayback>();

    /// <summary>
    /// What the engine plays, or prepares when nothing plays
    /// </summary>
    private QueuePlayback? _current;

    /// <summary>
    /// What the engine plays after <see cref="_current"/>
    /// </summary>
    private QueuePlayback? _next;

    /// <summary>
    /// Whether the engine reported the start of <see cref="_current"/>
    /// </summary>
    private bool _started;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts a track, after the one that plays if there is one
    /// </summary>
    /// <param name="playback">The start</param>
    public void Start(QueuePlayback playback)
    {
        QueueTrack track = playback.Entry.Track;
        this._sent.Enqueue(playback);
        this.Enqueue(new SessionCommand.Start(new TrackRequest(
            new FileOrigin(track.File, playback.Start), track.Format, Autoplay: true, AwaitsRelease: false)));
    }

    /// <summary>
    /// Ends the track that plays and withdraws the one after it
    /// </summary>
    public void Stop() => this.Enqueue(SessionCommand.Stop);

    /// <summary>
    /// Withdraws the track after the one that plays
    /// </summary>
    public void Withdraw() => this.Enqueue(SessionCommand.Flush);

    /// <summary>
    /// Holds the track that plays, and asks for its position: the engine reports none by itself in pause
    /// </summary>
    public void Pause()
    {
        this.Enqueue(new SessionCommand.Pause(0));
        this.Enqueue(new SessionCommand.Status(0));
    }

    /// <summary>
    /// Goes on with the track held
    /// </summary>
    public void Resume() => this.Enqueue(new SessionCommand.Resume(0));

    /// <summary>
    /// Gives the player a volume
    /// </summary>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <param name="muted">Whether the player is muted</param>
    public void SetVolume(int volume, bool muted) => this.EnqueueVolume(QueueControl.VolumeCurve, volume, muted);

    /// <inheritdoc/>
    public override void Send(SessionEvent sessionEvent, in PlaybackReport report)
    {
        QueuePlayback? playback = this._current;
        switch (sessionEvent.Kind)
        {
            case SessionEventKind.Started:
                if (this._started && this._next is not null)
                    this.Advance();
                playback = this._current;
                this._started = true;
                break;
            case SessionEventKind.SourceComplete:
                // The engine reads the files in order, and the next one is sent once the current one is read
                playback = this._next ?? this._current;
                break;
            case SessionEventKind.TrackEnded:
                this.Advance();
                break;
        }

        if (playback is not null)
            queue.Take(playback, sessionEvent.Kind, report);
    }

    /// <inheritdoc/>
    public override void RefuseTrack() => this.Failure.Publish("the engine refused the next track of the queue");

    /// <inheritdoc/>
    public override Task CloseAsync()
    {
        queue.Disconnect(this);
        return base.CloseAsync();
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override void CarriedOut(SessionCommand command)
    {
        if (command is SessionCommand.Start && this._sent.TryDequeue(out QueuePlayback? playback))
        {
            if (this._current is null)
                this._current = playback;
            else
                this._next = playback;
        }
        else if (command == SessionCommand.Flush)
        {
            this._next = null;
        }
        else if (command == SessionCommand.Stop)
        {
            this._next = null;
            this.Advance();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The engine goes on to the next track, or to nothing
    /// </summary>
    private void Advance()
    {
        this._current = this._next;
        this._next = null;
        this._started = false;
    }

    #endregion
}
