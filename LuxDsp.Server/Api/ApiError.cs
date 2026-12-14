using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using System.Globalization;

namespace LuxDsp.Server.Api;

/// <summary>
/// An API failure, sent as <c>{"error":{"code","params"}}</c> with its status, plus <c>issues</c> when a player's
/// conversion caused it. The failure carries no text: the client builds it from the code and the parameters, and the
/// exception message is the code, for the logs. Handlers and filters throw it; <see cref="ApiErrorMiddleware"/> writes it
/// </summary>
public sealed class ApiError : Exception
{
    #region Constructor

    /// <summary>
    /// Creates a failure
    /// </summary>
    /// <param name="status">The HTTP status</param>
    /// <param name="code">The code the client tells the failure by</param>
    /// <param name="parameters">The values the client builds its text from, in the order the body lists them</param>
    public ApiError(int status, string code, params ErrorParameter[] parameters)
        : this(status, code, parameters.Length == 0
            ? null
            : parameters.ToDictionary(parameter => parameter.Name, parameter => Convert.ToString(parameter.Value, CultureInfo.InvariantCulture) ?? string.Empty))
    {
    }

    /// <summary>
    /// Creates a failure with the parameters already written
    /// </summary>
    /// <param name="status">The HTTP status</param>
    /// <param name="code">The code the client tells the failure by</param>
    /// <param name="parameters">The values the client builds its text from, or <see langword="null"/></param>
    public ApiError(int status, string code, IReadOnlyDictionary<string, string>? parameters)
        : base(code)
    {
        this.Status = status;
        this.Code = code;
        this.Parameters = parameters;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A rejected conversion or assignment, with the issues the client explains
    /// </summary>
    /// <param name="code">The code of the failure</param>
    /// <param name="issues">The issues</param>
    /// <returns>The 422 failure</returns>
    public static ApiError WithIssues(string code, List<Issue> issues) =>
        new ApiError(StatusCodes.Status422UnprocessableEntity, code) { Issues = issues };

    /// <summary>
    /// The 503 of a service that is out of reach
    /// </summary>
    /// <param name="code">The code of the failure</param>
    /// <returns>The 503 failure</returns>
    public static ApiError Unavailable(string code) => new ApiError(StatusCodes.Status503ServiceUnavailable, code);

    /// <summary>
    /// The 400 of a request that cannot be read
    /// </summary>
    /// <param name="parameters">What the client can tell of the request, such as the <c>field</c> that is wrong</param>
    /// <returns>The 400 failure</returns>
    public static ApiError BadRequest(params ErrorParameter[] parameters) =>
        new ApiError(StatusCodes.Status400BadRequest, "invalid_request", parameters);

    /// <summary>
    /// The 400 of a request whose <paramref name="field"/> is wrong
    /// </summary>
    /// <param name="field">The field that is wrong</param>
    /// <returns>The 400 failure</returns>
    public static ApiError BadField(string field) => BadRequest(new ErrorParameter("field", field));

    /// <summary>
    /// The 401 of a request without a valid session
    /// </summary>
    /// <returns>The 401 failure</returns>
    public static ApiError Unauthorized() => new ApiError(StatusCodes.Status401Unauthorized, "unauthorized");

    /// <summary>
    /// The 403 of a refused request
    /// </summary>
    /// <returns>The 403 failure</returns>
    public static ApiError Forbidden() => new ApiError(StatusCodes.Status403Forbidden, "forbidden");

    /// <summary>
    /// The 404 of a resource that does not exist
    /// </summary>
    /// <param name="resource">The kind of the resource, in snake_case</param>
    /// <returns>The 404 failure</returns>
    public static ApiError NotFound(string resource) =>
        new ApiError(StatusCodes.Status404NotFound, "not_found", new ErrorParameter("resource", resource));

    /// <summary>
    /// The 409 of an update that carries a stale revision
    /// </summary>
    /// <returns>The 409 failure</returns>
    public static ApiError Conflict() => new ApiError(StatusCodes.Status409Conflict, "revision_conflict");

    /// <summary>
    /// The 422 of a request that is well formed and cannot be carried out
    /// </summary>
    /// <param name="code">The code of the failure</param>
    /// <param name="parameters">The values the client builds its text from</param>
    /// <returns>The 422 failure</returns>
    public static ApiError Unprocessable(string code, params ErrorParameter[] parameters) =>
        new ApiError(StatusCodes.Status422UnprocessableEntity, code, parameters);

    /// <summary>
    /// The 429 of a login that is refused for now
    /// </summary>
    /// <returns>The 429 failure</returns>
    public static ApiError LoginThrottled() => new ApiError(StatusCodes.Status429TooManyRequests, "login_throttled");

    /// <summary>
    /// The 403 of a login through the proxy while it is closed
    /// </summary>
    /// <returns>The 403 failure</returns>
    public static ApiError RemoteLoginUnavailable() => new ApiError(StatusCodes.Status403Forbidden, "remote_login_unavailable");

    /// <summary>
    /// The 403 of a login through the proxy whose password or code is wrong, the same for either
    /// </summary>
    /// <returns>The 403 failure</returns>
    public static ApiError WrongCredentials() => new ApiError(StatusCodes.Status403Forbidden, "wrong_credentials");

    /// <summary>
    /// The 500 of a failure the server does not explain
    /// </summary>
    /// <returns>The 500 failure</returns>
    public static ApiError Internal() => new ApiError(StatusCodes.Status500InternalServerError, "internal_error");

    #endregion

    #region Properties

    /// <summary>
    /// The HTTP status
    /// </summary>
    public int Status { get; }

    /// <summary>
    /// The code the client tells the failure by
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// The values the client builds its text from; <see langword="null"/> when the code says it all
    /// </summary>
    public IReadOnlyDictionary<string, string>? Parameters { get; }

    /// <summary>
    /// The conversion issues the client explains; empty for the other failures
    /// </summary>
    public List<Issue> Issues { get; private init; } = new List<Issue>();

    #endregion
}
