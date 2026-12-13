using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Tests;

/// <summary>
/// The volume curves, on those of LMS and Roon: the volume of a gain, and the neutral volumes of the players converted
/// to their volumes
/// </summary>
public sealed class VolumeCurveTests
{
    #region Public methods

    /// <summary>
    /// The two curves
    /// </summary>
    public static TheoryData<string> Curves => new TheoryData<string> { "lms", "roon" };

    /// <summary>
    /// The volume of a gain is the volume whose gain is the closest to it without exceeding it
    /// </summary>
    /// <param name="name">The curve</param>
    [Theory]
    [MemberData(nameof(Curves))]
    public void TheVolumeOfAGainIsTheClosestNotAboveIt(string name)
    {
        VolumeCurve curve = Curve(name);
        List<int> gains = Enumerable.Range(0, 65_536 / 7 + 1).Select(step => step * 7).Append(65_536).ToList();

        foreach (int gain in gains)
        {
            int volume = curve.VolumeForGain(gain);
            Assert.True(curve.GainForVolume(volume) <= gain || volume == 0);
            for (int other = 0; other <= VolumeCurve.MaxVolume; other++)
            {
                Assert.True(
                    curve.GainForVolume(other) > gain || curve.GainForVolume(other) <= curve.GainForVolume(volume),
                    $"gain {gain} -> volume {volume}");
            }
        }

        for (int volume = 0; volume <= VolumeCurve.MaxVolume; volume++)
            Assert.Equal(curve.GainForVolume(volume), curve.GainForVolume(curve.VolumeForGain(curve.GainForVolume(volume))));

        Assert.Equal(100, curve.VolumeForGain(65_536));
        Assert.Equal(0, curve.VolumeForGain(15));
    }

    /// <summary>
    /// A neutral volume takes its gain, which goes back to a volume of the same gain that then stays put
    /// </summary>
    /// <param name="name">The curve</param>
    [Theory]
    [MemberData(nameof(Curves))]
    public void ANeutralVolumeGoesToItsGainAndBackWithoutDrift(string name)
    {
        VolumeCurve curve = Curve(name);

        for (int volume = 0; volume <= VolumeCurve.MaxVolume; volume++)
        {
            SourceVolume adopted = curve.Adopt(volume);
            Assert.Equal(new SourceVolume(volume, curve.GainForVolume(volume)), adopted);
            // Volumes that share a gain go back to the highest of them, of the same gain, which then stays put
            int back = curve.VolumeForGain(adopted.GainQ16_16);
            Assert.Equal(adopted.GainQ16_16, curve.GainForVolume(back));
            Assert.Equal(back, curve.VolumeForGain(curve.Adopt(back).GainQ16_16));
        }
    }

    /// <summary>
    /// Each level of the scale goes back to a volume of that level
    /// </summary>
    /// <param name="name">The curve</param>
    [Theory]
    [MemberData(nameof(Curves))]
    public void ALevelOfTheScaleGoesBackToItsVolume(string name)
    {
        VolumeCurve curve = Curve(name);

        foreach (double? level in curve.Levels)
            Assert.Equal(level, curve.LevelOf(curve.VolumeOf(level)));

        Assert.Equal(100, curve.VolumeOf(0.0));
        Assert.Equal(0, curve.VolumeOf(null));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The curve named <paramref name="name"/>
    /// </summary>
    /// <param name="name"><c>lms</c> or <c>roon</c></param>
    /// <returns>The curve</returns>
    private static VolumeCurve Curve(string name) => name == "roon" ? RoonVolume.Squeezebox : LmsVolume.SqueezePlay;

    #endregion
}
