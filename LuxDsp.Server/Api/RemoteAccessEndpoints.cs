using LuxDsp.Server.Security;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using OtpNet;
using QRCoder;
using System.Security.Cryptography;

namespace LuxDsp.Server.Api;

/// <summary>
/// The remote access, through the proxy: the password and the second factor, set from the home network only, and the
/// devices that keep a refresh token
/// </summary>
public static class RemoteAccessEndpoints
{
    #region Constants

    /// <summary>
    /// The issuer and the account the authenticator shows
    /// </summary>
    private const string Issuer = "LuxDSP";

    /// <summary>
    /// The pixels of a module of the QR code
    /// </summary>
    private const int QrModulePixels = 4;

    #endregion

    #region Public methods

    /// <summary>
    /// Maps the routes of the remote access
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/remote-access", async (AuthService auth) =>
            TypedResults.Json(await auth.RemoteAccessAsync(), ApiJsonContext.Relaxed.RemoteAccess));

        // The password is set from the home network only, and signs out every device
        session.MapPut("/remote-access/password", async (HttpContext http, AuthService auth) =>
        {
            if (http.Origin() == RequestOrigin.Proxy)
                throw ApiError.Forbidden();
            PasswordUpdate update = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PasswordUpdate);
            await auth.SetPasswordAsync(update.Password);
            return TypedResults.NoContent();
        });

        // A new secret of 20 bytes with its URI and its QR code; nothing is saved until a code confirms it
        session.MapPost("/remote-access/totp", (HttpContext http) =>
        {
            // The second factor is set and removed from the home network only
            if (http.Origin() == RequestOrigin.Proxy)
                throw ApiError.Forbidden();
            string secret = Base32Encoding.ToString(RandomNumberGenerator.GetBytes(20));
            string uri = new OtpUri(OtpType.Totp, secret, Issuer, Issuer).ToString();
            using QRCodeGenerator generator = new QRCodeGenerator();
            using QRCodeData data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
            using SvgQRCode qr = new SvgQRCode(data);
            return TypedResults.Json(new TotpSetup(secret, uri, qr.GetGraphic(QrModulePixels)), ApiJsonContext.Relaxed.TotpSetup);
        });

        session.MapPut("/remote-access/totp", async (HttpContext http, AuthService auth) =>
        {
            if (http.Origin() == RequestOrigin.Proxy)
                throw ApiError.Forbidden();
            TotpActivation activation = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.TotpActivation);
            await auth.EnableTotpAsync(activation.Secret, activation.Code);
            return TypedResults.NoContent();
        });

        session.MapDelete("/remote-access/totp", async (HttpContext http, AuthService auth) =>
        {
            if (http.Origin() == RequestOrigin.Proxy)
                throw ApiError.Forbidden();
            await auth.DisableTotpAsync();
            return TypedResults.NoContent();
        });

        session.MapDelete("/remote-access/devices", async (AuthService auth) =>
        {
            await auth.RevokeDevicesAsync(null);
            return TypedResults.NoContent();
        });

        session.MapDelete("/remote-access/devices/{id}", async (string id, AuthService auth) =>
        {
            if (!await auth.RevokeDevicesAsync(id))
                throw ApiError.NotFound("device");
            return TypedResults.NoContent();
        });
    }

    #endregion
}
