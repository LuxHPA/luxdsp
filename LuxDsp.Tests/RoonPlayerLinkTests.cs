using LuxDsp.Control;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Tests;

/// <summary>
/// The reason Roon did not take a volume of a player
/// </summary>
public sealed class RoonPlayerLinkTests
{
    /// <summary>
    /// A volume Roon refuses while the Squeezebox is connected is a failure
    /// </summary>
    [Fact]
    public void ARefusalOfAConnectedSqueezeboxIsAFailure()
    {
        Assert.Equal("roon_volume_not_sent", RoonPlayerLink.FailureOf(ControlErrorKind.NotFound, true));
        Assert.Equal("roon_volume_not_sent", RoonPlayerLink.FailureOf(ControlErrorKind.Failed, true));
    }

    /// <summary>
    /// A volume reported while the Squeezebox is not connected, as while the player is paused, is no failure
    /// </summary>
    [Fact]
    public void AVolumeWithoutTheSqueezeboxIsNoFailure()
    {
        Assert.Null(RoonPlayerLink.FailureOf(ControlErrorKind.NotFound, false));
        Assert.Null(RoonPlayerLink.FailureOf(ControlErrorKind.Failed, false));
    }

    /// <summary>
    /// Roon out of reach stays a failure whatever the state of the Squeezebox
    /// </summary>
    [Fact]
    public void RoonOutOfReachIsAFailure()
    {
        Assert.Equal("roon_unreachable", RoonPlayerLink.FailureOf(ControlErrorKind.Unavailable, false));
        Assert.Equal("roon_unreachable", RoonPlayerLink.FailureOf(ControlErrorKind.Unavailable, true));
    }
}
