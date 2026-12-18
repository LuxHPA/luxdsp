// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxHPA.Common.Converters;

/// <summary>
/// An enumeration as the exact <c>snake_case</c> name of a member, or the name a
/// <see cref="JsonStringEnumMemberNameAttribute"/> gives it: other spellings, numbers and lists of members are
/// rejected
/// </summary>
/// <typeparam name="T">The enumeration</typeparam>
public sealed class SnakeCaseEnumConverter<T> : JsonConverter<T>
    where T : struct, Enum
{
    #region Static fields

    /// <summary>
    /// The JSON name of each member
    /// </summary>
    private static readonly Dictionary<T, string> s_names = Enum.GetValues<T>()
        .ToDictionary(
            value => value,
            value => typeof(T).GetField(value.ToString())?.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name
                ?? JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()));

    /// <summary>
    /// The member of each JSON name
    /// </summary>
    private static readonly Dictionary<string, T> s_values = s_names.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

    /// <summary>
    /// The accepted names, as the errors list them
    /// </summary>
    private static readonly string s_expected = string.Join(", ", s_values.Keys.Select(name => $"`{name}`"));

    #endregion

    #region Public methods

    /// <summary>
    /// The JSON name of <paramref name="value"/>
    /// </summary>
    /// <param name="value">The member</param>
    /// <returns>The JSON name</returns>
    public static string Name(T value) => s_names[value];

    /// <summary>
    /// The member whose JSON name is <paramref name="name"/>
    /// </summary>
    /// <param name="name">The JSON name</param>
    /// <returns>The member</returns>
    /// <exception cref="InvalidOperationException">No member has the name</exception>
    public static T Value(string name) =>
        s_values.TryGetValue(name, out T value)
            ? value
            : throw new InvalidOperationException($"unknown {typeof(T).Name} `{name}`, expected one of {s_expected}");

    /// <inheritdoc/>
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"expected one of {s_expected}");
        string name = reader.GetString()!;
        return s_values.TryGetValue(name, out T value)
            ? value
            : throw new JsonException($"unknown variant `{name}`, expected one of {s_expected}");
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(s_names[value]);

    #endregion
}
