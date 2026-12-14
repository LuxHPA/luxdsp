using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LuxHPA.Common;

/// <summary>
/// Utilities shared by every project: the digests the stores and the caches key by, and the JSON options with the
/// relaxed encoder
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

    /// <summary>
    /// A copy of <paramref name="options"/> with the relaxed encoder: text outside ASCII is written as it is
    /// </summary>
    /// <param name="options">The options to copy</param>
    /// <returns>The new options, not yet bound to a context</returns>
    public static JsonSerializerOptions RelaxedJsonOptions(JsonSerializerOptions options) =>
        new JsonSerializerOptions(options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    #endregion
}
