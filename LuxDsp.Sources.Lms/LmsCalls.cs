// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The requests of the control to LMS over JSON-RPC, each run with its failures as <see cref="ControlException"/>
/// </summary>
internal sealed class LmsCalls : ServerCalls
{
    #region Constants

    /// <summary>
    /// The items of a page of a list read at most at a time
    /// </summary>
    public const int MaxPage = 200;

    #endregion

    #region Constructor

    /// <summary>
    /// Runs the requests of <paramref name="rpc"/> while the control is in <paramref name="state"/>
    /// </summary>
    /// <param name="rpc">The JSON-RPC interface</param>
    /// <param name="state">The state of the connection of the control</param>
    public LmsCalls(LmsRpcClient rpc, Watch<ControlState> state)
        : base("LMS", state)
    {
        this.Rpc = rpc;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The JSON-RPC interface the requests go through
    /// </summary>
    public LmsRpcClient Rpc { get; }

    #endregion
}
