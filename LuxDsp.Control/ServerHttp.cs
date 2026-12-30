// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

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
    /// <param name="acceptsUnrecognizedCertificate">
    /// Whether to accept a certificate that this machine does not recognise, as a self-signed one
    /// </param>
    /// <returns>The client</returns>
    public static HttpClient Create(bool acceptsUnrecognizedCertificate)
    {
        SocketsHttpHandler handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
        };
        if (acceptsUnrecognizedCertificate)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return new HttpClient(handler) { Timeout = s_requestTimeout };
    }

    /// <summary>
    /// Creates the client of files on servers of others, as the internet stations
    /// </summary>
    /// <returns>The client</returns>
    public static HttpClient CreatePublic() => new HttpClient { Timeout = s_requestTimeout };

    #endregion
}
