// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The declarations of the players, as the protocol carries them, in the API models
/// </summary>
public static class ProtocolModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="format"/> to its API model
    /// </summary>
    /// <param name="format">The value to map</param>
    /// <returns>The API model</returns>
    public static M.AudioFormat ToModel(this AudioFormat format) => format switch
    {
        AudioFormat.Pcm pcm => new M.AudioFormat.Pcm(
            EnumModels.Map<PcmSampleType, M.PcmSampleType>(pcm.SampleType),
            pcm.ValidBits,
            pcm.SlotBits,
            EnumModels.Map<Endianness, M.Endianness>(pcm.Endianness),
            pcm.SampleRateHz,
            pcm.Channels),
        AudioFormat.Dsd dsd => new M.AudioFormat.Dsd(
            EnumModels.Map<DsdPacking, M.DsdPacking>(dsd.Packing),
            EnumModels.Map<DsdLayout, M.DsdLayout>(dsd.Layout),
            dsd.BitRateHz,
            dsd.Channels,
            EnumModels.Map<DsdBitOrder, M.DsdBitOrder>(dsd.BitOrder)),
        AudioFormat.Opus opus => new M.AudioFormat.Opus(opus.SampleRateHz, opus.Channels),
        _ => throw new InvalidOperationException("unknown audio format"),
    };

    /// <summary>
    /// Maps <paramref name="capabilities"/> to its API model
    /// </summary>
    /// <param name="capabilities">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Capabilities ToModel(this Capabilities capabilities) =>
        new M.Capabilities([.. capabilities.Formats.Select(ToModel)], capabilities.MaxAudioPayload);

    /// <summary>
    /// Maps <paramref name="output"/> to its API model
    /// </summary>
    /// <param name="output">The value to map</param>
    /// <returns>The API model</returns>
    public static M.OutputDevice ToModel(this OutputDevice output) =>
        new M.OutputDevice(
            output.Format switch
            {
                DeviceFormat.Pcm pcm => new M.DeviceFormat.Pcm(pcm.SampleRateHz, pcm.Sample.ToModel(), pcm.DeviceRateHz),
                DeviceFormat.Dsd dsd => new M.DeviceFormat.Dsd(EnumModels.Map<DsdTransport, M.DsdTransport>(dsd.Transport), dsd.BitRateHz),
                _ => throw new InvalidOperationException("unknown device format"),
            },
            output.Access?.ToModel(),
            EnumModels.Map<VolumeControl, M.VolumeControl>(output.Volume),
            output.DelayUs);

    /// <summary>
    /// Maps <paramref name="info"/> to its API model
    /// </summary>
    /// <param name="info">The value to map</param>
    /// <returns>The API model</returns>
    public static M.PlayerInfo ToModel(this PlayerInfo info) =>
        new M.PlayerInfo(
            new M.PlayerVersion(info.Version.Version),
            new M.PlayerPlatform(info.Platform.Os, info.Platform.OsVersion, info.Platform.Arch, info.Platform.HostName),
            info.Options?.ToModel(),
            info.Device?.ToModel());

    /// <summary>
    /// Maps <paramref name="options"/> to its API model
    /// </summary>
    /// <param name="options">The value to map</param>
    /// <returns>The API model</returns>
    public static M.StartOptions ToModel(this StartOptions options)
    {
        M.BufferRequest? buffer = null;
        M.PeriodRequest? period = null;

        if (options.DeviceBuffer is BufferRequest bufferRequest)
        {
            if (bufferRequest.Unit == BufferRequestUnit.Milliseconds)
            {
                buffer = new M.BufferRequest(Milliseconds: bufferRequest.Value);
            }
            else
            {
                buffer = new M.BufferRequest(Frames: bufferRequest.Value);
            }
        }
        if (options.DevicePeriod is PeriodRequest periodRequest)
        {
            if (periodRequest.Unit == PeriodRequestUnit.Count)
            {
                period = new M.PeriodRequest(Count: periodRequest.Value);
            }
            else
            {
                period = new M.PeriodRequest(Frames: periodRequest.Value);
            }
        }

        return new M.StartOptions(
            options.Dsd switch
            {
                DsdOutput.Native native => new M.DsdOutput.Native(EnumModels.Map<DsdWord, M.DsdWord>(native.Word)),
                DsdOutput.Dop dop => new M.DsdOutput.Dop(dop.Carrier?.ToModel()),
                _ => null,
            },
            options.RatesHz is ValueList<uint> rates ? [.. rates] : null,
            options.PcmSample?.ToModel(),
            options.Access.ToModel(),
            EnumModels.Map<VolumeControl, M.VolumeControl>(options.Volume),
            options.FollowsMusicServer,
            options.Mixer,
            options.OutputBufferBytes,
            buffer,
            period,
            options.Io is OutputIo io ? EnumModels.Map<OutputIo, M.OutputIo>(io) : null,
            options.RealtimePriority,
            options.RateChangeDelayMs,
            options.DsdSwitchDelayMs);
    }

    /// <summary>
    /// Maps <paramref name="device"/> to its API model
    /// </summary>
    /// <param name="device">The value to map</param>
    /// <returns>The API model</returns>
    public static M.DeviceInfo ToModel(this DeviceInfo device) =>
        new M.DeviceInfo(
            device.Backend.ToModel(),
            device.Id,
            device.Name,
            device.Capabilities is DeviceCapabilities capabilities
                ? new M.DeviceCapabilities(
                    [.. capabilities.Pcm.Select(pcm => new M.PcmSupport(
                        pcm.Sample.ToModel(),
                        pcm.Access?.ToModel(),
                        [.. pcm.RatesHz],
                        pcm.Range is RateRange range ? new M.RateRange(range.MinHz, range.MaxHz) : null))],
                    [.. capabilities.NativeDsd.Select(dsd => new M.NativeDsdSupport(
                        EnumModels.Map<DsdWord, M.DsdWord>(dsd.Word),
                        dsd.Access?.ToModel(),
                        [.. dsd.BitRatesHz]))],
                    [.. capabilities.Dop.Select(dop => new M.DopSupport(dop.Carrier.ToModel(), dop.Access?.ToModel(), [.. dop.BitRatesHz]))])
                : null,
            device.QueryError,
            device.Applied is AppliedBuffer applied
                ? new M.AppliedBuffer(applied.SampleRateHz, applied.BufferFrames, applied.PeriodFrames, applied.DelayUs)
                : null);

    /// <summary>
    /// Maps <paramref name="sample"/> to its API model
    /// </summary>
    /// <param name="sample">The value to map</param>
    /// <returns>The API model</returns>
    public static M.DeviceSample ToModel(this DeviceSample sample) => EnumModels.Map<DeviceSample, M.DeviceSample>(sample);

    /// <summary>
    /// Maps <paramref name="access"/> to its API model
    /// </summary>
    /// <param name="access">The value to map</param>
    /// <returns>The API model</returns>
    public static M.DeviceAccess ToModel(this DeviceAccess access) => EnumModels.Map<DeviceAccess, M.DeviceAccess>(access);

    #endregion
}
