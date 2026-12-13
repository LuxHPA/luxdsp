namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The volume curve of a SqueezePlay player in LMS
/// </summary>
public sealed class LmsVolumeTests
{
    #region Static fields

    /// <summary>
    /// The new gain of <c>audg</c> for volumes 0 to 100, printed by running the subroutines of LMS 9.1.2
    /// (<c>dBToFixed</c> and <c>getVolume</c> of Squeezebox2.pm, <c>getVolumeParameters</c> of SqueezePlay.pm)
    /// </summary>
    private static readonly int[] s_lms =
    [
        0, 16, 18, 22, 26, 31, 36, 43, 51, 61, 72, 85, 101, 120, 142, 168, 200, 237, 281, 333, 395,
        468, 555, 658, 781, 926, 980, 1037, 1098, 1162, 1230, 1302, 1378, 1458, 1543, 1634, 1729,
        1830, 1937, 2050, 2048, 2304, 2304, 2560, 2816, 2816, 3072, 3328, 3328, 3584, 3840, 4096,
        4352, 4608, 4864, 5120, 5376, 5632, 6144, 6400, 6656, 7168, 7680, 7936, 8448, 8960, 9472,
        9984, 10752, 11264, 12032, 12544, 13312, 14080, 14848, 15872, 16640, 17664, 18688, 19968,
        20992, 22272, 23552, 24832, 26368, 27904, 29696, 31232, 33024, 35072, 37120, 39424, 41728,
        44032, 46592, 49408, 52224, 55296, 58624, 61952, 65536,
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// Each volume has the gain LMS gives it, and volume 0 has no level
    /// </summary>
    [Fact]
    public void GainsOfLmsAreThoseOfLms()
    {
        for (int volume = 0; volume <= VolumeCurve.MaxVolume; volume++)
            Assert.Equal(s_lms[volume], LmsVolume.SqueezePlay.GainForVolume(volume));
        Assert.Null(LmsVolume.SqueezePlay.LevelOf(0));
    }

    /// <summary>
    /// A gain shared by several volumes stands for the highest of them
    /// </summary>
    [Fact]
    public void TheVolumeOfAGainOfLmsIsTheHighestOfThoseThatShareIt()
    {
        Assert.Equal(40, LmsVolume.SqueezePlay.VolumeForGain(2_049));
        Assert.Equal(42, LmsVolume.SqueezePlay.VolumeForGain(2_304));
        Assert.Equal(39, LmsVolume.SqueezePlay.VolumeForGain(2_050));
    }

    #endregion
}
