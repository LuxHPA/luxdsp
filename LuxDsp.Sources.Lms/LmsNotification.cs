// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// What <see cref="LmsCometdClient"/> learns from LMS
/// </summary>
public abstract record LmsNotification;

/// <summary>
/// The status of the server, sent when a player connects, goes away, is turned on or off or renamed, when a library scan
/// starts or ends, and at least once a minute
/// </summary>
/// <param name="Status">The result of <c>serverstatus</c></param>
public sealed record LmsServerStatusChanged(LmsServerStatus Status) : LmsNotification;

/// <summary>
/// The status of the followed player, sent at each change and at least every 30 seconds
/// </summary>
/// <param name="PlayerId">The player</param>
/// <param name="Status">The result of <c>status - 1</c> with the tags of the player</param>
public sealed record LmsPlayerStatusChanged(string PlayerId, LmsPlayerStatus Status) : LmsNotification;

/// <summary>
/// The mode of a player that is not followed, sent at each change of the player
/// </summary>
/// <param name="PlayerId">The player</param>
/// <param name="Mode">Playing, paused or stopped, as <c>status - 0</c> tells</param>
public sealed record LmsPlayerModeChanged(string PlayerId, LmsPlayMode? Mode) : LmsNotification;

/// <summary>
/// The favorites changed: <c>favorites changed</c>
/// </summary>
public sealed record LmsFavoritesChanged : LmsNotification;

/// <summary>
/// The connection to the Cometd interface changed state
/// </summary>
/// <param name="State">The new state</param>
public sealed record LmsConnectionChanged(ControlState State) : LmsNotification;
