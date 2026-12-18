// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The impulses of the FIR library between the engine and the API models
/// </summary>
public static class FirModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="impulse"/> to its API model
    /// </summary>
    /// <param name="impulse">The value to map</param>
    /// <returns>The API model</returns>
    public static M.FirImpulse ToModel(this FirImpulse impulse) =>
        new M.FirImpulse(
            impulse.Id,
            impulse.Name,
            impulse.Channels,
            [.. impulse.ChannelMap.Select(ToModel)],
            impulse.CreatedAt.ToSqliteText(),
            [.. impulse.Variants.Select(variant => new M.FirVariant(
                variant.SampleRateHz,
                variant.Taps,
                variant.Sha256,
                variant.Origin switch
                {
                    VariantOrigin.Uploaded uploaded => new M.FirVariantOrigin.Uploaded(uploaded.Filename),
                    VariantOrigin.Generated generated => new M.FirVariantOrigin.Generated(generated.FromSampleRateHz),
                    _ => throw new InvalidOperationException("unknown variant origin"),
                },
                variant.PeakOffsetSamples,
                variant.PeakOffsetSeconds,
                variant.CreatedAt.ToSqliteText()))]);

    /// <summary>
    /// Maps <paramref name="role"/> to its API model
    /// </summary>
    /// <param name="role">The value to map</param>
    /// <returns>The API model</returns>
    public static M.FirChannelRole ToModel(this ChannelRole role) => role switch
    {
        ChannelRole.Route route => new M.FirChannelRole.Route(route.InputChannel, route.OutputChannel),
        _ => new M.FirChannelRole.EveryChannel(),
    };

    /// <summary>
    /// Maps the API model <paramref name="role"/> to its engine value
    /// </summary>
    /// <param name="role">The value to map</param>
    /// <returns>The engine value</returns>
    public static ChannelRole ToDomain(this M.FirChannelRole role) => role switch
    {
        M.FirChannelRole.Route route => new ChannelRole.Route(route.InputChannel, route.OutputChannel),
        _ => new ChannelRole.EveryChannel(),
    };

    /// <summary>
    /// Maps <paramref name="response"/> to its API model
    /// </summary>
    /// <param name="response">The value to map</param>
    /// <returns>The API model</returns>
    public static M.VariantResponse ToModel(this VariantResponse response) =>
        new M.VariantResponse(
            response.SampleRateHz,
            response.FrequencyHz,
            [.. response.Transfers.Select(transfer => new M.ChannelTransfer(
                transfer.FileChannel,
                transfer.Role.ToModel(),
                transfer.MagnitudeDb,
                transfer.PhaseRad))]);

    #endregion
}
