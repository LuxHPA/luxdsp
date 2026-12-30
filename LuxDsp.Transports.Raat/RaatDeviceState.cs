// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker.Raat;
using System.Text.Json.Nodes;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// What the device of a player keeps from one session to the next
/// </summary>
internal sealed class RaatDeviceState
{
    #region Properties

    /// <summary>
    /// The volume the Core set, 0 until it sets one
    /// </summary>
    public RaatVolume Volume { get; set; } = new RaatVolume(0, false);

    /// <summary>
    /// The configuration of the device the Core stored
    /// </summary>
    public JsonObject? Configuration { get; set; }

    #endregion
}
