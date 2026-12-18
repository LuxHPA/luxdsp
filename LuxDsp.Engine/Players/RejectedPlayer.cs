// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Globalization;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The side that is updated so that player and server speak the same protocol version
/// </summary>
public enum ProtocolUpdate
{
    /// <summary>
    /// LuxPlayer: it speaks an older protocol than the server, or sends no version
    /// </summary>
    Player,

    /// <summary>
    /// LuxDroid, the player of an Android phone: it speaks an older protocol than the server, or sends no version
    /// </summary>
    App,

    /// <summary>
    /// LuxDSP: the player speaks a newer protocol than the server
    /// </summary>
    Server,
}

/// <summary>
/// A player refused for its protocol version, kept until it connects with the version of the server
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Name">The name the player declares, or its id when its <c>hello</c> carries no valid name</param>
/// <param name="Version">The release version of the player program; null when the <c>hello</c> carries none</param>
/// <param name="PlayerProtocolVersion">The protocol version of the player; <see langword="null"/> when it sends none</param>
/// <param name="ServerProtocolVersion">The protocol version of the server</param>
/// <param name="Update">The side to update</param>
/// <param name="Reason">The reason the player receives in <c>Reject</c>, which the log also shows</param>
public sealed record RejectedPlayer(
    string Id,
    string Name,
    string? Version,
    uint? PlayerProtocolVersion,
    uint ServerProtocolVersion,
    ProtocolUpdate Update,
    string Reason)
{
    #region Internal methods

    /// <summary>
    /// The refusal of the player of <paramref name="hello"/>, whose protocol version differs from the server's or is
    /// missing: an older or missing version updates the player, LuxDroid on Android and LuxPlayer elsewhere, a newer
    /// one LuxDSP
    /// </summary>
    /// <param name="hello">What the <c>hello</c> tells of the player</param>
    /// <returns>The refused player; its id is empty when the <c>hello</c> carries no valid one</returns>
    internal static RejectedPlayer Of(HelloPreview hello)
    {
        string program = hello.Os == "android" ? "LuxDroid" : "LuxPlayer";
        string player = hello.ProtocolVersion.HasValue ? hello.ProtocolVersion.Value.ToString(CultureInfo.InvariantCulture) : "none";
        ProtocolUpdate update = hello.ProtocolVersion > ProtocolVersion.Current ? ProtocolUpdate.Server
            : program == "LuxDroid" ? ProtocolUpdate.App
            : ProtocolUpdate.Player;
        string reason = string.Create(
            CultureInfo.InvariantCulture,
            $"Update {(update == ProtocolUpdate.Server ? "LuxDSP" : program)}: {program} protocol version {player}, LuxDSP protocol version {ProtocolVersion.Current}");
        string id = hello.PlayerId ?? string.Empty;

        return new RejectedPlayer(id, hello.Name ?? id, hello.Version, hello.ProtocolVersion, ProtocolVersion.Current, update, reason);
    }

    #endregion
}
