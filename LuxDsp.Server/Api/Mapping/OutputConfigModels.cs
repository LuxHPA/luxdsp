// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Players;
using LuxHPA.Protocol.Messages;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The output configuration of a player and its states between the engine and the API models
/// </summary>
public static class OutputConfigModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="view"/> to its API model
    /// </summary>
    /// <param name="view">The value to map</param>
    /// <returns>The API model</returns>
    public static M.OutputConfigView ToModel(this OutputView view) =>
        new M.OutputConfigView(
            view.PlayerId,
            view.State.ToModel(),
            view.Reason?.ToModel(),
            view.Name,
            view.Config?.ToModel(),
            view.DeviceName,
            view.Connected,
            view.Devices is IReadOnlyList<ListedDevice> devices
                ? [.. devices.Select(device => new M.ListedDevice(
                    device.Backend.ToModel(),
                    device.Id,
                    device.Name,
                    device.Description,
                    [.. device.Mixers.Select(ToModel)]))]
                : null,
            view.Choices is OutputChoices choices
                ? new M.OutputConfigChoices(
                    [.. choices.Devices.Select(ToModel)],
                    [.. choices.Volumes.Select(volume => EnumModels.Map<VolumeControl, M.VolumeControl>(volume))],
                    [.. choices.Mixers.Select(ToModel)],
                    [.. choices.Dsd.Select(dsd => EnumModels.Map<DsdChoice, M.DsdChoice>(dsd))],
                    choices.Exclusive,
                    choices.RatesHz,
                    [.. choices.Advanced.Select(field => EnumModels.Map<OutputField, M.OutputConfigField>(field))])
                : null,
            [.. view.Issues.Select(issue => new M.OutputConfigIssue(
                EnumModels.Map<OutputIssueCode, M.OutputConfigIssueCode>(issue.Code),
                EnumModels.Map<OutputField, M.OutputConfigField>(issue.Field)))]);

    /// <summary>
    /// Maps <paramref name="state"/> to its API model
    /// </summary>
    /// <param name="state">The value to map</param>
    /// <returns>The API model</returns>
    public static M.PlayerState ToModel(this PlayerState state) => EnumModels.Map<PlayerState, M.PlayerState>(state);

    /// <summary>
    /// Maps <paramref name="reason"/> to its API model
    /// </summary>
    /// <param name="reason">The value to map</param>
    /// <returns>The API model</returns>
    public static M.StateReason ToModel(this StateReason reason) =>
        new M.StateReason(
            EnumModels.Map<StateReasonKind, M.StateReasonKind>(reason.Kind),
            reason.Code is ConfigError code ? EnumModels.Map<ConfigError, M.ConfigError>(code) : null,
            reason.Message);

    /// <summary>
    /// Maps <paramref name="config"/> to its API model
    /// </summary>
    /// <param name="config">The value to map</param>
    /// <returns>The API model</returns>
    public static M.OutputConfig ToModel(this OutputConfig config) =>
        new M.OutputConfig(
            config.Device.ToModel(),
            EnumModels.Map<VolumeControl, M.VolumeControl>(config.Volume),
            config.Mixer?.ToModel(),
            config.Dsd is DsdChoice dsd ? EnumModels.Map<DsdChoice, M.DsdChoice>(dsd) : null,
            config.Access.ToModel(),
            config.MaxRateHz,
            config.RatesHz is ValueList<uint> rates ? [.. rates] : null,
            config.OutputBufferKib,
            config.DeviceBuffer is BufferRequest buffer
                ? buffer.Unit == BufferRequestUnit.Milliseconds ? new M.BufferRequest(Milliseconds: buffer.Value) : new M.BufferRequest(Frames: buffer.Value)
                : null,
            config.DevicePeriod is PeriodRequest period
                ? period.Unit == PeriodRequestUnit.Count ? new M.PeriodRequest(Count: period.Value) : new M.PeriodRequest(Frames: period.Value)
                : null,
            config.PcmSample?.ToModel(),
            config.Io is OutputIo io ? EnumModels.Map<OutputIo, M.OutputIo>(io) : null,
            config.AlsaDoubleOpen,
            config.AlsaPcmBridge,
            config.RealtimePriority,
            config.RateChangeDelayMs,
            config.DsdSwitchDelayMs,
            config.IdleCloseSeconds);

    /// <summary>
    /// Maps the API model <paramref name="config"/> to its protocol value
    /// </summary>
    /// <param name="config">The value to map</param>
    /// <returns>The protocol value</returns>
    /// <exception cref="ApiError">An external backend without provider, a buffer or a period with both units or none</exception>
    public static OutputConfig ToDomain(this M.OutputConfig config)
    {
        BufferRequest? buffer = config.DeviceBuffer switch
        {
            null => null,
            { Milliseconds: uint milliseconds, Frames: null } => new BufferRequest(BufferRequestUnit.Milliseconds, milliseconds),
            { Milliseconds: null, Frames: uint frames } => new BufferRequest(BufferRequestUnit.Frames, frames),
            _ => throw ApiError.BadField("device_buffer"),
        };
        PeriodRequest? period = config.DevicePeriod switch
        {
            null => null,
            { Count: uint count, Frames: null } => new PeriodRequest(PeriodRequestUnit.Count, count),
            { Count: null, Frames: uint frames } => new PeriodRequest(PeriodRequestUnit.Frames, frames),
            _ => throw ApiError.BadField("device_period"),
        };
        return new OutputConfig
        {
            Device = new DeviceRef
            {
                Backend = config.Device.Backend switch
                {
                    { Kind: M.OutputBackendKind.Alsa } => OutputBackend.Alsa,
                    { Kind: M.OutputBackendKind.Oss } => OutputBackend.Oss,
                    { Kind: M.OutputBackendKind.CoreAudio } => OutputBackend.CoreAudio,
                    { Kind: M.OutputBackendKind.Wasapi } => OutputBackend.Wasapi,
                    { Kind: M.OutputBackendKind.Asio } => OutputBackend.Asio,
                    { Kind: M.OutputBackendKind.Stdout } => OutputBackend.Stdout,
                    { Provider: string provider } => OutputBackend.External(provider),
                    _ => throw ApiError.BadField("device"),
                },
                Id = config.Device.Id,
            },
            Volume = EnumModels.Map<M.VolumeControl, VolumeControl>(config.Volume),
            Mixer = config.Mixer is M.MixerChoice mixer ? new MixerChoice { Name = mixer.Name, Index = mixer.Index, Id = mixer.Id } : null,
            Dsd = config.Dsd is M.DsdChoice dsd ? EnumModels.Map<M.DsdChoice, DsdChoice>(dsd) : null,
            Access = EnumModels.Map<M.DeviceAccess, DeviceAccess>(config.Access),
            MaxRateHz = config.MaxRateHz,
            RatesHz = config.RatesHz is IReadOnlyList<uint> rates ? ValueList.Create<uint>([.. rates]) : null,
            OutputBufferKib = config.OutputBufferKib,
            DeviceBuffer = buffer,
            DevicePeriod = period,
            PcmSample = config.PcmSample is M.DeviceSample sample ? EnumModels.Map<M.DeviceSample, DeviceSample>(sample) : null,
            Io = config.Io is M.OutputIo io ? EnumModels.Map<M.OutputIo, OutputIo>(io) : null,
            AlsaDoubleOpen = config.AlsaDoubleOpen,
            AlsaPcmBridge = config.AlsaPcmBridge,
            RealtimePriority = config.RealtimePriority,
            RateChangeDelayMs = config.RateChangeDelayMs,
            DsdSwitchDelayMs = config.DsdSwitchDelayMs,
            IdleCloseSeconds = config.IdleCloseSeconds,
        };
    }

    /// <summary>
    /// Maps <paramref name="backend"/> to its API model
    /// </summary>
    /// <param name="backend">The value to map</param>
    /// <returns>The API model</returns>
    public static M.OutputBackend ToModel(this OutputBackend backend) =>
        new M.OutputBackend(EnumModels.Map<OutputBackendKind, M.OutputBackendKind>(backend.Kind), backend.Provider);

    #endregion

    #region Private methods

    /// <summary>
    /// Maps <paramref name="device"/> to its API model
    /// </summary>
    /// <param name="device">The value to map</param>
    /// <returns>The API model</returns>
    private static M.DeviceRef ToModel(this DeviceRef device) => new M.DeviceRef(device.Backend.ToModel(), device.Id);

    /// <summary>
    /// Maps <paramref name="mixer"/> to its API model
    /// </summary>
    /// <param name="mixer">The value to map</param>
    /// <returns>The API model</returns>
    private static M.MixerChoice ToModel(this MixerChoice mixer) => new M.MixerChoice(mixer.Name, mixer.Index, mixer.Id);

    #endregion
}
