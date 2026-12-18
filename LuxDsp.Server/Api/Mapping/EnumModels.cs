// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Api;

/// <summary>
/// Maps an enumeration of the engine to the model enumeration with the same member names, and back
/// </summary>
public static class EnumModels
{
    #region Public methods

    /// <summary>
    /// The member of <typeparamref name="TTo"/> named like <paramref name="value"/>
    /// </summary>
    /// <param name="value">The member to map</param>
    /// <typeparam name="TFrom">The enumeration of <paramref name="value"/></typeparam>
    /// <typeparam name="TTo">The enumeration to map to</typeparam>
    /// <returns>The member of <typeparamref name="TTo"/></returns>
    public static TTo Map<TFrom, TTo>(TFrom value)
        where TFrom : struct, Enum
        where TTo : struct, Enum =>
        Enum.Parse<TTo>(value.ToString());

    #endregion
}
