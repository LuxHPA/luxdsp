// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker;
using LuxHPA.RoonBroker.Api;
using LuxDsp.Control;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// A profile of a Roon Core: the library state, the history and the settings of one listener
/// </summary>
/// <param name="Id">The id of the profile, in hexadecimal</param>
/// <param name="Name">The name of the profile</param>
public sealed record RoonProfile(string Id, string Name);

/// <summary>
/// A connected Roon Core and its session
/// </summary>
/// <param name="Core">The Core</param>
/// <param name="Session">The session, which the caller disposes</param>
internal sealed record RoonConnection(RoonCoreInfo Core, RoonSession Session);

/// <summary>
/// The connection to a Roon Core over its internal protocol: the Core is found by a unicast SOOD query to its host
/// and reached on TCP port 9332
/// </summary>
public static class RoonCore
{
    #region Static fields

    /// <summary>
    /// The longest wait for the Core to answer, connect and push its services
    /// </summary>
    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(10);

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the profiles of the Core at <paramref name="host"/>
    /// </summary>
    /// <param name="host">The host of the Core</param>
    /// <param name="cancellationToken">Cancels the reading</param>
    /// <returns>The profiles, by name</returns>
    /// <exception cref="ControlException">The Core cannot be reached, with the code <c>roon_unreachable</c></exception>
    public static async Task<IReadOnlyList<RoonProfile>> ReadProfilesAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            RoonSession session = (await ConnectAsync(host, cancellationToken)).Session;
            await using (session)
            {
                List<RoonProfile> profiles = new List<RoonProfile>();

                foreach (Profile profile in session.FindAll<Profile>())
                {
                    if (profile.ProfileId is byte[] id && id.Length > 0)
                        profiles.Add(new RoonProfile(Convert.ToHexString(id), profile.Name ?? ""));
                }

                return [.. profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)];
            }
        }
        catch (Exception error)
        {
            if (!IsConnectionFailure(error, cancellationToken))
                throw;

            throw new ControlException(ControlErrorKind.Unavailable, "roon_unreachable", error);
        }
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Connects to the Core at <paramref name="host"/> and waits until it has pushed its services and profiles
    /// </summary>
    /// <param name="host">The host of the Core, a name or an IPv4 address</param>
    /// <param name="cancellationToken">Cancels the connection</param>
    /// <returns>The Core and the session, which the caller disposes</returns>
    internal static async Task<RoonConnection> ConnectAsync(string host, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(s_connectTimeout);
        IPAddress address = await HostAddress.ResolveAsync(host, deadline.Token);
        RoonCoreInfo core = await RoonDiscovery.QueryAsync(address, deadline.Token);
        RoonSession session = await RoonSession.ConnectAsync(core, deadline.Token);
        try
        {
            long version = session.Version;
            while (session.FindAll<Transport>().Count != 1 || session.FindAll<Library>().Count != 1
                   || session.FindAll<Playlists>().Count != 1 || session.FindAll<Radio>().Count != 1
                   || session.FindAll<Profile>().Count == 0)
            {
                version = await session.WaitForChangeAsync(version, deadline.Token);
            }

            return new RoonConnection(core, session);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Whether <paramref name="error"/> is the failure of a session that ended, by the Core or by the control
    /// </summary>
    /// <param name="error">The failure</param>
    /// <returns>Whether the session ended</returns>
    internal static bool IsSessionGone(Exception error) => error is IOException || error is ObjectDisposedException;

    /// <summary>
    /// Whether <paramref name="error"/> is a failure to reach the Core or a broken connection, rather than a cancellation
    /// of <paramref name="cancellationToken"/>
    /// </summary>
    /// <param name="error">The failure</param>
    /// <param name="cancellationToken">The cancellation of the caller</param>
    /// <returns>Whether the Core cannot be reached</returns>
    internal static bool IsConnectionFailure(Exception error, CancellationToken cancellationToken) =>
        IsSessionGone(error)
        || error is SocketException
        || error is InvalidDataException
        || error is ArgumentException
        || error is RoonCallException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    #endregion
}
