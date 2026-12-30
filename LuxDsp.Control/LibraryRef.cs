// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// The reference of an item of the library of a music server, <c>key:id</c>
/// </summary>
/// <param name="Key">What the item is, in the terms of the music server</param>
/// <param name="Id">The id of the item on the music server</param>
public sealed record LibraryRef(string Key, string Id)
{
    #region Public methods

    /// <summary>
    /// The id of the item, as the music server writes its ids
    /// </summary>
    /// <param name="valid">Whether the music server writes an id so</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">It is not an id: <see cref="ControlErrorKind.NotFound"/></exception>
    public string IdWhen(Predicate<string> valid) =>
        valid(this.Id) ? this.Id : throw new ControlException(ControlErrorKind.NotFound, $"unknown item {this.Term}");

    /// <summary>
    /// Reads a reference
    /// </summary>
    /// <param name="text">The text of the reference</param>
    /// <param name="keys">The keys it may have</param>
    /// <returns>The reference</returns>
    /// <exception cref="ControlException">The text is not one: <see cref="ControlErrorKind.NotFound"/></exception>
    public static LibraryRef Parse(string text, params ReadOnlySpan<string> keys)
    {
        int colon = text.IndexOf(':');
        string key = colon < 0 ? "" : text.Substring(0, colon);
        string id = text.Substring(colon + 1);
        if (colon <= 0 || !keys.Contains(key) || id.Length == 0)
            throw new ControlException(ControlErrorKind.NotFound, $"unknown item {text}");

        return new LibraryRef(key, id);
    }

    /// <summary>
    /// The text of the reference of an item
    /// </summary>
    /// <param name="key">What the item is</param>
    /// <param name="id">The id of the item, if the music server tells one</param>
    /// <returns>The text; <see langword="null"/> without an id</returns>
    public static string? TermOf(string key, string? id)
    {
        return string.IsNullOrEmpty(id) ? null : new LibraryRef(key, id).Term;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The text of the reference
    /// </summary>
    public string Term => $"{this.Key}:{this.Id}";

    #endregion
}
