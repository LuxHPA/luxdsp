// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The output configuration LuxDSP saved for a player it configures, with the name its device had when it was saved,
/// which names the device while the player does not find it
/// </summary>
/// <param name="Config">The configuration the player receives</param>
/// <param name="DeviceName">The name of the device at saving time; <see langword="null"/> for the default device of the system</param>
public sealed record SavedOutput(OutputConfig Config, string? DeviceName);
