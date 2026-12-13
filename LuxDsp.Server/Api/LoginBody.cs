using LuxDsp.Engine;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LuxDsp.Server.Api;

/// <summary>
/// Reads the JSON body of a login. An object is checked member by member in document order: the first member that
/// is unknown, repeated or not a string, or a missing password, is a 422 whose <c>field</c> names the member. Any
/// other document is read as a <see cref="LoginRequest"/>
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
            string? password = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString()!;
                if (name != "password")
                    throw ApiJson.ShapeError(new ErrorParameter("field", name));
                if (password is not null)
                    throw ApiJson.ShapeError(new ErrorParameter("field", "password"));

                reader.Read();
                if (reader.TokenType == JsonTokenType.String)
                {
                    password = reader.GetString();
                    continue;
                }

                // A number out of the range of a double is a body that cannot be read
                if (reader.TokenType == JsonTokenType.Number && double.IsInfinity(double.Parse(Encoding.UTF8.GetString(reader.ValueSpan), CultureInfo.InvariantCulture)))
                    throw ApiError.BadField("password");
                throw ApiJson.ShapeError(new ErrorParameter("field", "password"));
            }

            if (password is null)
                throw ApiJson.ShapeError(new ErrorParameter("field", "password"));
            return new LoginRequest(password);
        }
        catch (InvalidOperationException)
        {
            // A string with an escaped lone surrogate has no text: it is read as any other document
            return ApiJson.Deserialize(body, ApiJsonContext.Relaxed.LoginRequest);
        }
    }

    #endregion
}
