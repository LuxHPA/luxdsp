// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Api;
using LuxDsp.Sources;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// The stream transports between the server and the API models
/// </summary>
public static class TransportModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="transport"/> to its API model
    /// </summary>
    /// <param name="transport">The value to map</param>
    /// <returns>The API model</returns>
    public static M.TransportSettings ToModel(this TransportSettings transport) => transport switch
    {
        SlimProtoSettings slimProto => new M.TransportSettings.SlimProto(slimProto.Port),
        RaatSettings => new M.TransportSettings.Raat(),
        _ => throw new InvalidOperationException($"transport {transport.Kind} has no model"),
    };

    /// <summary>
    /// Maps the API model <paramref name="transport"/> to its value
    /// </summary>
    /// <param name="transport">The value to map</param>
    /// <returns>The engine value</returns>
    /// <exception cref="ApiError">The transport is not one of the server</exception>
    public static TransportSettings ToDomain(this M.TransportSettings transport) => transport switch
    {
        M.TransportSettings.SlimProto slimProto => new SlimProtoSettings(slimProto.Port),
        M.TransportSettings.Raat => new RaatSettings(),
        _ => throw ApiError.BadField("source.transport"),
    };

    #endregion
}
