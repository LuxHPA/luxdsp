using LuxDsp.Engine;

namespace LuxDsp.Tests;

/// <summary>
/// The check of each Vulkan profile from the run of its test chain
/// </summary>
public sealed class VulkanProbeTests
{
    #region Static fields

    /// <summary>
    /// A device without <c>shaderFloat64</c>
    /// </summary>
    private static readonly VulkanDevice s_withoutFloat64 = new VulkanDevice("Apple M5 Pro", "1.1.357", false);

    /// <summary>
    /// A device with <c>shaderFloat64</c>
    /// </summary>
    private static readonly VulkanDevice s_withFloat64 = new VulkanDevice("NVIDIA GeForce RTX 3080", "1.3.280", true);

    /// <summary>
    /// The diagnostics of a run that found no device with <c>shaderFloat64</c> for the reference profile
    /// </summary>
    private static readonly Dictionary<string, string> s_noFloat64Device = new Dictionary<string, string>
    {
        ["result.status"] = "error",
        ["result.message"] = "the Vulkan reference profile needs a device with shaderFloat64, and no Vulkan device has it",
    };

    #endregion

    #region Public methods

    /// <summary>
    /// The reference profile on a host whose device has no FP64, and whose run reached no device, lacks FP64
    /// </summary>
    [Fact]
    public void ReferenceWithoutFloat64LacksFloat64()
    {
        VulkanProfileCheck check = VulkanEngine.CheckProfile(
            new VulkanEngine.ProfileRun(VulkanProfile.Reference, s_noFloat64Device, null, false),
            s_withoutFloat64);

        Assert.False(check.Available);
        Assert.Equal("vulkan_no_fp64", check.Reason?.Code);
        Assert.Equal(s_noFloat64Device["result.message"], check.Reason?.Detail);
    }

    /// <summary>
    /// A reference run that fails on a host whose device has FP64 is a failed test chain
    /// </summary>
    [Fact]
    public void ReferenceFailingWithFloat64IsAFailedChain()
    {
        VulkanProfileCheck check = VulkanEngine.CheckProfile(
            new VulkanEngine.ProfileRun(VulkanProfile.Reference, s_noFloat64Device, null, false),
            s_withFloat64);

        Assert.False(check.Available);
        Assert.Equal("vulkan_test_failed", check.Reason?.Code);
    }

    /// <summary>
    /// A reference run that reached a device and failed there is a failed test chain, even without FP64 on the device
    /// the probe found
    /// </summary>
    [Fact]
    public void ReferenceFailingOnADeviceIsAFailedChain()
    {
        Dictionary<string, string> values = new Dictionary<string, string>(s_noFloat64Device)
        {
            ["device.gpu.name"] = "Other GPU",
        };

        VulkanProfileCheck check = VulkanEngine.CheckProfile(
            new VulkanEngine.ProfileRun(VulkanProfile.Reference, values, null, false),
            s_withoutFloat64);

        Assert.Equal("vulkan_test_failed", check.Reason?.Code);
    }

    /// <summary>
    /// The other profiles do not need FP64: their failure is a failed test chain
    /// </summary>
    [Fact]
    public void OtherProfilesFailingAreFailedChains()
    {
        VulkanProfileCheck check = VulkanEngine.CheckProfile(
            new VulkanEngine.ProfileRun(VulkanProfile.Precise, s_noFloat64Device, null, false),
            s_withoutFloat64);

        Assert.Equal("vulkan_test_failed", check.Reason?.Code);
    }

    /// <summary>
    /// A reference run on a device with FP64 whose <c>rate</c> ran on the device is available
    /// </summary>
    [Fact]
    public void ReferenceOnTheDeviceIsAvailable()
    {
        Dictionary<string, string> values = new Dictionary<string, string>
        {
            ["result.status"] = "ok",
            ["device.gpu.name"] = s_withFloat64.Name,
            ["profile.effective"] = "reference",
            ["effect.1.name"] = "rate",
            ["effect.1.backend"] = "vulkan",
        };

        VulkanProfileCheck check = VulkanEngine.CheckProfile(
            new VulkanEngine.ProfileRun(VulkanProfile.Reference, values, null, false),
            s_withFloat64);

        Assert.True(check.Available);
        Assert.Null(check.Reason);
    }

    #endregion
}
