// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace LuxDsp.Sources;

/// <summary>
/// The player as the source knows it
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Name">The player name</param>
/// <param name="Mac">The MAC address derived from the player id, the one the player announces to the music server</param>
/// <param name="SelfConfigured">Whether the player configures its own output</param>
public sealed record PlayerIdentity(string Id, string Name, MacAddress Mac, bool SelfConfigured);

/// <summary>
/// A MAC address: six bytes, written <c>aa:bb:cc:dd:ee:ff</c>
/// </summary>
public readonly record struct MacAddress
{
    #region Constants

    /// <summary>
    /// The bytes of an address
    /// </summary>
    public const int Length = 6;

    #endregion

    #region Fields

    /// <summary>
    /// The six bytes in the low 48 bits, the first byte highest
    /// </summary>
    private readonly ulong _value;

    #endregion

    #region Constructor

    /// <summary>
    /// The address of <paramref name="bytes"/>
    /// </summary>
    /// <param name="bytes">The six bytes, in the order they are written</param>
    /// <exception cref="ArgumentException"><paramref name="bytes"/> does not hold six bytes</exception>
    public MacAddress(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Length)
            throw new ArgumentException($"a MAC address has {Length} bytes", nameof(bytes));

        foreach (byte octet in bytes)
            this._value = this._value << 8 | octet;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The six bytes, in the order they are written
    /// </summary>
    /// <returns>A new array</returns>
    public byte[] ToArray()
    {
        byte[] bytes = new byte[Length];
        for (int index = 0; index < Length; index++)
            bytes[index] = (byte)(this._value >> (8 * (Length - 1 - index)));

        return bytes;
    }

    /// <summary>
    /// The address in lower-case hexadecimal, its bytes separated by <c>:</c>
    /// </summary>
    /// <returns>The text of the address</returns>
    public override string ToString() =>
        string.Join(':', this.ToArray().Select(octet => octet.ToString("x2", CultureInfo.InvariantCulture)));

    #endregion
}
