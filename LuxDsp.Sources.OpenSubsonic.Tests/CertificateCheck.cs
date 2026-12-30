// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace LuxDsp.Sources.Tests;

/// <summary>
/// The check that a music server with a certificate this machine does not recognise is asked only once the user
/// accepted that certificate
/// </summary>
internal static class CertificateCheck
{
    #region Public methods

    /// <summary>
    /// Asks a server with a self-signed certificate, with none accepted, with another one and with its own
    /// </summary>
    /// <param name="kind">The kind of the source, which begins the code of the refusal</param>
    /// <param name="answer">The answer of the server to every request</param>
    /// <param name="ask">Asks the server at an address, with the fingerprint of the accepted certificate</param>
    public static async Task RunAsync(string kind, string answer, Func<Uri, string?, Task> ask)
    {
        using X509Certificate2 certificate = CreateCertificate();
        await using LoopbackServer web = await LoopbackServer.StartAsync(
            context => context.Response.WriteAsync(answer), certificate);

        foreach (string? accepted in new string?[] { null, new string('A', 64) })
        {
            ControlException error = await Assert.ThrowsAsync<ControlException>(() => ask(web.Address, accepted));
            Assert.Equal($"{kind}_certificate_refused", error.Message);
            CertificateRefusedException refused = Assert.IsType<CertificateRefusedException>(error.GetBaseException());
            Assert.Equal(CertificateFingerprint.Of(certificate), refused.Fingerprint);
        }

        await ask(web.Address, CertificateFingerprint.Of(certificate));
    }

    /// <summary>
    /// A self-signed certificate, which this machine does not recognise
    /// </summary>
    /// <returns>The certificate</returns>
    public static X509Certificate2 CreateCertificate()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new CertificateRequest(
            "CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
    }

    #endregion
}
