// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxHPA.Common.BaseModels;

/// <summary>
/// A failure the client tells by its code and explains with its parameters. The failure carries no text: the exception
/// message is the code, for the logs
/// </summary>
public abstract class CodedError : Exception
{
    #region Constants

    /// <summary>
    /// The code of a malformed request
    /// </summary>
    public const string InvalidRequestCode = "invalid_request";

    /// <summary>
    /// The code of a resource that does not exist
    /// </summary>
    public const string NotFoundCode = "not_found";

    /// <summary>
    /// The code of a save against a revision that is no longer the current one
    /// </summary>
    public const string RevisionConflictCode = "revision_conflict";

    /// <summary>
    /// The code of a failure the details of which are in the log
    /// </summary>
    public const string InternalErrorCode = "internal_error";

    /// <summary>
    /// The parameter that names the kind of a resource that does not exist
    /// </summary>
    public const string ResourceParameter = "resource";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the failure
    /// </summary>
    /// <param name="code">The machine-readable reason</param>
    /// <param name="parameters">The values the client builds its text from, or <see langword="null"/></param>
    protected CodedError(string code, IReadOnlyDictionary<string, string>? parameters)
        : base(code)
    {
        this.Code = code;
        this.Parameters = parameters;
    }

    #endregion

    #region Properties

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
