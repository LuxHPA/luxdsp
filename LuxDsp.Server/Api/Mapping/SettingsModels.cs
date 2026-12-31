// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The runtime settings and the engine options between the server and the API models
/// </summary>
public static class SettingsModels
{
    #region Public methods

    /// <summary>
    /// The settings as the API shows them: the secrets of the source stay in the server
    /// </summary>
    /// <param name="settings">The value to map</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <returns>The API model</returns>
    public static M.RuntimeSettings ToModel(this RuntimeSettings settings, SourceApis sources) =>
        new M.RuntimeSettings(
            settings.Revision,
            sources.ToModel(settings.Source),
            settings.MaxPipelines,
            settings.Engine.ToModel())
        {
            Proposed = settings.Proposed is ProposedSource proposed
                ? new M.ProposedSource(proposed.Kind, proposed.Address.OriginalString)
                : null,
        };

    /// <summary>
    /// Maps <paramref name="engine"/> to its API model
    /// </summary>
    /// <param name="engine">The value to map</param>
    /// <returns>The API model</returns>
    public static M.EngineSettings ToModel(this EngineSettings engine) => new M.EngineSettings()
    {
        MultiThreaded = engine.MultiThreaded,
        BufferSamples = engine.BufferSamples,
        Backend = engine.Backend.ToModel(),
    };

    /// <summary>
    /// Maps the API model <paramref name="engine"/> to its engine value
    /// </summary>
    /// <param name="engine">The value to map</param>
    /// <returns>The engine value</returns>
    public static EngineSettings ToDomain(this M.EngineSettings engine) => new EngineSettings()
    {
        MultiThreaded = engine.MultiThreaded,
        BufferSamples = engine.BufferSamples,
        Backend = engine.Backend.ToDomain(),
    };

    /// <summary>
    /// Maps <paramref name="backend"/> to its API model
    /// </summary>
    /// <param name="backend">The value to map</param>
    /// <returns>The API model</returns>
    public static M.EngineBackend ToModel(this Backend backend) => backend switch
    {
        VulkanBackend vulkan => new M.EngineBackend.Vulkan(EnumModels.Map<VulkanProfile, M.VulkanProfile>(vulkan.Profile)),
        CpuReferenceBackend => new M.EngineBackend.CpuReference(),
        CpuBackend => new M.EngineBackend.Cpu(),
        _ => throw new InvalidOperationException("unknown engine backend"),
    };

    /// <summary>
    /// Maps the API model <paramref name="backend"/> to its engine value
    /// </summary>
    /// <param name="backend">The value to map</param>
    /// <returns>The engine value</returns>
    public static Backend ToDomain(this M.EngineBackend backend) => backend switch
    {
        M.EngineBackend.Vulkan vulkan => new VulkanBackend(EnumModels.Map<M.VulkanProfile, VulkanProfile>(vulkan.Profile)),
        M.EngineBackend.CpuReference => new CpuReferenceBackend(),
        M.EngineBackend.Cpu => new CpuBackend(),
        _ => throw new InvalidOperationException("unknown engine backend"),
    };

    #endregion
}
