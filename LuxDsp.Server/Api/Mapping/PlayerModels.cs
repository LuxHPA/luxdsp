// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.SignalPath;
using LuxHPA.Protocol.Messages;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The players as the API models show them
/// </summary>
public static class PlayerModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="player"/> to its API model
    /// </summary>
    /// <param name="player">The value to map</param>
    /// <param name="waveform">The envelope of the track it plays, when it is measured</param>
    /// <returns>The API model</returns>
    public static M.PlayerStatus ToModel(this PlayerPresence player, M.Waveform? waveform) =>
        new M.PlayerStatus(
            player.Id,
            player.Name,
            player.Info.Platform.HostName,
            player.State.ToModel(),
            player.Reason?.ToModel(),
            player.Profile,
            new M.ConversionPresence(player.Conversion.BitPerfect, player.Conversion.Issues.ToModels()),
            player.Info.ToModel(),
            new M.PlayerAddresses(player.Addresses.Control, player.Addresses.Audio),
            player.Capabilities?.ToModel(),
            player.DsdCause is DsdCause cause ? EnumModels.Map<DsdCause, M.DsdCause>(cause) : null,
            player.Output?.ToModel(),
            player.Playback is PlaybackPresence playback
                ? new M.PlaybackPresence(
                    EnumModels.Map<PlaybackState, M.PlaybackState>(playback.State),
                    playback.Position.Value,
                    EnumModels.Map<PositionQuality, M.PositionQuality>(playback.PositionQuality),
                    playback.OutputFormat?.ToModel(),
                    playback.BufferedUnits.Value,
                    playback.BufferCapacityUnits is WireU64 capacity ? capacity.Value : null,
                    playback.Underruns,
                    playback.ErrorCode is TrackFailure code ? EnumModels.Map<TrackFailure, M.PlaybackErrorCode>(code) : null,
                    playback.Issues.ToModels(),
                    waveform)
                : null,
            new M.SourcePresence(player.Source.Connected, player.Source.Error, player.Source.VolumeError),
            player.ProfileRevision is ProfileRevisionPresence revision ? new M.ProfileRevisionPresence(revision.Desired, revision.Applied) : null,
            player.SignalPath?.ToModel(),
            player.CapacityWait,
            player.PlayerJiffies,
            player.Suspended);

    /// <summary>
    /// Maps <paramref name="path"/> to its API model
    /// </summary>
    /// <param name="path">The value to map</param>
    /// <returns>The API model</returns>
    public static M.SignalPathPresence ToModel(this SignalPathPresence path) =>
        new M.SignalPathPresence(
            [.. path.Steps.Select(step => new M.SignalStep(
                EnumModels.Map<StepKind, M.StepKind>(step.Kind),
                step.Params,
                step.Effects,
                step.Args,
                step.Command,
                step.Output switch
                {
                    StepFormat.Pcm pcm => new M.StepFormat.Pcm(
                        pcm.SampleRateHz,
                        EnumModels.Map<PcmSampleType, M.PcmSampleType>(pcm.SampleType),
                        pcm.Bits,
                        pcm.Channels),
                    StepFormat.Dsd dsd => new M.StepFormat.Dsd(dsd.BitRateHz, dsd.Channels),
                    StepFormat.Opus opus => new M.StepFormat.Opus(opus.SampleRateHz, opus.Channels, opus.BitrateKbps),
                    _ => throw new InvalidOperationException("unknown step format"),
                }))],
            path.Latency is LatencyPresence latency ? new M.LatencyPresence(latency.Samples, latency.RateHz, latency.Milliseconds) : null,
            path.CompiledHash,
            new M.StepRange(path.Chain.Start, path.Chain.End),
            path.Engine.ToModel(),
            path.BitPerfect,
            path.Live is SignalLive live
                ? new M.SignalLive(
                    new M.BufferView(live.Front.HeldMs, live.Front.CapacityMs),
                    live.OutputQueueMs,
                    live.Chain is ChainLive chain ? new M.ChainLive(chain.Running, chain.Speed, chain.Clipped, chain.ClipStep) : null,
                    [.. live.Clips.Select(clip => new M.StepClip(clip.Step, clip.Samples))])
                : null);

    /// <summary>
    /// Maps <paramref name="player"/> to its API model
    /// </summary>
    /// <param name="player">The value to map</param>
    /// <returns>The API model</returns>
    public static M.RegisteredPlayer ToModel(this RegisteredPlayer player) => 
        new M.RegisteredPlayer(player.Id, player.Name, player.Profile, player.State.ToModel(), player.SelfConfigured);

    /// <summary>
    /// Maps <paramref name="player"/> to its API model
    /// </summary>
    /// <param name="player">The value to map</param>
    /// <returns>The API model</returns>
    public static M.RejectedPlayer ToModel(this RejectedPlayer player) => new M.RejectedPlayer(
        player.Id,
        player.Name,
        player.Version,
        player.PlayerProtocolVersion,
        player.ServerProtocolVersion,
        EnumModels.Map<ProtocolUpdate, M.ProtocolUpdate>(player.Update),
        player.Reason);

    #endregion
}
