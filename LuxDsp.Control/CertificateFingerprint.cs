// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LuxDsp.Control;

/// <summary>
/// The SHA-256 of a certificate in upper case hexadecimal digits, by which the settings remember the one the user
/// accepted
/// </summary>
public static class CertificateFingerprint
{
    #region Public methods

    /// <summary>
    /// The fingerprint of a certificate
    /// </summary>
    /// <param name="certificate">The certificate</param>
    /// <returns>The fingerprint</returns>
    public static string Of(X509Certificate certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);

    /// <summary>
    /// Whether a text is a fingerprint, as <see cref="Of"/> writes it
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>Whether it is a fingerprint</returns>
    public static bool IsValid(string text) =>
        text.Length == 2 * SHA256.HashSizeInBytes && text.All(char.IsAsciiHexDigitUpper);

    #endregion
}

/// <summary>
/// The certificate of a music server is neither recognised by this machine nor the one the user accepted
/// </summary>
/// <param name="fingerprint">The fingerprint of the certificate, for the user to accept it</param>
/// <param name="errors">Why this machine does not recognise it</param>
public sealed class CertificateRefusedException(string fingerprint, SslPolicyErrors errors)
    : AuthenticationException($"certificate not accepted: {errors}, SHA-256 {fingerprint}")
{
    #region Properties

    /// <summary>
    /// The fingerprint of the certificate
    /// </summary>
    public string Fingerprint { get; } = fingerprint;

    #endregion
}
