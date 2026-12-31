// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api.Json;
using Microsoft.Extensions.Localization;
using System.Diagnostics.CodeAnalysis;

namespace LuxDsp.Ui.Localization;

/// <summary>
/// The texts of the enumerated values, whose keys end with the name of the value on the wire
/// </summary>
internal static class EnumTexts
{
    #region Public methods

    /// <summary>
    /// The text of an enumerated value
    /// </summary>
    /// <typeparam name="T">The enum</typeparam>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="prefix">The prefix of the keys of the enum</param>
    /// <param name="value">The value</param>
    /// <returns>The text</returns>
    public static string Named<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(
        this IStringLocalizer localizer, string prefix, T value)
        where T : struct, Enum => localizer[prefix + SnakeCaseEnumConverter<T>.Name(value)];

    #endregion
}
