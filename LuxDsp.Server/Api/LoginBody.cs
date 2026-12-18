// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LuxDsp.Server.Api;

/// <summary>
/// Reads the JSON body of a login. An object is checked member by member in document order: the first member that
/// is unknown, repeated or not a string, a <c>null</c> password, or a missing password, is a 422 whose <c>field</c>
/// names the member; <c>totp</c> and <c>device_name</c> may be <c>null</c>. Any other document is read as a
/// <see cref="LoginRequest"/>
/// </summary>
public static class LoginBody
{
    #region Public methods

    /// <summary>
    /// The login request of <paramref name="body"/>, or the 400 or 422 of a body that is not one
    /// </summary>
    /// <param name="body">The JSON document of the request</param>
    /// <returns>The login request</returns>
    public static LoginRequest Read(byte[] body)
    {
        Utf8JsonReader reader = new Utf8JsonReader(body);
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
            return ApiJson.Deserialize(body, ApiJsonContext.Relaxed.LoginRequest);

        try
        {
            Dictionary<string, string?> members = new Dictionary<string, string?>();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString()!;
                if (name != "password" && name != "totp" && name != "device_name")
                    throw ApiJson.ShapeError(new ErrorParameter("field", name));
                if (members.ContainsKey(name))
                    throw ApiJson.ShapeError(new ErrorParameter("field", name));

                reader.Read();
                if (reader.TokenType == JsonTokenType.String)
                {
                    members[name] = reader.GetString();
                    continue;
                }
                if (reader.TokenType == JsonTokenType.Null && name != "password")
                {
                    members[name] = null;
                    continue;
                }

                // A number out of the range of a double is a body that cannot be read
                if (reader.TokenType == JsonTokenType.Number && double.IsInfinity(double.Parse(Encoding.UTF8.GetString(reader.ValueSpan), CultureInfo.InvariantCulture)))
                    throw ApiError.BadField(name);
                throw ApiJson.ShapeError(new ErrorParameter("field", name));
            }

            if (members.GetValueOrDefault("password") is not string password)
                throw ApiJson.ShapeError(new ErrorParameter("field", "password"));
            return new LoginRequest(password, members.GetValueOrDefault("totp"), members.GetValueOrDefault("device_name"));
        }
        catch (InvalidOperationException)
        {
            // A string with an escaped lone surrogate has no text: it is read as any other document
            return ApiJson.Deserialize(body, ApiJsonContext.Relaxed.LoginRequest);
        }
    }

    #endregion
}
