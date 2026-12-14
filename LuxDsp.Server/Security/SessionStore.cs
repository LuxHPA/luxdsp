using LuxDsp.Server.Data;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Server.Security;

/// <summary>
/// The open sessions, keyed by the SHA-256 of their cookie token, and the password hash they were opened under.
/// Every change is written to the sessions file, so that the sessions outlive a restart
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
public sealed class SessionStore
{
    #region Constants

    /// <summary>
    /// The sessions file in the data directory
    /// </summary>
    public const string FileName = "sessions.json";

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the sessions file; a file that is missing or unreadable gives no sessions
    /// </summary>
    /// <param name="path">The path of the sessions file</param>
    /// <param name="logger">The log of the file that cannot be read</param>
    /// <returns>The sessions</returns>
    public static SessionStore Load(string path, ILogger logger)
    {
        SessionStore store;
        try
        {
            store = JsonSerializer.Deserialize(File.ReadAllBytes(path), StoreJsonContext.Relaxed.SessionStore) ?? new SessionStore();
        }
        catch (Exception error)
        {
            if (error is FileNotFoundException || error is DirectoryNotFoundException)
            {
                store = new SessionStore();
            }
            else if (error is IOException || error is UnauthorizedAccessException || error is JsonException)
            {
                logger.LogWarning("no saved session is restored path={Path} error={Error}", path, error.Message);
                store = new SessionStore();
            }
            else
            {
                throw;
            }
        }
        store.Path = path;
        return store;
    }

    /// <summary>
    /// Drops the expired sessions, except those an open connection holds
    /// </summary>
    /// <param name="held">The hashes of the sessions an open connection holds</param>
    /// <returns>Whether any session expired</returns>
    public bool Prune(IReadOnlySet<string> held)
    {
        ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<string> expired = this.Sessions.Where(pair => pair.Value.ExpiresAt <= now && !held.Contains(pair.Key)).Select(pair => pair.Key).ToList();
        foreach (string token in expired)
            this.Sessions.Remove(token);
        return expired.Count > 0;
    }

    /// <summary>
    /// Rewrites the sessions file: a temporary file readable by the owner only, renamed over the sessions file.
    /// The write runs on a thread pool thread; the caller holds the store until it ends, so writes never overlap.
    /// A failure leaves the sessions in memory only
    /// </summary>
    /// <param name="logger">The log of the write that fails</param>
    public Task SaveAsync(ILogger logger) => Task.Run(() =>
    {
        string temporary = this.Path + ".tmp";
        try
        {
            File.Delete(temporary);
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (FileStream file = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(file, this, StoreJsonContext.Relaxed.SessionStore);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, this.Path, overwrite: true);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException))
                throw;
            logger.LogWarning("the sessions could not be saved path={Path} error={Error}", this.Path, error.Message);
        }
    });

    #endregion

    #region Properties

    /// <summary>
    /// The path of the sessions file
    /// </summary>
    [JsonIgnore]
    public string Path { get; private set; } = string.Empty;

    /// <summary>
    /// The hash of the password of the remote access the sessions were opened under
    /// </summary>
    public string? PasswordHash { get; set; }

    /// <summary>
    /// The sessions by the hash of their token
    /// </summary>
    [JsonRequired]
    public Dictionary<string, Session> Sessions { get; init; } = new Dictionary<string, Session>();

    #endregion
}

/// <summary>
/// A session: its CSRF token, when it expires, in Unix seconds, and its kind; a remote session also belongs to the
/// family of the refresh token it was opened with
/// </summary>
/// <param name="CsrfToken">The CSRF token of the session</param>
/// <param name="ExpiresAt">When the session expires, in Unix seconds</param>
/// <param name="Kind">The kind of the session; <see cref="SessionKind.Local"/> when the saved session omits it</param>
/// <param name="FamilyId">The family of the refresh token of a remote session; <see langword="null"/> for a local one</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
public sealed record Session(string CsrfToken, ulong ExpiresAt, SessionKind Kind = SessionKind.Local, string? FamilyId = null);

/// <summary>
/// The kind of a session
/// </summary>
public enum SessionKind
{
    /// <summary>
    /// Opened by a direct request without a password; it counts for direct requests only
    /// </summary>
    Local,

    /// <summary>
    /// Opened through the proxy with the password and the second factor, or with a refresh; it lasts a short time,
    /// renewed at every use
    /// </summary>
    Remote,
}
