// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Live;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The state of the control plane the live clients receive
/// </summary>
public static class LiveSnapshots
{
    #region Public methods

    /// <summary>
    /// The connected players, the players refused for their protocol version, the runtime settings, the profile revision
    /// and the state of the control of the music server, read now
    /// </summary>
    /// <param name="players">The registry of the players</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The source of the server</param>
    /// <param name="apis">The sources, which map the settings of their kind</param>
    /// <param name="vulkan">The probe of the Vulkan engine</param>
    /// <param name="waveforms">The envelopes of the tracks the players play</param>
    /// <returns>The state of the control plane</returns>
    public static M.ControlSnapshot Create(
        PlayerRegistry players, SettingsStore settings, SourceHost sources, SourceApis apis, VulkanEngine vulkan, WaveformFeed waveforms)
    {
        RuntimeSettings current = settings.Current;
        return new M.ControlSnapshot(
            [.. players.Snapshot(current.Engine.Backend, vulkan).Select(player => player.ToModel(waveforms.Of(player.Id)))],
            [.. players.Rejected().Select(PlayerModels.ToModel)],
            current.ToModel(apis),
            players.ProfilesRevision,
            EnumModels.Map<LuxDsp.Control.ControlState, M.ControlState>(sources.State));
    }

    #endregion
}
