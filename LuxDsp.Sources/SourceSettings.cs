// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// The settings of a source, as the settings store them; each kind of source derives its own
/// </summary>
public abstract record SourceSettings
{
    /// <summary>
    /// The kind of the source
    /// </summary>
    public abstract string Kind { get; }
}

/// <summary>
/// The settings of the stream transport of a source; each transport derives its own
/// </summary>
public abstract record TransportSettings
{
    /// <summary>
    /// The kind of the transport
    /// </summary>
    public abstract string Kind { get; }
}
