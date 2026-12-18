// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace LuxDsp.Server.Security;

/// <summary>
/// The secret the circuits of the pages send with their own requests to the API and the live hub of this server,
/// generated at every start. A request that carries it takes the origin the circuit was opened with, whatever its
/// address, and only the session it forwards is checked
/// </summary>
public sealed class CircuitSecret
{
    #region Constants

    /// <summary>
    /// The header with the secret
    /// </summary>
    public const string SecretHeader = "X-LuxDsp-Circuit";

    /// <summary>
    /// The header with the origin of the circuit, <c>direct</c> or <c>proxy</c>, which counts only with the secret
    /// </summary>
    public const string OriginHeader = "X-LuxDsp-Origin";

    #endregion

    #region Fields

    /// <summary>
    /// The secret as its UTF-8 bytes, for the comparison
    /// </summary>
    private readonly byte[] _bytes;

    #endregion

    #region Constructor

    /// <summary>
    /// Generates the secret of this run
    /// </summary>
    public CircuitSecret()
    {
        this.Value = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        this._bytes = Encoding.UTF8.GetBytes(this.Value);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Whether <paramref name="supplied"/> is the secret, compared in constant time
    /// </summary>
    /// <param name="supplied">The value of the header</param>
    /// <returns>Whether it is the secret</returns>
    public bool Matches(string supplied) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), this._bytes);

    #endregion

    #region Properties

    /// <summary>
    /// The secret
    /// </summary>
    public string Value { get; }

    #endregion
}
