// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Security;

namespace LuxDsp.Control;

/// <summary>
/// The HTTP clients of the controls of the music servers
/// </summary>
public static class ServerHttp
{
    #region Static fields

    /// <summary>
    /// The longest wait for an answer, up to its head where the body is read as it arrives
    /// </summary>
    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(15);

    #endregion

    #region Public methods

    /// <summary>
    /// Creates the client of a music server whose requests carry the credentials: it keeps no cookies and follows no
    /// redirect, which would take the credentials to another address
    /// </summary>
    /// <param name="acceptedCertificate">
    /// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise
    /// it; <see langword="null"/> for none
    /// </param>
    /// <returns>
    /// The client; a certificate it does not accept fails the request with a <see cref="CertificateRefusedException"/>
    /// inside
    /// </returns>
    public static HttpClient Create(string? acceptedCertificate)
    {
        SocketsHttpHandler handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (errors == SslPolicyErrors.None)
                return true;
            if (certificate is null)
                return false;

            string fingerprint = CertificateFingerprint.Of(certificate);
            return fingerprint == acceptedCertificate
                ? true
                : throw new CertificateRefusedException(fingerprint, errors);
        };
        return new HttpClient(handler) { Timeout = s_requestTimeout };
    }

    /// <summary>
    /// Creates the client of files on servers of others, as the internet stations
    /// </summary>
    /// <returns>The client</returns>
    public static HttpClient CreatePublic() => new HttpClient { Timeout = s_requestTimeout };

    /// <summary>
    /// Whether an address is one HTTP requests go to
    /// </summary>
    /// <param name="address">The address</param>
    /// <returns>Whether it is an absolute <c>http</c> or <c>https</c> address</returns>
    public static bool IsHttp(Uri address) =>
        address.IsAbsoluteUri && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps);

    #endregion
}
