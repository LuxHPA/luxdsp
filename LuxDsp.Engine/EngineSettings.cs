using System.Globalization;
using System.Text.Json.Serialization;

namespace LuxDsp.Engine;

/// <summary>
/// The options of the SoX processes that play: none of them by default
/// </summary>
public sealed record EngineSettings
{
    #region Public methods

    /// <summary>
    /// The global options every playback SoX takes
    /// </summary>
    public List<string> Options()
    {
        List<string> options = new List<string>();
        if (this.MultiThreaded)
            options.Add("--multi-threaded");
        if (this.BufferSamples is uint samples)
        {
            options.Add("--buffer");
            options.Add(samples.ToString(CultureInfo.InvariantCulture));
        }
        return options;
    }

    #endregion

    #region Properties

    /// <summary>
    /// <c>--multi-threaded</c>: the effects spread their channels over threads
    /// </summary>
    public required bool MultiThreaded { get; init; }

    /// <summary>
    /// <c>--buffer</c>: samples per processing call; the SoX default when absent
    /// </summary>
    public uint? BufferSamples { get; init; }

    /// <summary>
    /// Where the chains run
    /// </summary>
    public required Backend Backend { get; init; }

    #endregion
}

/// <summary>
/// Where sox_ng2 runs the chains: on the CPU, in double or double-double, or on the Vulkan device with a device
/// profile
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(CpuBackend), "cpu")]
[JsonDerivedType(typeof(CpuReferenceBackend), "cpu_reference")]
[JsonDerivedType(typeof(VulkanBackend), "vulkan")]
public abstract record Backend;

/// <summary>
/// The CPU; members other than the kind are ignored
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
public sealed record CpuBackend : Backend;

/// <summary>
/// The CPU computing the chains in double-double, <c>--cpu-reference</c>; members other than the kind are ignored
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
public sealed record CpuReferenceBackend : Backend;

/// <summary>
/// The Vulkan device, running the chains under a profile
/// </summary>
/// <param name="Profile">The device profile the chains run with</param>
public sealed record VulkanBackend(VulkanProfile Profile) : Backend;
