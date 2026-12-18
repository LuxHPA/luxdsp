// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The reference of a level or an item of a menu of LMS, such as a favorite, a match of an online service or a folder of
/// the internet radio: the command of the menu, alone for its top, then the id of the item, as <c>favorites:2.1</c> or
/// <c>qobuz</c>
/// </summary>
/// <param name="Menu">The command of the menu, such as <c>favorites</c>, <c>qobuz</c> or <c>local</c></param>
/// <param name="ItemId">The id of the item, which the <c>item_id</c> parameter of the menu takes; none for the top</param>
internal sealed record LmsMenuRef(string Menu, string? ItemId)
{
    #region Constants

    /// <summary>
    /// The menu of the favorites
    /// </summary>
    public const string Favorites = "favorites";

    /// <summary>
    /// The menu of the search of the library and of the online services
    /// </summary>
    public const string GlobalSearch = "globalsearch";

    #endregion

    #region Public methods

    /// <summary>
    /// The reference <paramref name="text"/>, when it has the form of one of a menu: a command of letters, digits and
    /// underscores, then a colon and an id without spaces, or nothing
    /// </summary>
    /// <param name="text">The reference</param>
    /// <param name="menuRef">The reference read</param>
    /// <returns>Whether <paramref name="text"/> has the form of a reference of a menu</returns>
    public static bool TryParse(string text, out LmsMenuRef menuRef)
    {
        int colon = text.IndexOf(':');
        string menu = colon < 0 ? text : text.Substring(0, colon);
        string? itemId = colon < 0 ? null : text.Substring(colon + 1);
        menuRef = new LmsMenuRef(menu, itemId);
        return menu.Length > 0
            && menu.All(letter => char.IsAsciiLetterLower(letter) || char.IsAsciiDigit(letter) || letter == '_')
            && (itemId is null || (itemId.Length > 0 && !itemId.Any(char.IsWhiteSpace)));
    }

    #endregion

    #region Properties

    /// <summary>
    /// The reference
    /// </summary>
    public string Text => this.ItemId is null ? this.Menu : $"{this.Menu}:{this.ItemId}";

    /// <summary>
    /// The parameters that select the level: <c>item_id</c> below the top, none at the top
    /// </summary>
    public IReadOnlyList<string> Selection => this.ItemId is null ? Array.Empty<string>() : new string[] { $"item_id:{this.ItemId}" };

    #endregion
}
