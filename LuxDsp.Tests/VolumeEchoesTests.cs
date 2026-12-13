using LuxDsp.Engine.Playback;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Tests;

/// <summary>
/// The echoes of the volumes sent to a music server, on the curves of LMS and Roon
/// </summary>
public sealed class VolumeEchoesTests
{
    #region Public methods

    /// <summary>
    /// LMS answers a volume with its gain twice; the same gain after that is a command
    /// </summary>
    [Fact]
    public void LmsAnswersAVolumeTwiceAndThenSetsItAgainAsACommand()
    {
        VolumeEchoes echoes = new VolumeEchoes(LmsVolume.SqueezePlay);
        int gain = LmsVolume.SqueezePlay.GainForVolume(50);

        echoes.Sent(50);

        Assert.Equal(VolumeEcho.Confirmation, echoes.Received(gain));
        Assert.Equal(VolumeEcho.Echo, echoes.Received(gain));
        Assert.Equal(VolumeEcho.Command, echoes.Received(gain));
    }

    /// <summary>
    /// Two volumes sent with the same gain each wait for their own echo
    /// </summary>
    [Fact]
    public void TwoVolumesOfTheSameGainWaitForTheirOwnEchoes()
    {
        VolumeEchoes echoes = new VolumeEchoes(LmsVolume.SqueezePlay);
        int gain = LmsVolume.SqueezePlay.GainForVolume(41);

        Assert.Equal(gain, LmsVolume.SqueezePlay.GainForVolume(42));
        echoes.Sent(41);
        echoes.Sent(42);

        Assert.Equal(VolumeEcho.Echo, echoes.Received(gain));
        Assert.Equal(VolumeEcho.Echo, echoes.Received(gain));
        Assert.Equal(VolumeEcho.Confirmation, echoes.Received(gain));
        Assert.Equal(VolumeEcho.Echo, echoes.Received(gain));
        Assert.Equal(VolumeEcho.Command, echoes.Received(gain));
    }

    /// <summary>
    /// The gain of a volume sent before the latest one is an echo, and a gain never sent a command
    /// </summary>
    [Fact]
    public void AnOlderVolumeIsAnEchoAndAnUnknownGainACommand()
    {
        VolumeEchoes echoes = new VolumeEchoes(LmsVolume.SqueezePlay);

        echoes.Sent(30);
        echoes.Sent(40);
        echoes.Sent(40);

        Assert.Equal(VolumeEcho.Command, echoes.Received(LmsVolume.SqueezePlay.GainForVolume(35)));
        Assert.Equal(VolumeEcho.Echo, echoes.Received(LmsVolume.SqueezePlay.GainForVolume(30)));
        Assert.Equal(VolumeEcho.Confirmation, echoes.Received(LmsVolume.SqueezePlay.GainForVolume(40)));
        Assert.Equal(VolumeEcho.Command, echoes.Received(LmsVolume.SqueezePlay.GainForVolume(30)));
    }

    /// <summary>
    /// Every neutral volume sent to Roon comes back as the confirmation of the latest one
    /// </summary>
    [Fact]
    public void EveryNeutralVolumeSentToRoonComesBackAsItsConfirmation()
    {
        for (int volume = 0; volume <= VolumeCurve.MaxVolume; volume++)
        {
            VolumeEchoes echoes = new VolumeEchoes(RoonVolume.Squeezebox);
            echoes.Sent(volume);

            Assert.Equal(VolumeEcho.Confirmation, echoes.Received(RoonVolume.Squeezebox.GainForVolume(volume)));
            Assert.Equal(VolumeEcho.Command, echoes.Received(RoonVolume.Squeezebox.GainForVolume(volume == 100 ? 0 : 100)));
        }
    }

    /// <summary>
    /// A muted Roon endpoint answers with the gain of volume 0
    /// </summary>
    [Fact]
    public void AMutedRoonEndpointAnswersWithTheGainOfVolumeZero()
    {
        VolumeEchoes echoes = new VolumeEchoes(RoonVolume.Squeezebox);

        // The return records volume 0 for a muted endpoint, whatever volume it sends
        echoes.Sent(0);

        Assert.Equal(VolumeEcho.Command, echoes.Received(RoonVolume.Squeezebox.GainForVolume(60)));
        Assert.Equal(VolumeEcho.Confirmation, echoes.Received(RoonVolume.Squeezebox.GainForVolume(0)));
    }

    #endregion
}
