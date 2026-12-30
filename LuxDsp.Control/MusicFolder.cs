// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// A music library of a music server that has more, among which the user chooses the ones to show
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Name">The name</param>
public sealed record MusicFolder(string Id, string Name)
{
    #region Public methods

    /// <summary>
    /// Why libraries are not a choice among those of a music server
    /// </summary>
    /// <param name="folders">The libraries</param>
    /// <returns>The problem; <see langword="null"/> without one</returns>
    public static string? Problem(IReadOnlyList<MusicFolder> folders) =>
        folders.Any(folder => string.IsNullOrEmpty(folder.Id))
        || folders.DistinctBy(folder => folder.Id).Count() < folders.Count
            ? "source.libraries must have different ids"
            : null;

    /// <summary>
    /// The chosen libraries the server still has, for the lists it refuses of one it no longer has. Without any of them
    /// they are all the chosen ones, and the server goes on refusing: no restriction would show the libraries not chosen.
    /// </summary>
    /// <param name="chosen">The ids of the chosen libraries</param>
    /// <param name="present">The libraries of the server</param>
    /// <returns>The ids of the libraries, in the order of the server</returns>
    public static IReadOnlyList<string> Left(IReadOnlyList<string> chosen, IReadOnlyList<MusicFolder> present)
    {
        string[] left = [.. present.Select(folder => folder.Id).Where(chosen.Contains)];
        return left.Length > 0 ? left : chosen;
    }

    #endregion
}
