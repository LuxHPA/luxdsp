using Microsoft.Extensions.Primitives;
using LuxDsp.Server.Api;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace LuxDsp.Server.Security;

/// <summary>
/// A valid session: the cookie token and its CSRF token
/// </summary>
/// <param name="Token">The token of the session cookie</param>
/// <param name="CsrfToken">The token the <c>X-CSRF-Token</c> header of a changing request carries</param>
public sealed record AuthenticatedSession(string Token, string CsrfToken);

/// <summary>
/// Administrator authentication: the Argon2 password, cookie sessions with a CSRF token saved in the data
/// directory, and per-address login throttling
/// </summary>
public sealed class AuthService
{
    #region Constants

    /// <summary>
    /// The name of the session cookie
    /// </summary>
    private const string SessionCookie = "luxhpa_session";

    /// <summary>
    /// Failed logins from one address within <see cref="FailureWindowMs"/> before it is locked out for <see cref="LockoutMs"/>
    /// </summary>
    private const int MaxFailures = 5;

    /// <summary>
    /// The window in which the failures of an address count, in milliseconds
    /// </summary>
    private const long FailureWindowMs = 15 * 60 * 1000;

    /// <summary>
    /// How long an address stays locked out, in milliseconds
    /// </summary>
    private const long LockoutMs = 5 * 60 * 1000;

    /// <summary>
    /// Open sessions at most
    /// </summary>
    private const int MaxSessions = 64;

    /// <summary>
    /// Lifetime of a session from the login, in seconds
    /// </summary>
    private const long SessionTtlSeconds = 30 * 24 * 60 * 60;

    /// <summary>
    /// Addresses whose failed logins are tracked at most
    /// </summary>
    private const int MaxTrackedAddresses = 4_096;

    #endregion

    #region Fields

    /// <summary>
    /// The hash of <c>LUXDSP_ADMIN_PASSWORD</c>; without it a login needs no password
    /// </summary>
    private readonly string? _passwordHash;

    /// <summary>
    /// The open sessions, saved in the data directory
    /// </summary>
    private readonly SessionStore _sessions;

    /// <summary>
    /// Held while the sessions are read or changed, and while they are saved
    /// </summary>
    private readonly SemaphoreSlim _sessionsGate = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The failed logins by address, under <see cref="_attemptsGate"/>
    /// </summary>
    private readonly Dictionary<IPAddress, LoginAttempts> _attempts = new Dictionary<IPAddress, LoginAttempts>();

    /// <summary>
    /// Held while the failed logins are read or changed
    /// </summary>
    private readonly Lock _attemptsGate = new Lock();

    /// <summary>
    /// One password verification at a time
    /// </summary>
    private readonly SemaphoreSlim _passwordSlot = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The log of the sessions that cannot be saved
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the authentication
    /// </summary>
    /// <param name="passwordHash">The hash of the administrator password, or <see langword="null"/> without one</param>
    /// <param name="sessions">The saved sessions</param>
    /// <param name="logger">The log of the sessions that cannot be saved</param>
    private AuthService(string? passwordHash, SessionStore sessions, ILogger logger)
    {
        this._passwordHash = passwordHash;
        this._sessions = sessions;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Keeps the saved sessions that have not expired, provided they were opened under <paramref name="passwordHash"/>
    /// </summary>
    /// <param name="passwordHash">The hash of the administrator password, or <see langword="null"/> without one</param>
    /// <param name="sessions">The saved sessions</param>
    /// <param name="logger">The log of the sessions that cannot be saved</param>
    /// <returns>The authentication</returns>
    public static async Task<AuthService> CreateAsync(string? passwordHash, SessionStore sessions, ILogger logger)
    {
        if (sessions.PasswordHash != passwordHash)
        {
            sessions.Sessions.Clear();
            sessions.PasswordHash = passwordHash;
        }
        sessions.Prune();
        await sessions.SaveAsync(logger);
        return new AuthService(passwordHash, sessions, logger);
    }

    /// <summary>
    /// The <c>Cookie</c> value that carries the session <paramref name="token"/>
    /// </summary>
    /// <param name="token">The session token</param>
    /// <returns>The <c>Cookie</c> value</returns>
    public static string SessionCookieValue(string token) => $"{SessionCookie}={token}";

    /// <summary>
    /// The <c>Set-Cookie</c> value that opens the session <paramref name="token"/>
    /// </summary>
    /// <param name="token">The session token</param>
    /// <param name="secure">Whether the cookie carries the <c>Secure</c> attribute</param>
    /// <returns>The <c>Set-Cookie</c> value</returns>
    public static string SessionCookieHeader(string token, bool secure) =>
        $"{SessionCookieValue(token)}; Path=/; HttpOnly; SameSite=Strict; Max-Age={SessionTtlSeconds}" + (secure ? "; Secure" : "");

    /// <summary>
    /// The <c>Set-Cookie</c> value that removes the session cookie
    /// </summary>
    /// <param name="secure">Whether the cookie carries the <c>Secure</c> attribute</param>
    /// <returns>The <c>Set-Cookie</c> value</returns>
    public static string ClearSessionCookieHeader(bool secure) =>
        $"{SessionCookie}=; Path=/; HttpOnly; SameSite=Strict; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT"
        + (secure ? "; Secure" : "");

    /// <summary>
    /// Verifies the password, when one is set, and opens a session, evicting the one closest to expiry beyond
    /// <see cref="MaxSessions"/>
    /// </summary>
    /// <param name="address">The address of the client</param>
    /// <param name="password">The password</param>
    /// <returns>The session opened</returns>
    public async Task<AuthenticatedSession> LoginAsync(IPAddress address, string password)
    {
        if (!this._passwordSlot.Wait(0))
            throw ApiError.LoginThrottled();
        try
        {
            if (this._passwordHash is string hash)
            {
                this.CheckLockout(address);
                bool matches = await Task.Run(() => PasswordHash.Matches(hash, password));
                this.RecordAttempt(address, matches);

                // Its own code, so that a client tells it from an expired session
                if (!matches)
                    throw new ApiError(StatusCodes.Status403Forbidden, "wrong_password");
            }
            return await this.OpenSessionAsync();
        }
        finally
        {
            this._passwordSlot.Release();
        }
    }

    /// <summary>
    /// The session of the request's cookie; 401 without a valid one
    /// </summary>
    /// <param name="request">The request</param>
    /// <returns>The session</returns>
    public async Task<AuthenticatedSession> RequireSessionAsync(HttpRequest request)
    {
        string? token = null;
        foreach (string? header in request.Headers.Cookie)
        {
            foreach (string pair in (header ?? string.Empty).Split(';'))
            {
                string[] fields = pair.Trim().Split('=', 2);
                if (token is null && fields.Length == 2 && fields[0] == SessionCookie)
                    token = fields[1];
            }
        }
        if (token is null)
            throw ApiError.Unauthorized();

        await this._sessionsGate.WaitAsync();
        try
        {
            if (this._sessions.Prune())
                await this._sessions.SaveAsync(this._logger);
            return this._sessions.Sessions.TryGetValue(TokenHash(token), out Session? session)
                ? new AuthenticatedSession(token, session.CsrfToken)
                : throw ApiError.Unauthorized();
        }
        finally
        {
            this._sessionsGate.Release();
        }
    }

    /// <summary>
    /// Like <see cref="RequireSessionAsync"/>, and also checks the <c>X-CSRF-Token</c> header
    /// </summary>
    /// <param name="request">The request</param>
    /// <returns>The session</returns>
    public async Task<AuthenticatedSession> RequireCsrfAsync(HttpRequest request)
    {
        AuthenticatedSession session = await this.RequireSessionAsync(request);
        StringValues supplied = request.Headers["X-CSRF-Token"];
        if (supplied.Count == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied[0]!), Encoding.UTF8.GetBytes(session.CsrfToken)))
        {
            throw ApiError.Forbidden();
        }
        return session;
    }

    /// <summary>
    /// Closes the session <paramref name="token"/>
    /// </summary>
    /// <param name="token">The session token</param>
    public async Task RevokeAsync(string token)
    {
        await this._sessionsGate.WaitAsync();
        try
        {
            if (this._sessions.Sessions.Remove(TokenHash(token)))
                await this._sessions.SaveAsync(this._logger);
        }
        finally
        {
            this._sessionsGate.Release();
        }
    }

    /// <summary>
    /// Whether the session <paramref name="token"/> is still open and not expired
    /// </summary>
    /// <param name="token">The session token</param>
    /// <returns>Whether the session is open</returns>
    public async Task<bool> IsValidTokenAsync(string token)
    {
        await this._sessionsGate.WaitAsync();
        try
        {
            if (this._sessions.Prune())
                await this._sessions.SaveAsync(this._logger);
            return this._sessions.Sessions.ContainsKey(TokenHash(token));
        }
        finally
        {
            this._sessionsGate.Release();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Refuses a login from <paramref name="address"/> while it is locked out
    /// </summary>
    /// <param name="address">The address of the client</param>
    private void CheckLockout(IPAddress address)
    {
        lock (this._attemptsGate)
        {
            long now = Environment.TickCount64;
            this.RetainCurrentAttempts(now);
            if (this._attempts.GetValueOrDefault(address)?.LockedUntil > now)
                throw ApiError.LoginThrottled();
        }
    }

    /// <summary>
    /// Forgets the failures of <paramref name="address"/> after a match; otherwise counts the failure in the window of
    /// the address, which is locked out at the <see cref="MaxFailures"/>th. Past <see cref="MaxTrackedAddresses"/>, the
    /// address whose window started first is forgotten
    /// </summary>
    /// <param name="address">The address of the client</param>
    /// <param name="matches">Whether the password matched</param>
    private void RecordAttempt(IPAddress address, bool matches)
    {
        lock (this._attemptsGate)
        {
            if (matches)
            {
                this._attempts.Remove(address);
                return;
            }

            long now = Environment.TickCount64;
            this.RetainCurrentAttempts(now);
            if (this._attempts.Count >= MaxTrackedAddresses && !this._attempts.ContainsKey(address))
                this._attempts.Remove(this._attempts.MinBy(pair => pair.Value.WindowStarted).Key);
            if (!this._attempts.TryGetValue(address, out LoginAttempts? attempts) || now - attempts.WindowStarted > FailureWindowMs)
            {
                attempts = new LoginAttempts { WindowStarted = now };
                this._attempts[address] = attempts;
            }
            attempts.Failures++;
            if (attempts.Failures >= MaxFailures)
                attempts.LockedUntil = now + LockoutMs;
        }
    }

    /// <summary>
    /// Opens and saves a session, evicting the one closest to expiry beyond <see cref="MaxSessions"/>
    /// </summary>
    /// <returns>The session opened</returns>
    private async Task<AuthenticatedSession> OpenSessionAsync()
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        string csrfToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await this._sessionsGate.WaitAsync();
        try
        {
            this._sessions.Prune();
            if (this._sessions.Sessions.Count >= MaxSessions)
                this._sessions.Sessions.Remove(this._sessions.Sessions.MinBy(pair => pair.Value.ExpiresAt).Key);
            this._sessions.Sessions[TokenHash(token)] =
                new Session(csrfToken, (ulong)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + SessionTtlSeconds));
            await this._sessions.SaveAsync(this._logger);
        }
        finally
        {
            this._sessionsGate.Release();
        }
        return new AuthenticatedSession(token, csrfToken);
    }

    /// <summary>
    /// Forgets the addresses outside their failure window and no longer locked out at <paramref name="now"/>
    /// </summary>
    /// <param name="now">The time of the check, in milliseconds of the tick counter</param>
    private void RetainCurrentAttempts(long now)
    {
        foreach ((IPAddress address, LoginAttempts attempts) in this._attempts.ToList())
        {
            if (now - attempts.WindowStarted > FailureWindowMs && !(attempts.LockedUntil > now))
                this._attempts.Remove(address);
        }
    }

    /// <summary>
    /// The key of a session: the cookie token itself is never stored
    /// </summary>
    /// <param name="token">The session token</param>
    /// <returns>The SHA-256 of the token, in lower-case hexadecimal</returns>
    private static string TokenHash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    #endregion

    #region Properties

    /// <summary>
    /// Whether a login needs the administrator password
    /// </summary>
    public bool LoginRequired => this._passwordHash is not null;

    #endregion

    #region Nested classes

    /// <summary>
    /// The failed logins of an address in its failure window
    /// </summary>
    private sealed class LoginAttempts
    {
        /// <summary>
        /// The failures in the window
        /// </summary>
        public int Failures { get; set; }

        /// <summary>
        /// When the window started, in milliseconds of the tick counter
        /// </summary>
        public long WindowStarted { get; init; }

        /// <summary>
        /// Until when the address is locked out, in milliseconds of the tick counter
        /// </summary>
        public long? LockedUntil { get; set; }
    }

    #endregion
}
