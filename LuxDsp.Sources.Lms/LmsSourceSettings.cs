// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms;

/// <summary>
/// Lyrion Music Server, as the settings store it
/// </summary>
/// <param name="Host">The host of the server, a name or an IP address</param>
/// <param name="Transport">The stream transport, SlimProto</param>
/// <param name="Control">
/// The control of the server, which takes the volumes the players take on their devices; without it the players follow
/// the volume of the server one way
/// </param>
public sealed record LmsSourceSettings(string Host, TransportSettings Transport, LmsControlSettings? Control) : SourceSettings
{
    /// <inheritdoc/>
    public override string Kind => LmsSourceProvider.SourceKind;
}

/// <summary>
/// The control of LMS through the JSON-RPC and Cometd interfaces of its web server, on the host of the source; the same
/// port and credentials take the volumes of the players
/// </summary>
/// <param name="Port">The TCP port of the web server, 9000 on a default LMS</param>
/// <param name="Credentials">The user and password, when the password protection of LMS is on</param>
public sealed record LmsControlSettings(ushort Port, Credentials? Credentials);
