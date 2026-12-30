// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A login the user approves with a code on another device
/// </summary>
/// <param name="Code">The code</param>
public abstract record StartedLogin(string Code);

/// <summary>
/// The logins with a code of a source: only the one started last goes on
/// </summary>
/// <typeparam name="TLogin">What the source keeps of a login</typeparam>
public sealed class StartedLogins<TLogin> where TLogin : StartedLogin
{
    #region Fields

    /// <summary>
    /// The code of the failure of a login that is no longer there
    /// </summary>
    private readonly string _expired;

    /// <summary>
    /// The login started last
    /// </summary>
    private volatile TLogin? _last;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the logins, none started
    /// </summary>
    /// <param name="expired">The code of the failure of a login that is no longer there</param>
    public StartedLogins(string expired)
    {
        this._expired = expired;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Keeps a login, in place of the one before it
    /// </summary>
    /// <param name="login">The login</param>
    public void Start(TLogin login) => this._last = login;

    /// <summary>
    /// The login of a code
    /// </summary>
    /// <param name="code">The code</param>
    /// <returns>The login</returns>
    /// <exception cref="ApiError">The login is no longer there</exception>
    public TLogin Of(string code) =>
        this._last is TLogin login && login.Code == code ? login : throw ApiError.Unprocessable(this._expired);

    /// <summary>
    /// Forgets a login that is over, unless another one took its place
    /// </summary>
    /// <param name="login">The login</param>
    public void End(TLogin login) => Interlocked.CompareExchange(ref this._last, null, login);

    #endregion
}
