// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// The address of a music server in its settings: <c>http</c> or <c>https</c>, with its port and the path a proxy
/// serves it under
/// </summary>
public static class ServerAddress
{
    #region Public methods

    /// <summary>
    /// Why an address is not one of a music server
    /// </summary>
    /// <param name="address">The address</param>
    /// <returns>The problem; <see langword="null"/> without one</returns>
    public static string? Problem(Uri address)
    {
        if (!address.IsAbsoluteUri || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
            return "source.address must be an http or https address";
        if (address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
            return "source.address must have no user, query or fragment";

        return null;
    }

    /// <summary>
    /// The address the paths of the interface of a server are under
    /// </summary>
    /// <param name="address">The address of the server</param>
    /// <param name="path">The path of the interface under it, which ends with a slash or is empty</param>
    /// <returns>The address, which ends with a slash</returns>
    public static Uri Under(Uri address, string path) => new Uri(address.AbsoluteUri.TrimEnd('/') + "/" + path);

    #endregion
}

/// <summary>
/// A music library of a music server that has more, among which the user chooses the ones to show
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Name">The name</param>
public sealed record MusicFolder(string Id, string Name);
