// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms.Cometd;

/// <summary>
/// The subscription of <see cref="LmsCometdClient"/> to the status of a connected player
/// </summary>
/// <param name="PlayerId">The player</param>
/// <param name="Tags">
/// The tags of the fields of the current track of a followed player; <see langword="null"/> for a player that is not
/// followed, whose status comes without tracks
/// </param>
internal sealed record StatusSubscription(string PlayerId, string? Tags);
