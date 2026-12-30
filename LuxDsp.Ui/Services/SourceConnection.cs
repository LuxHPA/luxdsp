// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// What is typed of a music server on a host, which stays when another kind on a host is chosen
/// </summary>
public sealed class SourceConnection
{
    #region Properties

    /// <summary>
    /// The host of the music server, as typed
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// The kind of the transport
    /// </summary>
    public string Transport { get; set; } = HostSourceDraft.SlimProtoValue;

    /// <summary>
    /// The SlimProto port of the music server
    /// </summary>
    public int? Port { get; set; }

    /// <summary>
    /// The control of the music server is on
    /// </summary>
    public bool Control { get; set; }

    #endregion
}
