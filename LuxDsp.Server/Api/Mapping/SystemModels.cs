// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The verification of the engines as the API models show it
/// </summary>
public static class SystemModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="engine"/> to its API model
    /// </summary>
    /// <param name="engine">The value to map</param>
    /// <returns>The API model</returns>
    public static M.EngineReport ToModel(this SoxEngine engine) =>
        new M.EngineReport(engine.Ready, engine.Version, [.. engine.Problems.Select(ToModel)], engine.Effects, engine.Formats, engine.Codecs, engine.CpuReferenceProblem?.ToModel());

    /// <summary>
    /// Maps <paramref name="problem"/> to its API model, without the detail of the tool, which stays in the log
    /// </summary>
    /// <param name="problem">The value to map</param>
    /// <returns>The API model</returns>
    public static M.EngineProblem ToModel(this EngineProblem problem) => new M.EngineProblem(problem.Code, problem.Parameters);

    /// <summary>
    /// Maps <paramref name="vulkan"/> to its API model
    /// </summary>
    /// <param name="vulkan">The value to map</param>
    /// <returns>The API model</returns>
    public static M.VulkanReport ToModel(this VulkanEngine vulkan) =>
        new M.VulkanReport(
            vulkan.Problem?.ToModel(),
            vulkan.Device is VulkanDevice device ? new M.VulkanDevice(device.Name, device.ApiVersion, device.ShaderFloat64) : null,
            [.. vulkan.Profiles.Select(check => new M.VulkanProfileCheck(
                EnumModels.Map<VulkanProfile, M.VulkanProfile>(check.Profile),
                check.Available,
                check.Reason?.ToModel()))],
            vulkan.DeviceModulator);

    #endregion
}
