// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxHPA.Common.Converters;

/// <summary>
/// A number in the shortest form that reads back as the same double, always with a decimal point or an exponent:
/// <c>0.0</c>, <c>12.5</c>, <c>0.0001</c>, <c>1e-7</c>, <c>1.5e16</c>. A value that is not finite is written as
/// <c>null</c>.
/// </summary>
public sealed class ShortestDoubleConverter : JsonConverter<double>
{
    #region Public methods

    /// <inheritdoc/>
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double value)
            ? value
            : throw new JsonException("expected a number");

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
    {
        if (!double.IsFinite(value))
        {
            writer.WriteNullValue();
            return;
        }

        // The shortest round-trip digits and their decimal exponent: value = digits × 10^exponent
        string text = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        int mark = text.IndexOf('E');
        string mantissa = mark < 0 ? text : text.Substring(0, mark);
        int exponent = mark < 0 ? 0 : int.Parse(text.Substring(mark + 1), CultureInfo.InvariantCulture);
        int point = mantissa.IndexOf('.');
        if (point >= 0)
        {
            exponent -= mantissa.Length - point - 1;
            mantissa = mantissa.Remove(point, 1);
        }
        string digits = mantissa.TrimStart('0');
        string trimmed = digits.TrimEnd('0');
        exponent += digits.Length - trimmed.Length;
        digits = trimmed.Length == 0 ? "0" : trimmed;

        // Position of the decimal point from the start of the digits
        int position = digits.Length + exponent;
        string sign = double.IsNegative(value) ? "-" : "";
        string formatted;
        if (exponent >= 0 && position <= 16)
        {
            formatted = $"{digits}{new string('0', exponent)}.0";
        }
        else if (position > 0 && position <= 16)
        {
            formatted = $"{digits.Substring(0, position)}.{digits.Substring(position)}";
        }
        else if (position > -5 && position <= 0)
        {
            formatted = $"0.{new string('0', -position)}{digits}";
        }
        else if (digits.Length == 1)
        {
            formatted = $"{digits}e{position - 1}";
        }
        else
        {
            formatted = $"{digits[0]}.{digits.Substring(1)}e{position - 1}";
        }
        writer.WriteRawValue(sign + formatted, skipInputValidation: true);
    }

    #endregion
}
