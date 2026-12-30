// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Roon;

/// <summary>
/// Roon, as the settings store it
/// </summary>
/// <param name="Host">The host of the Core, a name or an IP address</param>
/// <param name="Transport">The stream transport, SlimProto or RAAT</param>
/// <param name="Control">
/// The control of the Core, which takes the volumes the players take on their devices; without it the players follow
/// the volume of Roon one way
/// </param>
public sealed record RoonSourceSettings(string Host, TransportSettings Transport, RoonControlSettings? Control) : SourceSettings
{
    /// <inheritdoc/>
    public override string Kind => RoonSourceProvider.SourceKind;
}

/// <summary>
/// The control of Roon through the internal protocol of its Core, on TCP port 9332, the Core found by a unicast SOOD
/// query to the host of the source
/// </summary>
/// <param name="ProfileId">The id of the Roon profile the library, the search and the playback belong to, in hexadecimal</param>
public sealed record RoonControlSettings(string ProfileId);
