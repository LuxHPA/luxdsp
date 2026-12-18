// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// The state of the control of the music server
/// </summary>
public enum ControlState
{
    /// <summary>
    /// No control: the source plays without one
    /// </summary>
    None,

    /// <summary>
    /// Connected to the music server
    /// </summary>
    Connected,

    /// <summary>
    /// The music server refused the credentials
    /// </summary>
    CredentialsRejected,

    /// <summary>
    /// The music server cannot be reached, or the connection broke
    /// </summary>
    Unreachable,
}
