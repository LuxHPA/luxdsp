using LuxDsp.Engine.Playback;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Tests;

/// <summary>
/// The volume of the music server in a session: what goes back to it, and what its volumes on the stream are
/// </summary>
public sealed class MusicServerVolumeTests
{
    #region Public methods

    /// <summary>
    /// The level of the device goes back on the curve of the music server, and the volume the music server then sets
    /// with its gain confirms it once, after which a repeat is an echo and another volume a command
    /// </summary>
    [Fact]
    public void TheEchoOfTheVolumeSentConfirmsIt()
    {
        FakeReturn sent = new FakeReturn(level => level);
        MusicServerVolume volume = new MusicServerVolume(LmsVolume.SqueezePlay, sent);

        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(LmsVolume.SqueezePlay, 30)));
        Assert.Equal(new SourceVolume(41, LmsVolume.SqueezePlay.GainForVolume(41)), volume.Send(41));
        Assert.Equal([41], sent.Volumes);
        Assert.Equal(VolumeEcho.Confirmation, volume.Received(Adjustable(LmsVolume.SqueezePlay, 41)));
        Assert.Equal(VolumeEcho.Echo, volume.Received(Adjustable(LmsVolume.SqueezePlay, 41)));
        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(LmsVolume.SqueezePlay, 20)));
    }

    /// <summary>
    /// The echo of a volume sent before the latest one is dropped, and the echo of the latest one confirms it
    /// </summary>
    [Fact]
    public void AnOlderEchoIsDroppedBeforeTheConfirmation()
    {
        MusicServerVolume volume = new MusicServerVolume(LmsVolume.SqueezePlay, new FakeReturn(level => level));

        volume.Received(Adjustable(LmsVolume.SqueezePlay, 30));
        volume.Send(40);
        volume.Send(60);

        Assert.Equal(VolumeEcho.Echo, volume.Received(Adjustable(LmsVolume.SqueezePlay, 40)));
        Assert.Equal(VolumeEcho.Confirmation, volume.Received(Adjustable(LmsVolume.SqueezePlay, 60)));
    }

    /// <summary>
    /// A change between a fixed and an adjustable output level is a command even with the gain of a volume sent
    /// </summary>
    [Fact]
    public void AChangeOfFixedLevelIsACommand()
    {
        MusicServerVolume volume = new MusicServerVolume(LmsVolume.SqueezePlay, new FakeReturn(level => level));

        volume.Received(Adjustable(LmsVolume.SqueezePlay, 30));
        volume.Send(100);

        Assert.Equal(VolumeEcho.Command, volume.Received(Fixed()));
        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(LmsVolume.SqueezePlay, 100)));
    }

    /// <summary>
    /// A volume the music server does not answer, as one Roon already holds, waits for no echo, so the same gain is a
    /// command
    /// </summary>
    [Fact]
    public void AVolumeWithoutEchoWaitsForNone()
    {
        MusicServerVolume volume = new MusicServerVolume(RoonVolume.Squeezebox, new FakeReturn(_ => null));

        volume.Received(Adjustable(RoonVolume.Squeezebox, 30));

        Assert.Equal(new SourceVolume(50, RoonVolume.Squeezebox.GainForVolume(50)), volume.Send(50));
        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(RoonVolume.Squeezebox, 50)));
    }

    /// <summary>
    /// A volume sent while Roon mutes the endpoint comes back as the gain of volume 0
    /// </summary>
    [Fact]
    public void AMutedEndpointEchoesVolumeZero()
    {
        MusicServerVolume volume = new MusicServerVolume(RoonVolume.Squeezebox, new FakeReturn(_ => 0));

        volume.Received(Adjustable(RoonVolume.Squeezebox, 30));
        volume.Send(50);

        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(RoonVolume.Squeezebox, 50)));
        Assert.Equal(VolumeEcho.Confirmation, volume.Received(Adjustable(RoonVolume.Squeezebox, 0)));
    }

    /// <summary>
    /// Without a return the player follows the music server one way: nothing is sent, and every volume is a command
    /// </summary>
    [Fact]
    public void WithoutAReturnEveryVolumeIsACommand()
    {
        MusicServerVolume volume = new MusicServerVolume(LmsVolume.SqueezePlay, null);

        Assert.False(volume.TwoWay);
        Assert.Null(volume.Send(41));
        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(LmsVolume.SqueezePlay, 41)));
        Assert.Equal(VolumeEcho.Command, volume.Received(Adjustable(LmsVolume.SqueezePlay, 41)));
        Assert.Equal(VolumeEcho.Command, volume.Received(Fixed()));
        Assert.Null(volume.Failure.Current.Value);
    }

    /// <summary>
    /// The failure of the session is the one of the return
    /// </summary>
    [Fact]
    public void TheFailureIsTheOneOfTheReturn()
    {
        FakeReturn sent = new FakeReturn(level => level);
        MusicServerVolume volume = new MusicServerVolume(LmsVolume.SqueezePlay, sent);

        sent.Failure.Publish("lms_volume_not_sent");

        Assert.True(volume.TwoWay);
        Assert.Equal("lms_volume_not_sent", volume.Failure.Current.Value);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The volume the music server sets for <paramref name="volume"/> on <paramref name="curve"/>, on both channels
    /// </summary>
    /// <param name="curve">The curve of the music server</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <returns>The volume command</returns>
    private static SessionCommand.Volume Adjustable(VolumeCurve curve, int volume)
    {
        uint gain = (uint)curve.GainForVolume(volume);
        return new SessionCommand.Volume(gain, gain, volume, false);
    }

    /// <summary>
    /// A fixed output level of the music server
    /// </summary>
    /// <returns>The volume command</returns>
    private static SessionCommand.Volume Fixed()
    {
        return new SessionCommand.Volume(SessionCommand.Volume.UnityGain, SessionCommand.Volume.UnityGain, VolumeCurve.MaxVolume, true);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A return that records the volumes sent and answers each with the echo a function gives
    /// </summary>
    private sealed class FakeReturn : IVolumeReturn
    {
        #region Fields

        /// <summary>
        /// The echo of each volume sent
        /// </summary>
        private readonly Func<int, int?> _echo;

        #endregion

        #region Constructor

        /// <summary>
        /// A return that answers each volume sent with what <paramref name="echo"/> gives
        /// </summary>
        /// <param name="echo">The echo of each volume sent</param>
        public FakeReturn(Func<int, int?> echo)
        {
            this._echo = echo;
        }

        #endregion

        #region Public methods

        /// <inheritdoc/>
        public int? Send(int volume)
        {
            this.Volumes.Add(volume);
            return this._echo(volume);
        }

        #endregion

        #region Properties

        /// <summary>
        /// The volumes sent, in order
        /// </summary>
        public List<int> Volumes { get; } = new List<int>();

        /// <inheritdoc/>
        public Watch<string?> Failure { get; } = new Watch<string?>(null);

        #endregion
    }

    #endregion
}
