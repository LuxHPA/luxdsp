using LuxDsp.Sources;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Tests;

/// <summary>
/// The volume curve of a Squeezebox in Roon
/// </summary>
public sealed class RoonVolumeTests
{
    #region Public methods

    /// <summary>
    /// The gains go from −49.5 dB to unity, growing with the volume, with 8 bits from −30 dB
    /// </summary>
    [Fact]
    public void GainsOfRoonGoFromMinus49AndAHalfDecibelsToUnity()
    {
        Assert.Equal(65_536, RoonVolume.Squeezebox.GainForVolume(100));
        Assert.Equal((int)(Math.Pow(10, -5000.0 / 101 / 20) * 65_536 + 0.5), RoonVolume.Squeezebox.GainForVolume(0));
        Assert.Equal(-49.5, RoonVolume.Squeezebox.LevelOf(0)!.Value, 1);
        for (int volume = 1; volume <= VolumeCurve.MaxVolume; volume++)
        {
            int gain = RoonVolume.Squeezebox.GainForVolume(volume);
            Assert.True(gain >= RoonVolume.Squeezebox.GainForVolume(volume - 1));
            // From −30 dB the gain keeps 8 bits, as dBToFixed of LMS
            if (50.0 / 101.0 * (volume - 100) >= -30.0)
                Assert.Equal(0, gain % 256);
        }

        Assert.Equal(RoonVolume.Squeezebox.GainForVolume(41), RoonVolume.Squeezebox.GainForVolume(42));
        Assert.Equal(42, RoonVolume.Squeezebox.VolumeForGain(RoonVolume.Squeezebox.GainForVolume(41)));
    }

    /// <summary>
    /// Neutral volume 0 is −49.5 dB and neutral volume 100 is unity gain
    /// </summary>
    [Fact]
    public void TheEndsOfRoonAreNeutralZeroAtMinus49AndAHalfDecibelsAndNeutralHundredAtUnity()
    {
        SourceVolume lowest = RoonVolume.Squeezebox.Adopt(0);
        Assert.Equal(new SourceVolume(0, RoonVolume.Squeezebox.GainForVolume(0)), lowest);
        Assert.Equal(-49.5, RoonVolume.Squeezebox.LevelOf(0)!.Value, 1);
        Assert.Equal(0, RoonVolume.Squeezebox.VolumeForGain(lowest.GainQ16_16));

        SourceVolume highest = RoonVolume.Squeezebox.Adopt(100);
        Assert.Equal(new SourceVolume(100, 65_536), highest);
        Assert.Equal(0.0, RoonVolume.Squeezebox.LevelOf(100));
        Assert.Equal(100, RoonVolume.Squeezebox.VolumeForGain(highest.GainQ16_16));
    }

    #endregion
}
