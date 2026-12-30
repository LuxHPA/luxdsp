// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The settings of a music server whose players LuxDSP keeps the queues of
/// </summary>
/// <param name="MusicFolders">The music libraries of the server to show; none for all of them</param>
public abstract record MusicServerSettings(IReadOnlyList<MusicFolder> MusicFolders) : SourceSettings
{
    #region Public methods

    /// <inheritdoc/>
    public virtual bool Equals(MusicServerSettings? other) =>
        base.Equals(other) && this.MusicFolders.SequenceEqual(other!.MusicFolders);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), this.MusicFolders.Count);

    #endregion
}
