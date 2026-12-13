using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Server.Api;
using LuxDsp.Server.Security;
using System.Net;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The login with the administrator password, its throttling and the sessions it opens
/// </summary>
public sealed class AuthServiceTests : IDisposable
{
    #region Constants

    /// <summary>
    /// The administrator password of the tests
    /// </summary>
    private const string Password = "correct horse";

    #endregion

    #region Fields

    /// <summary>
    /// The directory of the sessions file
    /// </summary>
    private readonly string _directory;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the directory of the sessions file
    /// </summary>
    public AuthServiceTests()
    {
        this._directory = Path.Combine(Path.GetTempPath(), $"luxdsp-auth-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this._directory);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A wrong password is refused with its own code, and the right one opens a session the cookie carries
    /// </summary>
    [Fact]
    public async Task TheRightPasswordOpensASession()
    {
        AuthService auth = await this.CreateAsync(PasswordHash.ForEnvironment(Password, null));

        ApiError wrong = await Assert.ThrowsAsync<ApiError>(() => auth.LoginAsync(IPAddress.Loopback, "wrong"));
        AuthenticatedSession session = await auth.LoginAsync(IPAddress.Loopback, Password);

        Assert.Equal(StatusCodes.Status403Forbidden, wrong.Status);
        Assert.Equal("wrong_password", wrong.Code);
        Assert.True(auth.LoginRequired);
        Assert.True(await auth.IsValidTokenAsync(session.Token));
        Assert.Equal(session, await auth.RequireSessionAsync(Request(session.Token)));
    }

    /// <summary>
    /// Five failures lock the address out, even for the right password; another address still logs in
    /// </summary>
    [Fact]
    public async Task FiveFailuresLockTheAddressOut()
    {
        AuthService auth = await this.CreateAsync(PasswordHash.ForEnvironment(Password, null));
        IPAddress address = IPAddress.Parse("192.0.2.1");

        for (int attempt = 0; attempt < 5; attempt++)
            Assert.Equal("wrong_password", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginAsync(address, "wrong"))).Code);
        ApiError locked = await Assert.ThrowsAsync<ApiError>(() => auth.LoginAsync(address, Password));

        Assert.Equal(StatusCodes.Status429TooManyRequests, locked.Status);
        Assert.Equal("login_throttled", locked.Code);
        Assert.NotNull(await auth.LoginAsync(IPAddress.Parse("192.0.2.2"), Password));
    }

    /// <summary>
    /// A successful login forgets the failures of its address
    /// </summary>
    [Fact]
    public async Task ASuccessForgetsTheFailures()
    {
        AuthService auth = await this.CreateAsync(PasswordHash.ForEnvironment(Password, null));
        IPAddress address = IPAddress.Parse("192.0.2.3");

        for (int attempt = 0; attempt < 4; attempt++)
            await Assert.ThrowsAsync<ApiError>(() => auth.LoginAsync(address, "wrong"));
        await auth.LoginAsync(address, Password);
        for (int attempt = 0; attempt < 4; attempt++)
            Assert.Equal("wrong_password", (await Assert.ThrowsAsync<ApiError>(() => auth.LoginAsync(address, "wrong"))).Code);

        Assert.NotNull(await auth.LoginAsync(address, Password));
    }

    /// <summary>
    /// Without a password any login opens a session, and past 64 sessions the oldest one closes
    /// </summary>
    [Fact]
    public async Task SessionsBeyondTheLimitEvictAnother()
    {
        AuthService auth = await this.CreateAsync(null);
        List<AuthenticatedSession> sessions = new List<AuthenticatedSession>();

        for (int login = 0; login < 65; login++)
            sessions.Add(await auth.LoginAsync(IPAddress.Loopback, string.Empty));
        int valid = 0;
        foreach (AuthenticatedSession session in sessions)
        {
            if (await auth.IsValidTokenAsync(session.Token))
                valid++;
        }

        Assert.False(auth.LoginRequired);
        Assert.Equal(64, valid);
        Assert.True(await auth.IsValidTokenAsync(sessions[64].Token));
    }

    /// <summary>
    /// A request without the session cookie, or with a revoked one, is refused with 401
    /// </summary>
    [Fact]
    public async Task ARevokedSessionIsRefused()
    {
        AuthService auth = await this.CreateAsync(null);
        AuthenticatedSession session = await auth.LoginAsync(IPAddress.Loopback, string.Empty);

        await auth.RevokeAsync(session.Token);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await Assert.ThrowsAsync<ApiError>(() => auth.RequireSessionAsync(Request(session.Token)))).Status);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Assert.ThrowsAsync<ApiError>(() => auth.RequireSessionAsync(new DefaultHttpContext().Request))).Status);
    }

    /// <summary>
    /// Removes the directory of the sessions file
    /// </summary>
    public void Dispose()
    {
        Directory.Delete(this._directory, true);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The authentication with <paramref name="passwordHash"/> and a sessions file of its own
    /// </summary>
    /// <param name="passwordHash">The hash of the administrator password, or <see langword="null"/> without one</param>
    /// <returns>The authentication</returns>
    private Task<AuthService> CreateAsync(string? passwordHash)
    {
        SessionStore sessions = SessionStore.Load(Path.Combine(this._directory, SessionStore.FileName), NullLogger.Instance);
        return AuthService.CreateAsync(passwordHash, sessions, NullLogger.Instance);
    }

    /// <summary>
    /// A request with the session cookie of <paramref name="token"/>
    /// </summary>
    /// <param name="token">The session token</param>
    /// <returns>The request</returns>
    private static HttpRequest Request(string token)
    {
        DefaultHttpContext context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"theme=dark; {AuthService.SessionCookieValue(token)}";
        return context.Request;
    }

    #endregion
}
