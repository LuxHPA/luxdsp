// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.BaseModels;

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
/// A failure of a request to the engine, with how it failed
/// </summary>
public sealed class EngineError : CodedError
{
    #region Constructor

    /// <summary>
    /// Creates the failure
    /// </summary>
    /// <param name="outcome">How the request failed</param>
    /// <param name="code">The machine-readable reason</param>
    /// <param name="parameters">The values the client builds its text from: names in snake_case, values written in the invariant culture</param>
    public EngineError(EngineOutcome outcome, string code, params ErrorParameter[] parameters)
        : base(code, ErrorParameter.Write(parameters))
    {
        this.Outcome = outcome;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A malformed request
    /// </summary>
    /// <param name="parameters">The values the client builds its text from</param>
    /// <returns>The failure</returns>
    public static EngineError BadRequest(params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.BadRequest, InvalidRequestCode, parameters);

    /// <summary>
    /// <paramref name="resource"/> does not exist
    /// </summary>
    /// <param name="resource">The kind of the resource, in snake_case</param>
    /// <returns>The failure</returns>
    public static EngineError NotFound(string resource) => new EngineError(EngineOutcome.NotFound, NotFoundCode, new ErrorParameter(ResourceParameter, resource));

    /// <summary>
    /// A save against a revision that is no longer the current one
    /// </summary>
    /// <param name="parameters">The values the client builds its text from</param>
    /// <returns>The failure</returns>
    public static EngineError RevisionConflict(params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.Conflict, RevisionConflictCode, parameters);

    /// <summary>
    /// The resource is in a state that refuses the request
    /// </summary>
    /// <param name="code">The machine-readable reason</param>
    /// <param name="parameters">The values the client builds its text from</param>
    /// <returns>The failure</returns>
    public static EngineError Conflict(string code, params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.Conflict, code, parameters);

    /// <summary>
    /// A well-formed request that cannot be applied
    /// </summary>
    /// <param name="code">The machine-readable reason</param>
    /// <param name="parameters">The values the client builds its text from</param>
    /// <returns>The failure</returns>
    public static EngineError Unprocessable(string code, params ErrorParameter[] parameters) =>
        new EngineError(EngineOutcome.Unprocessable, code, parameters);

    /// <summary>
    /// A failure of the engine, logged where it happened
    /// </summary>
    /// <returns>The failure</returns>
    public static EngineError Internal() => new EngineError(EngineOutcome.Internal, InternalErrorCode);

    #endregion

    #region Properties

    /// <summary>
    /// How the request failed
    /// </summary>
    public EngineOutcome Outcome { get; }

    #endregion
}
