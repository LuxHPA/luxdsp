// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Control;

/// <summary>
/// A source that provides the control of its music server
/// </summary>
public interface IControlSource : ISource
{
    /// <summary>
    /// The control of the music server; <see langword="null"/> when the settings of the source switch it off
    /// </summary>
    IPlayerControl? Control { get; }
}
