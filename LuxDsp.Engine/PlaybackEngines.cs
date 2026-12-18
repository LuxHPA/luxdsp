// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;

namespace LuxDsp.Engine;

/// <summary>
/// An executable with the global options every run of it takes
/// </summary>
/// <param name="Path">The executable</param>
/// <param name="Options">The global options, before the arguments of each run</param>
internal sealed record Invocation(string Path, List<string> Options)
{
    #region Public methods

    /// <summary>
    /// The command line of a run with <paramref name="args"/>, exactly as the process starts: the executable, the
    /// global options, then the arguments
    /// </summary>
    /// <param name="args">The arguments after the global options</param>
    /// <returns>The command line</returns>
    public List<string> Command(IReadOnlyList<string> args) => [this.Path, .. this.Options, .. args];

    #endregion
}

/// <summary>
/// The engines a player plays with, and the settings they run with
/// </summary>
/// <param name="Sox">The verified sox_ng2 executable</param>
/// <param name="Vulkan">What the startup probe of its Vulkan device found</param>
/// <param name="Settings">The engine settings in force</param>
internal sealed record PlaybackEngines(SoxEngine Sox, VulkanEngine Vulkan, EngineSettings Settings)
{
    #region Public methods

    /// <summary>
    /// An optional effect sox_ng2 lacks. A Vulkan profile the probe did not verify fails the chains with its own
    /// reason instead, and so does a CPU reference computation the verification did not run.
    /// </summary>
    /// <param name="effect">The name of the effect</param>
    /// <returns>Whether sox_ng2 lacks it</returns>
    public bool Lacks(string effect) =>
        this.Settings.Backend switch
        {
            VulkanBackend vulkan => this.Vulkan.Profiles.First(check => check.Profile == vulkan.Profile).Available,
            CpuReferenceBackend => this.Sox.CpuReferenceProblem is null,
            _ => true,
        }
        && this.Sox.Lacks(effect);

    /// <summary>
    /// Where the chains run, as the conversion sees it
    /// </summary>
    /// <returns>The backend of the chains</returns>
    public ChainBackend ChainBackend() => Conversion.ChainBackend.For(this.Settings.Backend, this.Vulkan);

    /// <summary>
    /// The run of sox_ng2 that decodes the sources, on the CPU in double
    /// </summary>
    /// <returns>The sox_ng2 executable with the global options of the settings</returns>
    public Invocation Decoder() => new Invocation(this.Sox.Path, this.Settings.Options());

    /// <summary>
    /// The run of sox_ng2 for the chains: on the CPU, in double or in double-double, or on the Vulkan device of the
    /// selected profile. The verification must have run the selected computation.
    /// </summary>
    /// <returns>The sox_ng2 executable with the option of the selected computation, if any, before the global options of the settings</returns>
    /// <exception cref="InvalidOperationException">The selected computation is unavailable</exception>
    public Invocation Chain()
    {
        switch (this.Settings.Backend)
        {
            case VulkanBackend vulkan:
                this.Vulkan.EnsureAvailable(vulkan.Profile);
                return new Invocation(this.Sox.Path, [VulkanEngine.Option(vulkan.Profile), .. this.Settings.Options()]);
            case CpuReferenceBackend:
                this.Sox.EnsureCpuReference();
                return new Invocation(this.Sox.Path, [SoxEngine.CpuReferenceOption, .. this.Settings.Options()]);
            default:
                return this.Decoder();
        }
    }

    #endregion
}
