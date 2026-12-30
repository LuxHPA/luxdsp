// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// The RAAT transport of a source, as the settings store it: the Core finds LuxDSP and chooses the ports
/// </summary>
public sealed record RaatSettings : TransportSettings
{
    /// <inheritdoc/>
    public override string Kind => RaatTransport.Kind.Kind;
}
