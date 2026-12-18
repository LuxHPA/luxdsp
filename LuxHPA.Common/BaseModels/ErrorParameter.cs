// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace LuxHPA.Common.BaseModels;

/// <summary>
/// A value the client builds the text of a failure or a problem from
/// </summary>
/// <param name="Name">The name of the value, in snake_case</param>
/// <param name="Value">The value, written in the invariant culture</param>
public sealed record ErrorParameter(string Name, object Value)
{
    #region Public methods

    /// <summary>
    /// The values of <paramref name="parameters"/> by name, written in the invariant culture
    /// </summary>
    /// <param name="parameters">The values the client builds its text from</param>
    /// <returns>The written values; <see langword="null"/> without parameters</returns>
    public static IReadOnlyDictionary<string, string>? Write(ErrorParameter[] parameters) =>
        parameters.Length == 0
            ? null
            : parameters.ToDictionary(parameter => parameter.Name, parameter => Convert.ToString(parameter.Value, CultureInfo.InvariantCulture) ?? string.Empty);

    #endregion
}
