// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// Reads a flag of LMS: <c>1</c> or <c>0</c> as a number or a string, or a JSON boolean. As in Perl, the number 0, the
/// string <c>"0"</c> and the empty string are false, every other value is true.
/// </summary>
internal sealed class LmsFlagConverter : JsonConverter<bool>
{
    #region Public methods

    /// <inheritdoc/>
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.Number:
                return reader.GetDouble() != 0;
            case JsonTokenType.String:
                string? text = reader.GetString();
                return !string.IsNullOrEmpty(text) && text != "0";
            default:
                throw new JsonException($"LMS flag expected, found {reader.TokenType}");
        }
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(value ? 1 : 0);
    }

    #endregion
}
