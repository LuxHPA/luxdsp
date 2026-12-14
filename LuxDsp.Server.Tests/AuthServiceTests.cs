using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Server.Api;
using LuxDsp.Server.Data;
using LuxDsp.Server.Security;
using LuxHPA.Api;
using OtpNet;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The local sessions of the home network, the login through the proxy with the password and the second factor, its
/// throttling, and the refresh tokens with their rotation and revocation
/// </summary>
public sealed class AuthServiceTests : IDisposable
{
    #region Constants

    /// <summary>
    /// The password of the remote access of the tests
    /// </summary>
    private const string Password = "correct horse";

    /// <summary>
    /// The name of the device of the tests
    /// </summary>
    private const string Device = "Phone";

    #endregion

    #region Fields

    /// <summary>
    /// The directory of the sessions file and of the database
    /// </summary>
    private readonly string _directory;

    /// <summary>
    /// The secret of the second factor of the tests
    /// </summary>
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(20);

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the directory of the sessions file and of the database
    /// </summary>
    public AuthServiceTests()
    {
        this._directory = Path.Combine(Path.GetTempPath(), $"luxdsp-auth-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this._directory);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A direct request opens a local session without a password, which counts for direct requests only
    /// </summary>
    [Fact]
    public async Task ALocalSessionCountsOnlyForDirectRequests()
    {
        AuthService auth = await this.CreateAsync(null, false);

        AuthenticatedSession session = await auth.OpenLocalAsync();

        Assert.Equal(SessionKind.Local, session.Kind);
        Assert.Equal(session, await auth.RequireSessionAsync(Request(session.Token, RequestOrigin.Direct)));
        Assert.Null(await auth.FindSessionAsync(Request(session.Token, RequestOrigin.Proxy)));
    }

    /// <summary>
    /// Past 64 sessions the one closest to expiry closes
    /// </summary>
    [Fact]
    public async Task SessionsBeyondTheLimitEvictAnother()
    {
        AuthService auth = await this.CreateAsync(null, false);
        List<AuthenticatedSession> sessions = new List<AuthenticatedSession>();

        for (int login = 0; login < 65; login++)
            sessions.Add(await auth.OpenLocalAsync());
        int valid = 0;
        foreach (AuthenticatedSession session in sessions)
        {
            if (await auth.IsValidTokenAsync(session.Token))
                valid++;
        }

        Assert.Equal(64, valid);
        Assert.True(await auth.IsValidTokenAsync(sessions[64].Token));
    }

    /// <summary>
    /// The login through the proxy stays closed until both the password and the second factor are set
    /// </summary>
    /// <param name="password">The server has a password</param>
    /// <param name="totp">The server has a second factor</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TheRemoteLoginNeedsPasswordAndSecondFactor(bool password, bool totp)
    {
        AuthService auth = await this.CreateAsync(password ? Password : null, totp);

        ApiError refused = await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 1), Device));

        Assert.Equal(StatusCodes.Status403Forbidden, refused.Status);
        Assert.Equal("remote_login_unavailable", refused.Code);
    }

    /// <summary>
    /// A wrong password, a missing code and a wrong code each have their code; the right pair opens a remote session,
    /// and the same code does not open another
    /// </summary>
    [Fact]
    public async Task TheRightPasswordAndCodeOpenARemoteSession()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        LoginRequest right = this.Login(Password, 1);

        ApiError wrongPassword = await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Loopback, this.Login("wrong", 1), Device));
        ApiError missing = await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Loopback, new LoginRequest(Password), Device));
        ApiError wrongCode = await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Loopback, new LoginRequest(Password, "000000x"), Device));
        RemoteLogin login = await auth.LoginRemoteAsync(IPAddress.Loopback, right, Device);
        ApiError reused = await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Loopback, right, Device));

        Assert.Equal("wrong_password", wrongPassword.Code);
        Assert.Equal("totp_required", missing.Code);
        Assert.Equal("wrong_totp", wrongCode.Code);
        Assert.Equal("wrong_totp", reused.Code);
        Assert.Equal(StatusCodes.Status403Forbidden, reused.Status);
        Assert.Equal(SessionKind.Remote, login.Session.Kind);
        Assert.Equal(login.Session, await auth.RequireSessionAsync(Request(login.Session.Token, RequestOrigin.Proxy)));
        RemoteDevice device = Assert.Single((await auth.RemoteAccessAsync()).Devices);
        Assert.Equal(Device, device.Name);
        Assert.Equal(login.Session.FamilyId, device.Id);
    }

    /// <summary>
    /// Five failures, wrong codes among them, lock the address out, even for the right password; another address
    /// still logs in
    /// </summary>
    [Fact]
    public async Task FiveFailuresLockTheAddressOut()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        IPAddress address = IPAddress.Parse("192.0.2.1");

        for (int attempt = 0; attempt < 3; attempt++)
            Assert.Equal("wrong_password", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, this.Login("wrong", 1), Device))).Code);
        for (int attempt = 0; attempt < 2; attempt++)
            Assert.Equal("wrong_totp", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, new LoginRequest(Password, "000000x"), Device))).Code);
        ApiError locked = await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, this.Login(Password, 1), Device));

        Assert.Equal(StatusCodes.Status429TooManyRequests, locked.Status);
        Assert.Equal("login_throttled", locked.Code);
        Assert.NotNull(await auth.LoginRemoteAsync(IPAddress.Parse("192.0.2.2"), this.Login(Password, 1), Device));
    }

    /// <summary>
    /// A successful login forgets the failures of its address, and a login without the code neither counts nor forgets
    /// </summary>
    [Fact]
    public async Task ASuccessForgetsTheFailures()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        IPAddress address = IPAddress.Parse("192.0.2.3");

        for (int attempt = 0; attempt < 4; attempt++)
            await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, this.Login("wrong", 1), Device));
        await auth.LoginRemoteAsync(address, this.Login(Password, 1), Device);
        for (int attempt = 0; attempt < 4; attempt++)
            Assert.Equal("wrong_password", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, this.Login("wrong", 1), Device))).Code);
        for (int attempt = 0; attempt < 2; attempt++)
            Assert.Equal("totp_required", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, new LoginRequest(Password), Device))).Code);

        Assert.Equal("wrong_password", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, this.Login("wrong", 1), Device))).Code);
        Assert.Equal("login_throttled", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(address, this.Login(Password, 1), Device))).Code);
    }

    /// <summary>
    /// From 20 failures of all addresses, every login holds the password slot one second at least
    /// </summary>
    [Fact]
    public async Task ManyFailuresSlowEveryLoginDown()
    {
        AuthService auth = await this.CreateAsync(Password, true);

        for (int attempt = 0; attempt < 20; attempt++)
            await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Parse($"198.51.100.{attempt}"), this.Login("wrong", 1), Device));
        Stopwatch held = Stopwatch.StartNew();
        await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Parse("198.51.100.200"), this.Login("wrong", 1), Device));

        Assert.True(held.ElapsedMilliseconds >= 1000, $"the login took {held.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// A refresh replaces the token; the replaced one is still taken within its grace, which a client that lost the
    /// answer of a refresh needs, and an older one revokes the family with its sessions
    /// </summary>
    [Fact]
    public async Task ARefreshTokenUsedAgainRevokesItsFamily()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        RemoteLogin login = await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 1), Device);

        RemoteLogin first = await auth.RefreshAsync(login.RefreshToken, IPAddress.Loopback);
        RemoteLogin retried = await auth.RefreshAsync(login.RefreshToken, IPAddress.Loopback);
        AuthService.SessionHold? hold = await auth.HoldAsync(retried.Session);
        ApiError reused = await Assert.ThrowsAsync<ApiError>(() => auth.RefreshAsync(login.RefreshToken, IPAddress.Loopback));

        Assert.NotEqual(login.RefreshToken, first.RefreshToken);
        Assert.NotEqual(first.RefreshToken, retried.RefreshToken);
        Assert.Equal(login.Session.FamilyId, retried.Session.FamilyId);
        Assert.Equal(StatusCodes.Status401Unauthorized, reused.Status);
        Assert.NotNull(hold);
        Assert.True(hold.Revoked.IsCancellationRequested);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Assert.ThrowsAsync<ApiError>(() => auth.RefreshAsync(retried.RefreshToken, IPAddress.Loopback))).Status);
        Assert.Null(await auth.FindSessionAsync(Request(retried.Session.Token, RequestOrigin.Proxy)));
        Assert.Null(await auth.FindSessionAsync(Request(login.Session.Token, RequestOrigin.Proxy)));
        Assert.Empty((await auth.RemoteAccessAsync()).Devices);
        hold.Dispose();
    }

    /// <summary>
    /// The logout of a remote session revokes its device; the other devices stay
    /// </summary>
    [Fact]
    public async Task TheLogoutRevokesTheDevice()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        RemoteLogin browser = await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 0), "Browser");
        RemoteLogin phone = await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 1), Device);

        await auth.LogoutAsync(phone.Session);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await Assert.ThrowsAsync<ApiError>(() => auth.RefreshAsync(phone.RefreshToken, IPAddress.Loopback))).Status);
        Assert.Equal("Browser", Assert.Single((await auth.RemoteAccessAsync()).Devices).Name);
        Assert.NotNull(await auth.RefreshAsync(browser.RefreshToken, IPAddress.Loopback));
    }

    /// <summary>
    /// A new password revokes every device with its sessions and its connections, keeps the sessions of the home
    /// network, and is the only one a login takes from then on
    /// </summary>
    [Fact]
    public async Task ANewPasswordRevokesEveryDevice()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        RemoteLogin login = await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 0), Device);
        AuthService.SessionHold? hold = await auth.HoldAsync(login.Session);
        AuthenticatedSession local = await auth.OpenLocalAsync();

        await auth.SetPasswordAsync("another password");

        Assert.Equal(StatusCodes.Status401Unauthorized, (await Assert.ThrowsAsync<ApiError>(() => auth.RefreshAsync(login.RefreshToken, IPAddress.Loopback))).Status);
        Assert.Null(await auth.FindSessionAsync(Request(login.Session.Token, RequestOrigin.Proxy)));
        Assert.NotNull(hold);
        Assert.True(hold.Revoked.IsCancellationRequested);
        Assert.Empty((await auth.RemoteAccessAsync()).Devices);
        Assert.Equal(local, await auth.FindSessionAsync(Request(local.Token, RequestOrigin.Direct)));
        Assert.Equal("wrong_password", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 1), Device))).Code);
        Assert.NotNull(await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login("another password", 1), Device));
        hold.Dispose();
    }

    /// <summary>
    /// An empty password is refused and leaves the password as it was
    /// </summary>
    [Fact]
    public async Task AnEmptyPasswordIsRefused()
    {
        AuthService auth = await this.CreateAsync(null, true);

        ApiError refused = await Assert.ThrowsAsync<ApiError>(() => auth.SetPasswordAsync(string.Empty));

        Assert.Equal(StatusCodes.Status400BadRequest, refused.Status);
        Assert.False((await auth.RemoteAccessAsync()).PasswordSet);
        await auth.SetPasswordAsync(Password);
        Assert.True((await auth.RemoteAccessAsync()).PasswordSet);
    }

    /// <summary>
    /// A start under a password other than the one the sessions were opened under revokes every device
    /// </summary>
    [Fact]
    public async Task AStartUnderAnotherPasswordRevokesEveryDevice()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        RemoteLogin login = await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 1), Device);
        RemoteAccessStore remote = new RemoteAccessStore(new Database(Path.Combine(this._directory, "luxdsp.sqlite3")));
        await remote.SavePasswordHashAsync(PasswordHash.Create("another password"));

        AuthService restarted = await this.CreateAsync(null, true);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await Assert.ThrowsAsync<ApiError>(() => restarted.RefreshAsync(login.RefreshToken, IPAddress.Loopback))).Status);
        Assert.Null(await restarted.FindSessionAsync(Request(login.Session.Token, RequestOrigin.Proxy)));
        Assert.Empty((await restarted.RemoteAccessAsync()).Devices);
    }

    /// <summary>
    /// A start with the same password keeps the devices and their sessions
    /// </summary>
    [Fact]
    public async Task TheSamePasswordKeepsTheDevices()
    {
        AuthService auth = await this.CreateAsync(Password, true);
        RemoteLogin login = await auth.LoginRemoteAsync(IPAddress.Loopback, this.Login(Password, 1), Device);

        AuthService restarted = await this.CreateAsync(Password, true);

        Assert.Equal(login.Session, await restarted.FindSessionAsync(Request(login.Session.Token, RequestOrigin.Proxy)));
        Assert.NotNull(await restarted.RefreshAsync(login.RefreshToken, IPAddress.Loopback));
    }

    /// <summary>
    /// The second factor is set only with a secret of 20 bytes and a code of it
    /// </summary>
    [Fact]
    public async Task TheSecondFactorNeedsItsCode()
    {
        AuthService auth = await this.CreateAsync(Password, false);
        string secret = Base32Encoding.ToString(this._secret);

        ApiError shortSecret = await Assert.ThrowsAsync<ApiError>(() => auth.EnableTotpAsync(Base32Encoding.ToString(new byte[10]), "123456"));
        ApiError wrongCode = await Assert.ThrowsAsync<ApiError>(() => auth.EnableTotpAsync(secret, "12345x"));
        await auth.EnableTotpAsync(secret, new Totp(this._secret).ComputeTotp());

        Assert.Equal(StatusCodes.Status400BadRequest, shortSecret.Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, wrongCode.Status);
        Assert.Equal("wrong_totp", wrongCode.Code);
        Assert.True((await auth.RemoteAccessAsync()).TotpEnabled);
        await auth.DisableTotpAsync();
        Assert.False((await auth.RemoteAccessAsync()).TotpEnabled);
    }

    /// <summary>
    /// Removes the directory of the sessions file and of the database
    /// </summary>
    public void Dispose()
    {
        Directory.Delete(this._directory, true);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The authentication with the sessions file and the database of the test, <paramref name="password"/> stored when
    /// the database has none, and the second factor of the test when <paramref name="totp"/>
    /// </summary>
    /// <param name="password">The password of the remote access, or <see langword="null"/> without one</param>
    /// <param name="totp">Whether the second factor is set</param>
    /// <returns>The authentication</returns>
    private async Task<AuthService> CreateAsync(string? password, bool totp)
    {
        Database database = new Database(Path.Combine(this._directory, "luxdsp.sqlite3"));
        await Schema.CreateAsync(database);
        RemoteAccessStore remote = new RemoteAccessStore(database);
        if (totp && await remote.TotpSecretAsync() is null)
            await remote.SaveTotpAsync(this._secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 - 1);
        if (password is not null && await remote.PasswordHashAsync() is null)
            await remote.SavePasswordHashAsync(PasswordHash.Create(password));
        SessionStore sessions = SessionStore.Load(Path.Combine(this._directory, SessionStore.FileName), NullLogger.Instance);
        return await AuthService.CreateAsync(sessions, remote, NullLogger.Instance);
    }

    /// <summary>
    /// A login with <paramref name="password"/> and the code of the step <paramref name="steps"/> after the current one
    /// </summary>
    /// <param name="password">The password</param>
    /// <param name="steps">The steps after the current one, within the window of the verification</param>
    /// <returns>The login</returns>
    private LoginRequest Login(string password, int steps) =>
        new LoginRequest(password, new Totp(this._secret).ComputeTotp(DateTime.UtcNow.AddSeconds(30 * steps)));

    /// <summary>
    /// A request of <paramref name="origin"/> with the session cookie of <paramref name="token"/>
    /// </summary>
    /// <param name="token">The session token</param>
    /// <param name="origin">The origin of the request</param>
    /// <returns>The request</returns>
    private static HttpRequest Request(string token, RequestOrigin origin)
    {
        DefaultHttpContext context = new DefaultHttpContext();
        context.Features.Set(new OriginFeature(origin));
        context.Request.Headers.Cookie = $"theme=dark; {AuthService.SessionCookieValue(token)}";
        return context.Request;
    }

    #endregion
}
