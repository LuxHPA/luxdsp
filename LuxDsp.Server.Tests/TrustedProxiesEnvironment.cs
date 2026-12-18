// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Tests;

/// <summary>
/// The tests that read their trusted proxies from <c>LUXDSP_TRUSTED_PROXIES</c> of the process, one class at a time
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TrustedProxiesEnvironment
{
    #region Constants

    /// <summary>
    /// The name of the collection
    /// </summary>
    public const string Name = "Trusted proxies environment";

    #endregion
}
