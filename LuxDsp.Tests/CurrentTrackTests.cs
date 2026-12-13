using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Playback;
using LuxDsp.Engine.Players;
using LuxHPA.Protocol.Messages;
using System.Threading.Channels;

namespace LuxDsp.Tests;

/// <summary>
/// The transport controls of the current track before the player has prepared its epoch
/// </summary>
public sealed class CurrentTrackTests
{
    #region Public methods

    /// <summary>
    /// Only an immediate pause stops the track and every resume starts it; each control waits for the preparation, in
    /// order
    /// </summary>
    [Fact]
    public void TheControlsWaitForThePreparationAndSetTheRunningState()
    {
        using CancellationTokenSource cancel = new CancellationTokenSource();
        CurrentTrack track = NewTrack(cancel);
        Dictionary<ulong, FiniteControl> finite = new Dictionary<ulong, FiniteControl>();

        track.Transport(new Transport(TransportKind.Resume, 5), null!, finite);
        Assert.True(track.Running);
        track.Transport(new Transport(TransportKind.Pause, 100), null!, finite);
        Assert.True(track.Running);
        track.Transport(new Transport(TransportKind.Skip, 0), null!, finite);
        Assert.True(track.Running);
        track.Transport(new Transport(TransportKind.Pause, 0), null!, finite);
        Assert.False(track.Running);
        track.Transport(new Transport(TransportKind.Resume, 0), null!, finite);
        Assert.True(track.Running);

        Assert.Equal(
            [
                new Transport(TransportKind.Resume, 5),
                new Transport(TransportKind.Pause, 100),
                new Transport(TransportKind.Skip, 0),
                new Transport(TransportKind.Pause, 0),
                new Transport(TransportKind.Resume, 0),
            ],
            track.DeferredControlQueue);
        Assert.Empty(finite);
    }

    /// <summary>
    /// The controls that wait for the preparation are bounded
    /// </summary>
    [Fact]
    public void AControlBeyondTheBoundIsRefused()
    {
        using CancellationTokenSource cancel = new CancellationTokenSource();
        CurrentTrack track = NewTrack(cancel);
        Dictionary<ulong, FiniteControl> finite = new Dictionary<ulong, FiniteControl>();

        for (int index = 0; index < 32; index++)
            track.Transport(new Transport(TransportKind.Skip, 10), null!, finite);

        Assert.Throws<InvalidOperationException>(() => track.Transport(new Transport(TransportKind.Skip, 10), null!, finite));
        Assert.Equal(32, track.DeferredControlQueue.Count);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A track whose epoch the player has not prepared yet; the player is never reached before the preparation
    /// </summary>
    /// <param name="cancel">Stops the track task</param>
    /// <returns>The track</returns>
    private static CurrentTrack NewTrack(CancellationTokenSource cancel)
    {
        return new CurrentTrack
        {
            Epoch = new WireU64(1),
            StreamId = new WireU64(1),
            Setup = new TrackSetup(null, PlayerConversion.Default),
            Release = Channel.CreateBounded<uint>(4).Writer,
            Cancel = cancel,
            Task = Task.CompletedTask,
            Autoplay = true,
        };
    }

    #endregion
}
