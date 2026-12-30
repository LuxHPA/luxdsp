// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The output of a player and whether the level of the music server was set on it: a level holds only for the output it
/// was set on, and on any other the volume starts from 0. Kept in memory from one session of the player to the next, and
/// changed by the loop of its session only.
/// </summary>
internal sealed class OutputLevel
{
    #region Public methods

    /// <summary>
    /// Moves to the output the player declares; on a new one no level was set yet
    /// </summary>
    /// <param name="output">The output</param>
    public void Follow(DeviceRef output)
    {
        if (output == this.Output)
            return;

        this.Output = output;
        this.Held = false;
        this.Applied = false;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The output; <see langword="null"/> before the first, and for an application that owns its volume
    /// </summary>
    public DeviceRef? Output { get; private set; }

    /// <summary>
    /// The level of the music server was set on the output: it took the volume 0 of a new output, or a level set since
    /// </summary>
    public bool Held { get; set; }

    /// <summary>
    /// The player applied a volume of LuxDSP on the output
    /// </summary>
    public bool Applied { private get; set; }

    /// <summary>
    /// The player applied no volume of LuxDSP on the output yet: a level it reports is the one its device was left at
    /// </summary>
    public bool Untouched => this.Output is not null && !this.Applied;

    #endregion
}
