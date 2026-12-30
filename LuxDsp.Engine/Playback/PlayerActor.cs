// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Sources;
using LuxHPA.Common;
using LuxHPA.Protocol.Messages;
using System.Runtime.ExceptionServices;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The playback actor of a player: it holds the session with the music server, turns its track requests into streams
/// on the player and reports the playback back to the music server
/// </summary>
/// <remarks>
/// Consecutive tracks that share a chain join the stream of the first one, gapless; the others start a new stream
/// once the current one has ended
/// </remarks>
internal sealed class PlayerActor
{
    #region Fields

    /// <summary>
    /// The player in the source, released when the actor ends
    /// </summary>
    private readonly ISourcePlayer _joined;

    /// <summary>
    /// The volume curve of the music server
    /// </summary>
    private readonly VolumeCurve _curve;

    /// <summary>
    /// The epoch the next stream or swap takes
    /// </summary>
    private ulong _nextEpoch;

    #endregion

    #region Constructor

    /// <summary>
    /// The actor of <paramref name="active"/>
    /// </summary>
    /// <param name="active">The player</param>
    /// <param name="registry">The players</param>
    /// <param name="profiles">The stored profiles</param>
    /// <param name="library">The impulses the profiles read</param>
    /// <param name="analyzer">Computes the automatic headroom of a chain</param>
    /// <param name="engine">The engines the player plays with</param>
    /// <param name="slots">The streams that may play at once</param>
    /// <param name="joined">The player in the source, released when the actor ends</param>
    /// <param name="curve">The volume curve of the music server</param>
    /// <param name="output">The output of the player and the level held on it</param>
    /// <param name="logger">The log of the actor</param>
    public PlayerActor(
        ActivePlayer active,
        PlayerRegistry registry,
        ProfileRepository profiles,
        ImpulseLibrary library,
        ResponseAnalyzer analyzer,
        PlaybackEngines engine,
        PipelineSlots slots,
        ISourcePlayer joined,
        VolumeCurve curve,
        OutputLevel output,
        ILogger logger)
    {
        this.Active = active;
        this.Registry = registry;
        this.Profiles = profiles;
        this.Library = library;
        this.Analyzer = analyzer;
        this.Engine = engine;
        this.Slots = slots;
        this._joined = joined;
        this._curve = curve;
        this.Output = output;
        this.Logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The failure of a command to the player, with the reason the handle gives
    /// </summary>
    /// <param name="error">The refusal of the handle</param>
    /// <returns>The failure to throw</returns>
    public static InvalidOperationException HandleFailure(PlayerHandleException error) =>
        new InvalidOperationException($"player handle error: {error.Message}", error);

    /// <summary>
    /// Keeps a session with the music server open for the player, reconnecting with backoff, until the player
    /// disconnects or <paramref name="cancel"/>; then releases the player from the source
    /// </summary>
    /// <param name="cancel">Stops the actor</param>
    /// <returns>A task that completes once the actor has stopped</returns>
    /// <exception cref="InvalidOperationException">The player is gone before the first session</exception>
    public async Task RunAsync(CancellationToken cancel)
    {
        using ISourcePlayer joined = this._joined;
        ExponentialBackoff backoff = new ExponentialBackoff(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(10));
        try
        {
            this._nextEpoch = this.Active.Handle.NextEpoch();
        }
        catch (PlayerHandleException error)
        {
            throw HandleFailure(error);
        }

        while (!cancel.IsCancellationRequested && !this.Active.Handle.IsDisconnected)
        {
            Session? session = null;
            try
            {
                session = await joined.ConnectAsync(cancel);
            }
            catch (Exception error)
            {
                // The actor stops: the connect in progress is not a failure
                if (error is OperationCanceledException && cancel.IsCancellationRequested)
                    break;

                PlaybackLog.ConnectFailed(this.Logger, error.Message);
            }

            if (session is not null)
            {
                this.Registry.SetSourceStatus(this.Active.Id, this.Active.Generation, true, null);
                MusicServerVolume volume = new MusicServerVolume(this._curve, joined.VolumeReturn, session.VolumeReturn);
                Connection connection = new Connection(this, session, volume, cancel);
                try
                {
                    await connection.RunAsync();
                }
                catch (Exception error)
                {
                    PlaybackLog.SessionLost(this.Logger, error.Message);
                }
                await session.Reports.CloseAsync();
                // A source that takes the connection and drops it unheard is retried as one that refuses it
                if (connection.SourceHeard)
                    backoff.Reset();
            }

            this.Registry.SetSourceStatus(this.Active.Id, this.Active.Generation, false, "disconnected");
            try
            {
                await backoff.WaitAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Takes the next player epoch
    /// </summary>
    /// <returns>The epoch</returns>
    /// <exception cref="InvalidOperationException">The epochs are exhausted</exception>
    public WireU64 AllocateEpoch()
    {
        if (this._nextEpoch == ulong.MaxValue)
            throw new InvalidOperationException("epoch exhausted");

        return new WireU64(this._nextEpoch++);
    }

    /// <summary>
    /// Stops the task of <paramref name="track"/> and ends its epoch on the player, if the player knows it
    /// </summary>
    /// <param name="track">The track</param>
    /// <param name="terminal">How the track ends</param>
    /// <returns>The epoch whose receipt to wait for, if any</returns>
    /// <exception cref="InvalidOperationException">The player refused the terminal command</exception>
    public async Task<WireU64?> TerminateTrackAsync(CurrentTrack track, TrackTerminal terminal)
    {
        WireU64 epoch = track.Epoch;
        await track.Cancel.CancelAsync();
        WireU64? receipt = null;
        Exception? failure = null;
        bool sent;
        try
        {
            sent = this.Active.Handle.NextEpoch() > epoch.Value;
        }
        catch (PlayerHandleException error)
        {
            track.Drop();
            throw HandleFailure(error);
        }

        if (sent)
        {
            try
            {
                receipt = this.SendTerminal(terminal, epoch);
            }
            catch (InvalidOperationException error)
            {
                failure = error;
            }
        }
        await track.CancelAndJoinAsync();
        if (failure is not null)
            ExceptionDispatchInfo.Throw(failure);

        if (sent)
            return receipt;

        // Prepare may have raced with the cancellation; after the join no task can still issue it
        try
        {
            return this.Active.Handle.NextEpoch() > epoch.Value ? this.SendTerminal(terminal, epoch) : null;
        }
        catch (PlayerHandleException error)
        {
            throw HandleFailure(error);
        }
    }

    /// <summary>
    /// Ends <paramref name="epoch"/> on the player with <paramref name="terminal"/>
    /// </summary>
    /// <param name="terminal">How the track ends</param>
    /// <param name="epoch">The epoch to end</param>
    /// <returns>The epoch whose receipt to wait for, if any</returns>
    /// <exception cref="InvalidOperationException">The player refused the command; it is disconnected.</exception>
    public WireU64? SendTerminal(TrackTerminal terminal, WireU64 epoch)
    {
        try
        {
            if (terminal == TrackTerminal.Flush)
            {
                this.Active.Handle.Flush(epoch);
            }
            else
            {
                this.Active.Handle.Stop(epoch);
            }
            return epoch;
        }
        catch (PlayerHandleException error)
        {
            // A failed Prepare can clear the epoch before the track task reports the failure: there is no receipt to
            // await
            if (error.Error == HandleError.StaleEpoch)
                return null;

            this.Active.Handle.Disconnect();
            throw HandleFailure(error);
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The player
    /// </summary>
    public ActivePlayer Active { get; }

    /// <summary>
    /// The players
    /// </summary>
    public PlayerRegistry Registry { get; }

    /// <summary>
    /// The stored profiles
    /// </summary>
    public ProfileRepository Profiles { get; }

    /// <summary>
    /// The impulses the profiles read
    /// </summary>
    public ImpulseLibrary Library { get; }

    /// <summary>
    /// Computes the automatic headroom of a chain
    /// </summary>
    public ResponseAnalyzer Analyzer { get; }

    /// <summary>
    /// The engines the player plays with
    /// </summary>
    public PlaybackEngines Engine { get; }

    /// <summary>
    /// The streams that may play at once
    /// </summary>
    public PipelineSlots Slots { get; }

    /// <summary>
    /// The output of the player and the level held on it
    /// </summary>
    public OutputLevel Output { get; }

    /// <summary>
    /// The log of the actor
    /// </summary>
    public ILogger Logger { get; }

    #endregion
}
