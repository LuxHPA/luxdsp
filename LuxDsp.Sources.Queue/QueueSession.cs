// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Queue;

/// <summary>
/// A session of a player with its queue
/// </summary>
/// <param name="queue">The queue</param>
internal sealed class QueueSession(PlayerQueue queue) : InProcessSession
{
    #region Public methods

    /// <summary>
    /// Starts a track, after the one that plays if there is one
    /// </summary>
    /// <param name="playback">The start</param>
    public void Start(QueuePlayback playback) =>
        this.Enqueue(new SessionCommand.Start(new PlaybackRequest(playback)));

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
        if (sessionEvent.Track is PlaybackRequest request)
            queue.Take(request.Playback, sessionEvent.Kind, report);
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

    #region Nested classes

    /// <summary>
    /// The request of a start, which the engine gives back in what it reports of it
    /// </summary>
    /// <param name="Playback">The start</param>
    private sealed record PlaybackRequest(QueuePlayback Playback) : TrackRequest(
        new FileOrigin(Playback.Entry.Track.File, Playback.Start),
        Playback.Entry.Track.Format,
        Autoplay: true,
        AwaitsRelease: false);

    #endregion
}
