// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The runtime settings the playback actors run with; a new revision restarts every actor
/// </summary>
/// <param name="Revision">Grows with every change of the settings</param>
/// <param name="MaxPipelines">Streams that may play at once, across players</param>
/// <param name="Engine">How SoX runs the playback chains</param>
public sealed record PlaybackSettings(long Revision, ulong MaxPipelines, EngineSettings Engine);
