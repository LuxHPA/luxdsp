// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Text;
using System.Text;

namespace LuxDsp.Control;

/// <summary>
/// Any text of a music server as a key made of the letters, the digits, <c>-</c> and <c>_</c>, which goes in an address
/// as it is
/// </summary>
public static class TextKey
{
    #region Public methods

    /// <summary>
    /// The key of a text
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>The key</returns>
    public static string Of(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// The text of a key
    /// </summary>
    /// <param name="key">The key</param>
    /// <returns>The text; <see langword="null"/> when the key is not one</returns>
    public static string? TextOf(string key)
    {
        try
        {
            return Encoding.UTF8.GetString(Base64Url.DecodeFromChars(key));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    #endregion
}
