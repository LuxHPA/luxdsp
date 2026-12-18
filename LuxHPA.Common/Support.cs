// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using System.Text;

namespace LuxHPA.Common;

/// <summary>
/// Utilities shared by every project: the digests the stores and the caches key by
/// </summary>
public static class Support
{
    #region Public methods

    /// <summary>
    /// Lowercase hexadecimal SHA-256 of <paramref name="input"/>
    /// </summary>
    /// <param name="input">The bytes to hash</param>
    /// <returns>The 64 lowercase hexadecimal digits of the digest</returns>
    public static string Sha256Hex(ReadOnlySpan<byte> input) => Convert.ToHexStringLower(SHA256.HashData(input));

    /// <summary>
    /// Lowercase hexadecimal SHA-256 of the UTF-8 bytes of <paramref name="text"/>
    /// </summary>
    /// <param name="text">The text to hash</param>
    /// <returns>The 64 lowercase hexadecimal digits of the digest</returns>
    public static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Lowercase hexadecimal SHA-256 of what remains of <paramref name="stream"/>
    /// </summary>
    /// <param name="stream">The stream to hash, read to its end</param>
    /// <param name="cancellation">Stops the reading</param>
    /// <returns>The 64 lowercase hexadecimal digits of the digest</returns>
    public static async Task<string> Sha256HexAsync(Stream stream, CancellationToken cancellation) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellation));

    #endregion
}
