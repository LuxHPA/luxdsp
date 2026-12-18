// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// Reads an enumeration LMS sends as its number, written as a JSON number or as a string
/// </summary>
/// <typeparam name="TEnum">An enumeration whose underlying type is <see cref="int"/></typeparam>
internal sealed class LmsNumberEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    #region Public methods

    /// <inheritdoc/>
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        int number;
        if (reader.TokenType == JsonTokenType.Number)
        {
            number = reader.GetInt32();
        }
        else if (reader.TokenType != JsonTokenType.String || !int.TryParse(reader.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
        {
            throw new JsonException($"{typeof(TEnum).Name} expected as a number, found {reader.TokenType}");
        }

        return Unsafe.BitCast<int, TEnum>(number);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(Unsafe.BitCast<TEnum, int>(value));
    }

    #endregion
}
