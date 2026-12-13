using static LuxDsp.Sources.Roon.RoonPlayerControl;

namespace LuxDsp.Tests;

/// <summary>
/// The control of Roon sets the device of a player up once in the life of the player
/// </summary>
public sealed class RoonDeviceStepTests
{
    /// <summary>
    /// A disabled device not set up yet is enabled, once per connection
    /// </summary>
    [Fact]
    public void DisabledDeviceNotSetUpIsEnabledOncePerConnection()
    {
        Assert.Equal(DeviceStep.Enable, NextDeviceStep(false, false, false));
        Assert.Equal(DeviceStep.None, NextDeviceStep(false, false, true));
    }

    /// <summary>
    /// A device found enabled, by the control or by the user, is recorded as set up
    /// </summary>
    [Fact]
    public void EnabledDeviceNotSetUpIsRecorded()
    {
        Assert.Equal(DeviceStep.Record, NextDeviceStep(true, false, false));
        Assert.Equal(DeviceStep.Record, NextDeviceStep(true, false, true));
    }

    /// <summary>
    /// A device set up is the user's: disabled in Roon, it stays disabled
    /// </summary>
    /// <param name="enabled">Whether the device is enabled</param>
    /// <param name="attempted">Whether the control tried to enable the device on the current connection</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DeviceSetUpIsLeftToTheUser(bool enabled, bool attempted)
    {
        Assert.Equal(DeviceStep.None, NextDeviceStep(enabled, true, attempted));
    }

    /// <summary>
    /// Nothing is done while the records cannot be read or the device or its state is missing
    /// </summary>
    /// <param name="enabled">Whether the device is enabled; <see langword="null"/> while its state is missing</param>
    /// <param name="setUp">Whether the device is set up; <see langword="null"/> while the records cannot be read</param>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(null, false)]
    public void NothingIsDoneWithoutRecordsOrDeviceState(bool? enabled, bool? setUp)
    {
        Assert.Equal(DeviceStep.None, NextDeviceStep(enabled, setUp, false));
    }
}
