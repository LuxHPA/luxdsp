using Microsoft.Extensions.Primitives;
using LuxDsp.Server.Api;
using LuxDsp.Server.Data;
using LuxHPA.Api;
using OtpNet;
using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace LuxDsp.Server.Security;

/// <summary>
/// A valid session: the cookie token, its CSRF token, its kind and the family of a remote session
/// </summary>
/// <param name="Token">The token of the session cookie</param>
/// <param name="CsrfToken">The token the <c>X-CSRF-Token</c> header of a changing request carries</param>
/// <param name="Kind">The kind of the session</param>
/// <param name="FamilyId">The family of the refresh token of a remote session; <see langword="null"/> for a local one</param>
public sealed record AuthenticatedSession(string Token, string CsrfToken, SessionKind Kind, string? FamilyId);

/// <summary>
/// A remote session just opened and the refresh token of its family
/// </summary>
/// <param name="Session">The session</param>
/// <param name="RefreshToken">The refresh token in force</param>
public sealed record RemoteLogin(AuthenticatedSession Session, string RefreshToken);

/// <summary>
/// The authentication. A direct request opens a local session without a password. Through the proxy a login needs the
/// Argon2 password of the remote access and the TOTP code, and opens a remote session that lasts <see cref="RemoteSessionTtlSeconds"/>,
/// renewed at every use, with a refresh token of 30 days that rotates at every refresh. The sessions are saved in the
/// data directory, the password, the families of refresh tokens and the secret of the second factor in SQLite. A
/// session stays open while a connection holds it, and its revocation ends the connection
/// </summary>
public sealed class AuthService
{
    #region Constants

    /// <summary>
    /// The name of the session cookie
    /// </summary>
    private const string SessionCookie = "luxhpa_session";

    /// <summary>
    /// The name of the refresh cookie of a browser
    /// </summary>
    private const string RefreshCookie = "luxhpa_refresh";

    /// <summary>
    /// The only path the refresh cookie is sent to
    /// </summary>
    private const string RefreshPath = "/api/auth/refresh";

    /// <summary>
    /// Failed logins from one client within <see cref="FailureWindowMs"/> before it is locked out for <see cref="LockoutMs"/>
    /// </summary>
    private const int MaxFailures = 5;

    /// <summary>
    /// Wrong passwords, or wrong codes, of all clients that close the login through the proxy until a successful login
    /// or a reopening from the home network
    /// </summary>
    private const int MaxWrongCredentials = 10;

    /// <summary>
    /// The window in which the failures of a client, and those of all clients, count, in milliseconds
    /// </summary>
    private const long FailureWindowMs = 15 * 60 * 1000;

    /// <summary>
    /// How long a client stays locked out, in milliseconds
    /// </summary>
    private const long LockoutMs = 5 * 60 * 1000;

    /// <summary>
    /// Failed logins of all clients within <see cref="FailureWindowMs"/> from which every login holds the password slot
    /// for <see cref="SlowedLoginMs"/> at least
    /// </summary>
    private const int SlowdownFailures = 20;

    /// <summary>
    /// The shortest time a login holds the password slot while the logins are slowed down, in milliseconds
    /// </summary>
    private const int SlowedLoginMs = 1000;

    /// <summary>
    /// Open sessions at most
    /// </summary>
    private const int MaxSessions = 64;

    /// <summary>
    /// Lifetime of the cookie and of a local session from its opening, in seconds
    /// </summary>
    private const long LocalSessionTtlSeconds = 30 * 24 * 60 * 60;

    /// <summary>
    /// Lifetime of a remote session from its last use, in seconds
    /// </summary>
    private const long RemoteSessionTtlSeconds = 30 * 60;

    /// <summary>
    /// The time a use of a remote session waits after the previous renewal before it renews the session again, in seconds
    /// </summary>
    private const long RenewalIntervalSeconds = 60;

    /// <summary>
    /// Lifetime of a refresh token from the last use of its family, in seconds
    /// </summary>
    private const long RefreshTtlSeconds = 30 * 24 * 60 * 60;

    /// <summary>
    /// How long a replaced refresh token is still taken, in seconds
    /// </summary>
    private const long PreviousTokenGraceSeconds = 60;

    /// <summary>
    /// Clients whose failed logins are tracked at most
    /// </summary>
    private const int MaxTrackedClients = 4_096;

    /// <summary>
    /// The longest name of a device, in characters
    /// </summary>
    private const int MaxDeviceName = 100;

    #endregion

    #region Static fields

    /// <summary>
    /// How long a login waits for the password slot
    /// </summary>
    private static readonly TimeSpan s_slotWait = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The open sessions, saved in the data directory
    /// </summary>
    private readonly SessionStore _sessions;

    /// <summary>
    /// The password, the secret of the second factor and the families of refresh tokens
    /// </summary>
    private readonly RemoteAccessStore _remote;

    /// <summary>
    /// Held while the sessions are read or changed, and while they are saved
    /// </summary>
    private readonly SemaphoreSlim _sessionsGate = new SemaphoreSlim(1, 1);

    /// <summary>
    /// Held while a family of refresh tokens is read and rotated, and while the password changes
    /// </summary>
    private readonly SemaphoreSlim _familiesGate = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The sessions open connections hold, by the hash of their token, under <see cref="_holdsGate"/>
    /// </summary>
    private readonly Dictionary<string, Holders> _holds = new Dictionary<string, Holders>();

    /// <summary>
    /// Held while the holds are read or changed
    /// </summary>
    private readonly Lock _holdsGate = new Lock();

    /// <summary>
    /// The failed logins by client, under <see cref="_attemptsGate"/>: an IPv4 address, or the
    /// <see cref="LocalNetworks.Ipv6Network">network</see> of an IPv6 one
    /// </summary>
    private readonly Dictionary<IPAddress, LoginAttempts> _attempts = new Dictionary<IPAddress, LoginAttempts>();

    /// <summary>
    /// When the failed logins of all clients happened, in milliseconds of the tick counter, under
    /// <see cref="_attemptsGate"/>
    /// </summary>
    private readonly Queue<long> _failures = new Queue<long>();

    /// <summary>
    /// Held while the failed logins are read or changed
    /// </summary>
    private readonly Lock _attemptsGate = new Lock();

    /// <summary>
    /// One password verification at a time
    /// </summary>
    private readonly SemaphoreSlim _passwordSlot = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The log of the sessions that cannot be saved and of the refresh tokens used again
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the authentication
    /// </summary>
    /// <param name="sessions">The saved sessions</param>
    /// <param name="remote">The password, the secret of the second factor and the families of refresh tokens</param>
    /// <param name="logger">The log of the sessions that cannot be saved and of the refresh tokens used again</param>
    private AuthService(SessionStore sessions, RemoteAccessStore remote, ILogger logger)
    {
        this._sessions = sessions;
        this._remote = remote;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Keeps the saved sessions that have not expired, provided they were opened under the password of the remote
    /// access the store holds; another password also revokes every family of refresh tokens
    /// </summary>
    /// <param name="sessions">The saved sessions</param>
    /// <param name="remote">The password, the secret of the second factor and the families of refresh tokens</param>
    /// <param name="logger">The log of the sessions that cannot be saved and of the refresh tokens used again</param>
    /// <returns>The authentication</returns>
    public static async Task<AuthService> CreateAsync(SessionStore sessions, RemoteAccessStore remote, ILogger logger)
    {
        string? passwordHash = await remote.PasswordHashAsync();
        if (sessions.PasswordHash != passwordHash)
        {
            sessions.Sessions.Clear();
            sessions.PasswordHash = passwordHash;
            await remote.RevokeAsync(null, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        sessions.Prune(new HashSet<string>());
        await sessions.SaveAsync(logger);
        return new AuthService(sessions, remote, logger);
    }

    /// <summary>
    /// The <c>Cookie</c> value that carries the session <paramref name="token"/>
    /// </summary>
    /// <param name="token">The session token</param>
    /// <returns>The <c>Cookie</c> value</returns>
    public static string SessionCookieValue(string token) => $"{SessionCookie}={token}";

    /// <summary>
    /// The <c>Set-Cookie</c> value that opens the session <paramref name="token"/>; the server decides when the session ends
    /// </summary>
    /// <param name="token">The session token</param>
    /// <param name="secure">Whether the cookie carries the <c>Secure</c> attribute</param>
    /// <returns>The <c>Set-Cookie</c> value</returns>
    public static string SessionCookieHeader(string token, bool secure) =>
        $"{SessionCookieValue(token)}; Path=/; HttpOnly; SameSite=Strict; Max-Age={LocalSessionTtlSeconds}" + (secure ? "; Secure" : "");

    /// <summary>
    /// The <c>Set-Cookie</c> value that removes the session cookie
    /// </summary>
    /// <param name="secure">Whether the cookie carries the <c>Secure</c> attribute</param>
    /// <returns>The <c>Set-Cookie</c> value</returns>
    public static string ClearSessionCookieHeader(bool secure) =>
        $"{SessionCookie}=; Path=/; HttpOnly; SameSite=Strict; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT"
        + (secure ? "; Secure" : "");

    /// <summary>
    /// The <c>Set-Cookie</c> value that gives a browser the refresh token <paramref name="token"/>, sent to the refresh only
    /// </summary>
    /// <param name="token">The refresh token</param>
    /// <returns>The <c>Set-Cookie</c> value</returns>
    public static string RefreshCookieHeader(string token) =>
        $"{RefreshCookie}={token}; Path={RefreshPath}; HttpOnly; Secure; SameSite=Strict; Max-Age={RefreshTtlSeconds}";

    /// <summary>
    /// The <c>Set-Cookie</c> value that removes the refresh cookie
    /// </summary>
    /// <returns>The <c>Set-Cookie</c> value</returns>
    public static string ClearRefreshCookieHeader() =>
        $"{RefreshCookie}=; Path={RefreshPath}; HttpOnly; Secure; SameSite=Strict; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT";

    /// <summary>
    /// The refresh token of the cookie of <paramref name="request"/>
    /// </summary>
    /// <param name="request">The request</param>
    /// <returns>The token, or <see langword="null"/> without the cookie</returns>
    public static string? RefreshCookieToken(HttpRequest request) => CookieValue(request, RefreshCookie);

    /// <summary>
    /// Opens a local session for a direct request, which needs no password
    /// </summary>
    /// <returns>The session opened</returns>
    public Task<AuthenticatedSession> OpenLocalAsync() => this.OpenSessionAsync(SessionKind.Local, null);

    /// <summary>
    /// Verifies the password and the code of the second factor of a login through the proxy together, then opens a
    /// remote session in a new family of refresh tokens. A wrong password, a missing or wrong code, or both, get the
    /// same error; each counts as a failure of the client and among the wrong passwords and codes of all clients,
    /// whose <see cref="MaxWrongCredentials"/>th closes the login until a successful login or a reopening from the home
    /// network clears them. One verification runs at a time, and a login waits <see cref="s_slotWait"/> at most for
    /// its turn
    /// </summary>
    /// <param name="address">The address of the client</param>
    /// <param name="request">The login</param>
    /// <param name="deviceName">The name of the device the family belongs to</param>
    /// <returns>The session opened and its refresh token</returns>
    /// <exception cref="ApiError">
    /// 403 <c>remote_login_unavailable</c> without a password or a second factor or while the login is closed,
    /// <c>wrong_credentials</c>; 429 while the client is locked out or the slot stays taken
    /// </exception>
    public async Task<RemoteLogin> LoginRemoteAsync(IPAddress address, LoginRequest request, string deviceName)
    {
        string? hash = await this._remote.PasswordHashAsync();
        byte[]? secret = await this._remote.TotpSecretAsync();
        if (hash is null || secret is null || await this._remote.FailuresReachAsync(MaxWrongCredentials))
            throw ApiError.RemoteLoginUnavailable();

        // An IPv6 client counts its failures for the whole network it takes its addresses from
        IPAddress client = LocalNetworks.Canonical(address);
        if (client.AddressFamily == AddressFamily.InterNetworkV6)
            client = LocalNetworks.Ipv6Network(client);
        this.CheckLockout(client);
        if (!await this._passwordSlot.WaitAsync(s_slotWait))
            throw ApiError.LoginThrottled();

        long started = Environment.TickCount64;
        bool slowed = false;
        try
        {
            // The failures of the logins this one waited for may have locked the client out or closed the login
            if (await this._remote.FailuresReachAsync(MaxWrongCredentials))
                throw ApiError.RemoteLoginUnavailable();
            this.CheckLockout(client);
            slowed = this.Slowed(started);
            bool passwordMatches = await Task.Run(() => PasswordHash.Matches(hash, request.Password));
            long step = 0;
            bool codeMatches = request.Totp is not null && VerifyTotp(secret, request.Totp, out step);
            // The step of a code is used up only by a login whose password matches too
            if (passwordMatches && codeMatches)
                codeMatches = await this._remote.UseTotpStepAsync(step);
            if (!passwordMatches || !codeMatches)
            {
                this.RecordFailure(client);
                await this._remote.CountFailureAsync(!passwordMatches, !codeMatches);
                throw ApiError.WrongCredentials();
            }
            lock (this._attemptsGate)
                this._attempts.Remove(client);
            await this._remote.ClearFailuresAsync();
        }
        finally
        {
            if (slowed)
            {
                long held = Environment.TickCount64 - started;
                if (held < SlowedLoginMs)
                    await Task.Delay((int)(SlowedLoginMs - held));
            }
            this._passwordSlot.Release();
        }

        string familyId = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        string refreshToken = familyId + "." + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        string name = deviceName.Length > MaxDeviceName ? deviceName.Substring(0, MaxDeviceName) : deviceName;
        await this._familiesGate.WaitAsync();
        try
        {
            // A password changed during the verification revoked the devices: the login does not outlive it
            if (await this._remote.PasswordHashAsync() != hash)
                throw ApiError.WrongCredentials();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await this._remote.PruneAsync(now - RefreshTtlSeconds);
            await this._remote.CreateFamilyAsync(familyId, name, address.ToString(), TokenHash(refreshToken), now);
            return new RemoteLogin(await this.OpenSessionAsync(SessionKind.Remote, familyId), refreshToken);
        }
        finally
        {
            this._familiesGate.Release();
        }
    }

    /// <summary>
    /// Opens a remote session with a refresh token and replaces the token. The token in force, or the one it replaced
    /// within <see cref="PreviousTokenGraceSeconds"/>, is taken; any other token of the family revokes the family
    /// </summary>
    /// <param name="token">The refresh token</param>
    /// <param name="address">The address of the client</param>
    /// <returns>The session opened and the new refresh token</returns>
    /// <exception cref="ApiError">401 for a token that is not taken</exception>
    public async Task<RemoteLogin> RefreshAsync(string token, IPAddress address)
    {
        int dot = token.IndexOf('.');
        if (dot <= 0)
            throw ApiError.Unauthorized();
        string familyId = token.Substring(0, dot);
        string newToken = familyId + "." + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

        await this._familiesGate.WaitAsync();
        try
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            TokenFamily? family = await this._remote.FamilyAsync(familyId);
            if (family is null || family.RevokedAt is not null || family.LastUsedAt + RefreshTtlSeconds <= now)
                throw ApiError.Unauthorized();

            byte[] presented = Encoding.ASCII.GetBytes(TokenHash(token));
            bool current = CryptographicOperations.FixedTimeEquals(presented, Encoding.ASCII.GetBytes(family.CurrentHash));
            bool previous = family.PreviousHash is not null && family.PreviousValidUntil >= now
                && CryptographicOperations.FixedTimeEquals(presented, Encoding.ASCII.GetBytes(family.PreviousHash));
            if (!current && !previous)
            {
                this._logger.LogWarning("a refresh token was used again; its device is revoked address={Address}", address);
                await this.RevokeFamiliesAsync(familyId);
                throw ApiError.Unauthorized();
            }
            await this._remote.RotateAsync(familyId, TokenHash(newToken), family.CurrentHash, now + PreviousTokenGraceSeconds, address.ToString(), now);
            return new RemoteLogin(await this.OpenSessionAsync(SessionKind.Remote, familyId), newToken);
        }
        finally
        {
            this._familiesGate.Release();
        }
    }

    /// <summary>
    /// The session of the request's cookie that counts for its origin: a local session counts for a direct request
    /// only. A remote session is renewed by the use. The session is looked up once per request, and every later call
    /// of the same request takes that lookup
    /// </summary>
    /// <param name="request">The request</param>
    /// <returns>The session, or <see langword="null"/> without one</returns>
    public Task<AuthenticatedSession?> FindSessionAsync(HttpRequest request)
    {
        SessionLookup? lookup = request.HttpContext.Features.Get<SessionLookup>();
        if (lookup is null)
        {
            lookup = new SessionLookup(this.LookUpSessionAsync(request));
            request.HttpContext.Features.Set(lookup);
        }
        return lookup.Session;
    }

    /// <summary>
    /// The session of the request's cookie that counts for its origin; 401 without one
    /// </summary>
    /// <param name="request">The request</param>
    /// <returns>The session</returns>
    public async Task<AuthenticatedSession> RequireSessionAsync(HttpRequest request) =>
        await this.FindSessionAsync(request) ?? throw ApiError.Unauthorized();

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
    /// Closes <paramref name="session"/>; a remote session also revokes its family, with its refresh token and its
    /// other sessions
    /// </summary>
    /// <param name="session">The session</param>
    public async Task LogoutAsync(AuthenticatedSession session)
    {
        if (session.FamilyId is not null)
        {
            await this.RevokeDevicesAsync(session.FamilyId);
            return;
        }
        string hash = TokenHash(session.Token);
        await this._sessionsGate.WaitAsync();
        try
        {
            if (this._sessions.Sessions.Remove(hash))
                await this._sessions.SaveAsync(this._logger);
        }
        finally
        {
            this._sessionsGate.Release();
        }
        this.EndHolds([hash]);
    }

    /// <summary>
    /// Whether the session <paramref name="token"/> is still open: a session an open connection holds stays open
    /// until it is revoked
    /// </summary>
    /// <param name="token">The session token</param>
    /// <returns>Whether the session is open</returns>
    public async Task<bool> IsValidTokenAsync(string token)
    {
        await this._sessionsGate.WaitAsync();
        try
        {
            if (this._sessions.Prune(this.HeldSessions()))
                await this._sessions.SaveAsync(this._logger);
            return this._sessions.Sessions.ContainsKey(TokenHash(token));
        }
        finally
        {
            this._sessionsGate.Release();
        }
    }

    /// <summary>
    /// Holds <paramref name="session"/> for an open connection: it does not expire until the hold is disposed, and
    /// <see cref="SessionHold.Revoked"/> is cancelled when it is revoked
    /// </summary>
    /// <param name="session">The session</param>
    /// <returns>The hold, or <see langword="null"/> when the session is no longer open</returns>
    public async Task<SessionHold?> HoldAsync(AuthenticatedSession session)
    {
        string hash = TokenHash(session.Token);
        await this._sessionsGate.WaitAsync();
        try
        {
            if (!this._sessions.Sessions.ContainsKey(hash))
                return null;
            lock (this._holdsGate)
            {
                if (!this._holds.TryGetValue(hash, out Holders? holders))
                {
                    holders = new Holders();
                    this._holds[hash] = holders;
                }
                holders.Count++;
                return new SessionHold(this, hash, holders.Revoked.Token);
            }
        }
        finally
        {
            this._sessionsGate.Release();
        }
    }

    /// <summary>
    /// Whether a login through the proxy is possible, and the devices that keep a refresh token
    /// </summary>
    /// <returns>The access through the proxy</returns>
    public async Task<RemoteAccess> RemoteAccessAsync()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new RemoteAccess(
            await this._remote.PasswordHashAsync() is not null,
            await this._remote.TotpSecretAsync() is not null,
            await this._remote.DevicesAsync(now - RefreshTtlSeconds),
            await this._remote.FailuresReachAsync(MaxWrongCredentials));
    }

    /// <summary>
    /// Reopens the login through the proxy: the wrong passwords and codes of all clients count again from zero
    /// </summary>
    public Task ReopenRemoteLoginAsync() => this._remote.ClearFailuresAsync();

    /// <summary>
    /// Sets the password of the remote access, which signs out every device: their families are revoked and the
    /// sessions of the home network are kept
    /// </summary>
    /// <param name="password">The new password</param>
    /// <exception cref="ApiError">400 for an empty password</exception>
    public async Task SetPasswordAsync(string password)
    {
        if (string.IsNullOrEmpty(password))
            throw ApiError.BadField("password");
        string hash = await Task.Run(() => PasswordHash.Create(password));
        await this._familiesGate.WaitAsync();
        try
        {
            await this._remote.SavePasswordHashAsync(hash);
            await this._sessionsGate.WaitAsync();
            try
            {
                this._sessions.PasswordHash = hash;
                await this._sessions.SaveAsync(this._logger);
            }
            finally
            {
                this._sessionsGate.Release();
            }
            await this.RevokeFamiliesAsync(null);
        }
        finally
        {
            this._familiesGate.Release();
        }
    }

    /// <summary>
    /// Sets <paramref name="secret"/> as the secret of the second factor once <paramref name="code"/> confirms it
    /// </summary>
    /// <param name="secret">The secret of 20 bytes, in Base32</param>
    /// <param name="code">The code of the authenticator</param>
    /// <exception cref="ApiError">400 for a secret that is not 20 bytes in Base32; 422 <c>wrong_totp</c> for a code that does not match</exception>
    public async Task EnableTotpAsync(string secret, string code)
    {
        byte[] bytes;
        try
        {
            bytes = Base32Encoding.ToBytes(secret);
        }
        catch (ArgumentException)
        {
            throw ApiError.BadField("secret");
        }
        if (bytes.Length != 20)
            throw ApiError.BadField("secret");
        if (!VerifyTotp(bytes, code, out long step))
            throw ApiError.Unprocessable("wrong_totp");
        await this._remote.SaveTotpAsync(bytes, step);
    }

    /// <summary>
    /// Removes the second factor: no login through the proxy is possible until a new one is set
    /// </summary>
    public Task DisableTotpAsync() => this._remote.DeleteTotpAsync();

    /// <summary>
    /// Revokes the family of a device, or of all devices, with its refresh token and its sessions
    /// </summary>
    /// <param name="familyId">The family; <see langword="null"/> for all</param>
    /// <returns>Whether a family was revoked</returns>
    public async Task<bool> RevokeDevicesAsync(string? familyId)
    {
        await this._familiesGate.WaitAsync();
        try
        {
            return await this.RevokeFamiliesAsync(familyId);
        }
        finally
        {
            this._familiesGate.Release();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The value of the cookie <paramref name="name"/> of <paramref name="request"/>
    /// </summary>
    /// <param name="request">The request</param>
    /// <param name="name">The name of the cookie</param>
    /// <returns>The first value, or <see langword="null"/> without the cookie</returns>
    private static string? CookieValue(HttpRequest request, string name)
    {
        foreach (string? header in request.Headers.Cookie)
        {
            foreach (string pair in (header ?? string.Empty).Split(';'))
            {
                string[] fields = pair.Trim().Split('=', 2);
                if (fields.Length == 2 && fields[0] == name)
                    return fields[1];
            }
        }
        return null;
    }

    /// <summary>
    /// The session of the request's cookie that counts for its origin, read from the open sessions
    /// </summary>
    /// <param name="request">The request</param>
    /// <returns>The session, or <see langword="null"/> without one</returns>
    private async Task<AuthenticatedSession?> LookUpSessionAsync(HttpRequest request)
    {
        string? token = CookieValue(request, SessionCookie);
        if (token is null)
            return null;

        RequestOrigin origin = request.HttpContext.Origin();
        string hash = TokenHash(token);
        Session? session;
        bool renewed = false;
        await this._sessionsGate.WaitAsync();
        try
        {
            bool changed = this._sessions.Prune(this.HeldSessions());
            if (this._sessions.Sessions.TryGetValue(hash, out session))
            {
                if (session.Kind == SessionKind.Local && origin == RequestOrigin.Proxy)
                    return null;
                ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (session.Kind == SessionKind.Remote && session.ExpiresAt <= now + RemoteSessionTtlSeconds - RenewalIntervalSeconds)
                {
                    session = session with { ExpiresAt = now + RemoteSessionTtlSeconds };
                    this._sessions.Sessions[hash] = session;
                    changed = true;
                    renewed = true;
                }
            }
            if (changed)
                await this._sessions.SaveAsync(this._logger);
        }
        finally
        {
            this._sessionsGate.Release();
        }
        if (session is null)
            return null;

        // The calls of a circuit come from this server: the address of the device stays the last one seen
        if (renewed)
        {
            string? address = request.Headers.ContainsKey(CircuitSecret.SecretHeader) ? null : request.HttpContext.Connection.RemoteIpAddress?.ToString();
            await this._remote.TouchAsync(session.FamilyId!, address, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        return new AuthenticatedSession(token, session.CsrfToken, session.Kind, session.FamilyId);
    }

    /// <summary>
    /// The hashes of the sessions that open connections hold
    /// </summary>
    /// <returns>A copy of the hashes</returns>
    private HashSet<string> HeldSessions()
    {
        lock (this._holdsGate)
            return this._holds.Keys.ToHashSet();
    }

    /// <summary>
    /// Whether <paramref name="code"/> is a code of six digits of <paramref name="secret"/>, in the current step or in
    /// the one before or after it
    /// </summary>
    /// <param name="secret">The secret of the second factor</param>
    /// <param name="code">The code of the authenticator</param>
    /// <param name="step">The step the code belongs to</param>
    /// <returns>Whether the code matches</returns>
    private static bool VerifyTotp(byte[] secret, string code, out long step)
    {
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            step = 0;
            return false;
        }
        return new Totp(secret).VerifyTotp(code, out step, new VerificationWindow(1, 1));
    }

    /// <summary>
    /// Refuses a login from <paramref name="client"/> while it is locked out
    /// </summary>
    /// <param name="client">The client, as <see cref="_attempts"/> keys it</param>
    private void CheckLockout(IPAddress client)
    {
        lock (this._attemptsGate)
        {
            long now = Environment.TickCount64;
            this.RetainCurrentAttempts(now);
            if (this._attempts.GetValueOrDefault(client)?.LockedUntil > now)
                throw ApiError.LoginThrottled();
        }
    }

    /// <summary>
    /// Whether the logins are slowed down at <paramref name="now"/>: the failures of all clients in the window reach
    /// <see cref="SlowdownFailures"/>
    /// </summary>
    /// <param name="now">The time of the check, in milliseconds of the tick counter</param>
    /// <returns>Whether the logins are slowed down</returns>
    private bool Slowed(long now)
    {
        lock (this._attemptsGate)
        {
            this.RetainCurrentAttempts(now);
            return this._failures.Count >= SlowdownFailures;
        }
    }

    /// <summary>
    /// Counts a failure of <paramref name="client"/> in its window, which locks it out at the
    /// <see cref="MaxFailures"/>th, and among the failures of all clients. Past <see cref="MaxTrackedClients"/>, the
    /// client whose window started first is forgotten
    /// </summary>
    /// <param name="client">The client, as <see cref="_attempts"/> keys it</param>
    private void RecordFailure(IPAddress client)
    {
        lock (this._attemptsGate)
        {
            long now = Environment.TickCount64;
            this.RetainCurrentAttempts(now);
            this._failures.Enqueue(now);
            if (this._attempts.Count >= MaxTrackedClients && !this._attempts.ContainsKey(client))
                this._attempts.Remove(this._attempts.MinBy(pair => pair.Value.WindowStarted).Key);
            if (!this._attempts.TryGetValue(client, out LoginAttempts? attempts) || now - attempts.WindowStarted > FailureWindowMs)
            {
                attempts = new LoginAttempts { WindowStarted = now };
                this._attempts[client] = attempts;
            }
            attempts.Failures++;
            if (attempts.Failures >= MaxFailures)
                attempts.LockedUntil = now + LockoutMs;
        }
    }

    /// <summary>
    /// Keeps the clients within their failure window or still locked out at <paramref name="now"/>, and the failures of
    /// all clients within the window
    /// </summary>
    /// <param name="now">The time of the check, in milliseconds of the tick counter</param>
    private void RetainCurrentAttempts(long now)
    {
        foreach ((IPAddress client, LoginAttempts attempts) in this._attempts.ToList())
        {
            if (now - attempts.WindowStarted > FailureWindowMs && !(attempts.LockedUntil > now))
                this._attempts.Remove(client);
        }
        while (this._failures.Count > 0 && now - this._failures.Peek() > FailureWindowMs)
            this._failures.Dequeue();
    }

    /// <summary>
    /// Opens and saves a session of <paramref name="kind"/>, evicting the one closest to expiry that no connection holds
    /// beyond <see cref="MaxSessions"/>
    /// </summary>
    /// <param name="kind">The kind of the session</param>
    /// <param name="familyId">The family of a remote session; <see langword="null"/> for a local one</param>
    /// <returns>The session opened</returns>
    private async Task<AuthenticatedSession> OpenSessionAsync(SessionKind kind, string? familyId)
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        string csrfToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        long ttl = kind == SessionKind.Local ? LocalSessionTtlSeconds : RemoteSessionTtlSeconds;
        await this._sessionsGate.WaitAsync();
        try
        {
            HashSet<string> held = this.HeldSessions();
            this._sessions.Prune(held);
            List<KeyValuePair<string, Session>> evictable = this._sessions.Sessions.Where(pair => !held.Contains(pair.Key)).ToList();
            if (this._sessions.Sessions.Count >= MaxSessions && evictable.Count > 0)
                this._sessions.Sessions.Remove(evictable.MinBy(pair => pair.Value.ExpiresAt).Key);
            this._sessions.Sessions[TokenHash(token)] =
                new Session(csrfToken, (ulong)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ttl), kind, familyId);
            await this._sessions.SaveAsync(this._logger);
        }
        finally
        {
            this._sessionsGate.Release();
        }
        return new AuthenticatedSession(token, csrfToken, kind, familyId);
    }

    /// <summary>
    /// Revokes the family <paramref name="familyId"/>, or all of them, and closes their sessions, ending the
    /// connections that hold them. The caller holds <see cref="_familiesGate"/>
    /// </summary>
    /// <param name="familyId">The family; <see langword="null"/> for all</param>
    /// <returns>Whether a family was revoked</returns>
    private async Task<bool> RevokeFamiliesAsync(string? familyId)
    {
        HashSet<string> revoked = (await this._remote.RevokeAsync(familyId, DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ToHashSet();
        List<string> closed;
        await this._sessionsGate.WaitAsync();
        try
        {
            closed = this._sessions.Sessions
                .Where(pair => pair.Value.FamilyId is not null && (familyId is null || pair.Value.FamilyId == familyId))
                .Select(pair => pair.Key)
                .ToList();
            foreach (string hash in closed)
                this._sessions.Sessions.Remove(hash);
            if (closed.Count > 0)
                await this._sessions.SaveAsync(this._logger);
        }
        finally
        {
            this._sessionsGate.Release();
        }
        this.EndHolds(closed);
        return revoked.Count > 0;
    }

    /// <summary>
    /// Tells the connections that hold the sessions <paramref name="hashes"/> that they were revoked
    /// </summary>
    /// <param name="hashes">The hashes of the sessions closed</param>
    private void EndHolds(IEnumerable<string> hashes)
    {
        List<CancellationTokenSource> ended = new List<CancellationTokenSource>();
        lock (this._holdsGate)
        {
            foreach (string hash in hashes)
            {
                if (this._holds.TryGetValue(hash, out Holders? holders))
                    ended.Add(holders.Revoked);
            }
        }
        foreach (CancellationTokenSource revoked in ended)
            revoked.Cancel();
    }

    /// <summary>
    /// Ends a hold of the session <paramref name="hash"/>; the last one lets the session expire again. The source of
    /// the revocation stays usable after the hold ends, a plain source the collector frees, so a revocation that runs
    /// meanwhile still cancels it
    /// </summary>
    /// <param name="hash">The hash of the session</param>
    private void Release(string hash)
    {
        lock (this._holdsGate)
        {
            Holders holders = this._holds[hash];
            holders.Count--;
            if (holders.Count == 0)
                this._holds.Remove(hash);
        }
    }

    /// <summary>
    /// The key of a session and the stored form of a refresh token: only the hash of a token is stored
    /// </summary>
    /// <param name="token">The token</param>
    /// <returns>The SHA-256 of the token, in lower-case hexadecimal</returns>
    private static string TokenHash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    #endregion

    #region Nested classes

    /// <summary>
    /// The failed logins of a client in its failure window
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
        /// Until when the client is locked out, in milliseconds of the tick counter
        /// </summary>
        public long? LockedUntil { get; set; }
    }

    /// <summary>
    /// The lookup of the session of a request, kept among its features
    /// </summary>
    /// <param name="Session">The session found, or <see langword="null"/> without one</param>
    private sealed record SessionLookup(Task<AuthenticatedSession?> Session);

    /// <summary>
    /// The holds of a session
    /// </summary>
    private sealed class Holders
    {
        /// <summary>
        /// The open connections that hold the session
        /// </summary>
        public int Count { get; set; }

        /// <summary>
        /// Cancelled when the session is revoked
        /// </summary>
        public CancellationTokenSource Revoked { get; } = new CancellationTokenSource();
    }

    /// <summary>
    /// A hold of a session by an open connection
    /// </summary>
    public sealed class SessionHold : IDisposable
    {
        /// <summary>
        /// The authentication that keeps the hold
        /// </summary>
        private readonly AuthService _owner;

        /// <summary>
        /// The hash of the session
        /// </summary>
        private readonly string _hash;

        /// <summary>
        /// The hold was disposed
        /// </summary>
        private bool _released;

        /// <summary>
        /// Creates the hold
        /// </summary>
        /// <param name="owner">The authentication that keeps the hold</param>
        /// <param name="hash">The hash of the session</param>
        /// <param name="revoked">Cancelled when the session is revoked</param>
        public SessionHold(AuthService owner, string hash, CancellationToken revoked)
        {
            this._owner = owner;
            this._hash = hash;
            this.Revoked = revoked;
        }

        /// <summary>
        /// Cancelled when the session is revoked
        /// </summary>
        public CancellationToken Revoked { get; }

        /// <summary>
        /// Ends the hold
        /// </summary>
        public void Dispose()
        {
            if (this._released)
                return;
            this._released = true;
            this._owner.Release(this._hash);
        }
    }

    #endregion
}
