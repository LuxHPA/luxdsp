// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The state of the connection of <see cref="LmsCometdClient"/>
/// </summary>
public enum LmsConnectionState
{
    /// <summary>
    /// Connected and subscribed
    /// </summary>
    Connected,

    /// <summary>
    /// LMS refused the credentials (401)
    /// </summary>
    CredentialsRejected,

    /// <summary>
    /// LMS cannot be reached, or the connection broke
    /// </summary>
    Unreachable,
}
