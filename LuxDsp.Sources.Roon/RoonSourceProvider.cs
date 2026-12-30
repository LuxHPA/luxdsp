// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// Starts the sources of Roon
/// </summary>
public sealed class RoonSourceProvider : ISourceProvider
{
    #region Constants

    /// <summary>
    /// The kind of the sources of Roon
    /// </summary>
    public const string SourceKind = "roon";

    #endregion

    #region Fields

    /// <summary>
    /// The stream of the players as Squeezebox devices
    /// </summary>
    private readonly SlimProtoTransport _slimProto;

    /// <summary>
    /// The stream of the players as audio devices
    /// </summary>
    private readonly RaatTransport _raat;

    /// <summary>
    /// The players whose Roon device the controls have set up
    /// </summary>
    private readonly IRoonDeviceRecords _devices;

    /// <summary>
    /// The log of the controls
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the sources with <paramref name="slimProto"/> or <paramref name="raat"/>, and <paramref name="logger"/>
    /// </summary>
    /// <param name="slimProto">The stream of the players as Squeezebox devices</param>
    /// <param name="raat">The stream of the players as audio devices</param>
    /// <param name="devices">The players whose Roon device the controls have set up</param>
    /// <param name="logger">The log of the controls</param>
    public RoonSourceProvider(SlimProtoTransport slimProto, RaatTransport raat, IRoonDeviceRecords devices, ILogger logger)
    {
        this._slimProto = slimProto;
        this._raat = raat;
        this._devices = devices;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISource Start(SourceSettings settings)
    {
        if (settings is not RoonSourceSettings roon)
            throw new ArgumentException($"Roon does not take the settings of {settings.Kind}", nameof(settings));

        return new RoonSource(roon, this._slimProto, this._raat, this._devices, this._logger);
    }

    /// <inheritdoc/>
    public string? Problem(SourceSettings settings)
    {
        if (settings is not RoonSourceSettings roon)
            return $"Roon does not take the settings of {settings.Kind}";
        if (Uri.CheckHostName(roon.Host) == UriHostNameType.Unknown)
            return "source.host must be a host name or an IP address";
        if (roon.Transport is not SlimProtoSettings and not RaatSettings)
            return $"Roon does not take the transport {roon.Transport.Kind}";
        if (roon.Transport is SlimProtoSettings { Port: 0 })
            return "source.transport.port must be 1..65535";
        if (roon.Transport is RaatSettings && Uri.CheckHostName(roon.Host) == UriHostNameType.IPv6)
            return "source.host must be a host name or an IPv4 address with RAAT";
        if (roon.Control is RoonControlSettings control
            && (string.IsNullOrEmpty(control.ProfileId) || control.ProfileId.Length % 2 != 0 || !control.ProfileId.All(char.IsAsciiHexDigit)))
            return "source.control.profile_id must be the hexadecimal id of a Roon profile";

        return null;
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => SourceKind;

    /// <inheritdoc/>
    public string Name => "Roon";

    /// <inheritdoc/>
    public IReadOnlyList<TransportKind> Transports { get; } = [SlimProtoTransport.Kind, RaatTransport.Kind];

    #endregion
}
