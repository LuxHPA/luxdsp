// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Transports.SlimProto;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// Starts the sources of LMS
/// </summary>
public sealed class LmsSourceProvider : ISourceProvider
{
    #region Constants

    /// <summary>
    /// The kind of the sources of LMS
    /// </summary>
    public const string SourceKind = "lms";

    #endregion

    #region Fields

    /// <summary>
    /// The stream of the players
    /// </summary>
    private readonly SlimProtoTransport _slimProto;

    /// <summary>
    /// The sources of Don't Stop The Music saved for the players
    /// </summary>
    private readonly ILmsRadioSources _radioSources;

    /// <summary>
    /// The log of the controls
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the sources with <paramref name="slimProto"/>, <paramref name="radioSources"/> and
    /// <paramref name="logger"/>
    /// </summary>
    /// <param name="slimProto">The stream of the players</param>
    /// <param name="radioSources">The sources of Don't Stop The Music saved for the players</param>
    /// <param name="logger">The log of the controls</param>
    public LmsSourceProvider(SlimProtoTransport slimProto, ILmsRadioSources radioSources, ILogger logger)
    {
        this._slimProto = slimProto;
        this._radioSources = radioSources;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISource Start(SourceSettings settings)
    {
        if (settings is not LmsSourceSettings lms)
            throw new ArgumentException($"LMS does not take the settings of {settings.Kind}", nameof(settings));

        return new LmsSource(lms, this._slimProto, this._radioSources, this._logger);
    }

    /// <inheritdoc/>
    public string? Problem(SourceSettings settings)
    {
        if (settings is not LmsSourceSettings lms)
            return $"LMS does not take the settings of {settings.Kind}";
        if (Uri.CheckHostName(lms.Host) == UriHostNameType.Unknown)
            return "source.host must be a host name or an IP address";
        if (lms.Transport is not SlimProtoSettings slimProto)
            return $"LMS does not take the transport {lms.Transport.Kind}";
        if (slimProto.Port == 0)
            return "source.transport.port must be 1..65535";
        if (lms.Control is not null && lms.Control.Port == 0)
            return "source.control.port must be 1..65535";

        return lms.Control?.Credentials?.Problem("LMS", basic: true);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => SourceKind;

    /// <inheritdoc/>
    public string Name => "LMS";

    /// <inheritdoc/>
    public IReadOnlyList<TransportKind> Transports { get; } = [SlimProtoTransport.Kind];

    #endregion
}
