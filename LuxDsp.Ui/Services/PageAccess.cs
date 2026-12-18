// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// Who may open a page; a page without <see cref="PageAccessAttribute"/> is <see cref="Session"/>
/// </summary>
public enum PageAccess
{
    /// <summary>
    /// A session with the first-start procedure completed; otherwise the login, or the first start
    /// </summary>
    Session,

    /// <summary>
    /// A session with the first-start procedure still to complete; otherwise the players, or the login
    /// </summary>
    Setup,

    /// <summary>
    /// No session; otherwise the first start, or the players
    /// </summary>
    SignedOut,
}

/// <summary>
/// Declares who may open a page; the router sends everyone else where <see cref="PageAccess"/> says
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PageAccessAttribute : Attribute
{
    #region Constructor

    /// <summary>
    /// Declares who may open the page
    /// </summary>
    /// <param name="access">Who may open the page</param>
    public PageAccessAttribute(PageAccess access)
    {
        this.Access = access;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Who may open the page
    /// </summary>
    public PageAccess Access { get; }

    #endregion
}
