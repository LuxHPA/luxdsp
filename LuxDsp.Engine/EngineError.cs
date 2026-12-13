using System.Globalization;

namespace LuxDsp.Engine;

/// <summary>
/// How a request to the engine failed, which the API turns into its status
/// </summary>
public enum EngineOutcome
{
    /// <summary>
    /// The request is malformed
    /// </summary>
    BadRequest,

    /// <summary>
    /// The resource does not exist
    /// </summary>
    NotFound,

    /// <summary>
    /// The resource changed or is in use
    /// </summary>
    Conflict,

    /// <summary>
    /// The request is well formed but cannot be applied
    /// </summary>
    Unprocessable,

    /// <summary>
    /// The engine failed; the details are in the log
    /// </summary>
    Internal,
}

/// <summary>
/// A value the client builds the text of a failure or a problem from
/// </summary>
/// <param name="Name">The name of the value, in snake_case</param>
/// <param name="Value">The value, written in the invariant culture</param>
public sealed record ErrorParameter(string Name, object Value);

/// <summary>
/// A failure of a request to the engine: the code the client tells it by and the parameters the client builds its
/// own text from. The failure carries no text: the exception message is the code, for the logs
/// </summary>
public sealed class EngineError : Exception
{
    #region Constructor

    /// <summary>
    /// Creates the failure
    /// </summary>
    /// <param name="outcome">How the request failed</param>
    /// <param name="code">The machine-readable reason</param>
    /// <param name="parameters">The values the client builds its text from: names in snake_case, values written in the invariant culture</param>
    public EngineError(EngineOutcome outcome, string code, params ErrorParameter[] parameters)
        : base(code)
    {
        this.Outcome = outcome;
        this.Code = code;
        this.Parameters = parameters.Length == 0
            ? null
            : parameters.ToDictionary(parameter => parameter.Name, parameter => Convert.ToString(parameter.Value, CultureInfo.InvariantCulture) ?? string.Empty);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A malformed request
    /// </summary>
    public static EngineError BadRequest(params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.BadRequest, "invalid_request", parameters);

    /// <summary>
    /// <paramref name="resource"/> does not exist
    /// </summary>
    /// <param name="resource">The kind of the resource, in snake_case</param>
    public static EngineError NotFound(string resource) => new EngineError(EngineOutcome.NotFound, "not_found", new ErrorParameter("resource", resource));

    /// <summary>
    /// A save against a revision that is no longer the current one
    /// </summary>
    public static EngineError RevisionConflict(params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.Conflict, "revision_conflict", parameters);

    /// <summary>
    /// The resource is in a state that refuses the request
    /// </summary>
    public static EngineError Conflict(string code, params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.Conflict, code, parameters);

    /// <summary>
    /// A well-formed request that cannot be applied
    /// </summary>
    public static EngineError Unprocessable(string code, params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.Unprocessable, code, parameters);

    /// <summary>
    /// A failure of the engine, logged where it happened
    /// </summary>
    public static EngineError Internal() => new EngineError(EngineOutcome.Internal, "internal_error");

    #endregion

    #region Properties

    /// <summary>
    /// How the request failed
    /// </summary>
    public EngineOutcome Outcome { get; }

    /// <summary>
    /// The machine-readable reason
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// The values the client builds its text from; <see langword="null"/> when the code says it all
    /// </summary>
    public IReadOnlyDictionary<string, string>? Parameters { get; }

    #endregion
}
