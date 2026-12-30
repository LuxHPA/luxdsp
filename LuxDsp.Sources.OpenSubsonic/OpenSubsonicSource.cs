// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// A running OpenSubsonic server: LuxDSP keeps the queues of the players and reads the files from the server
/// </summary>
internal sealed class OpenSubsonicSource : IControlSource
{
    #region Fields

    /// <summary>
    /// The control, which has the queues
    /// </summary>
    private readonly OpenSubsonicControl _control;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the source of <paramref name="settings"/>, whose control connects in the background
    /// </summary>
    /// <param name="settings">The settings, without a problem</param>
    /// <param name="logger">The log of the control</param>
    public OpenSubsonicSource(OpenSubsonicSourceSettings settings, ILogger logger)
    {
        this._control = new OpenSubsonicControl(settings, logger);
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISourcePlayer Attach(PlayerIdentity player) =>
        new SourcePlayer(_ => Task.FromResult(this._control.Connect(player)), this._control.Attach(player));

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => this._control.DisposeAsync();

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => OpenSubsonicSourceProvider.SourceKind;

    /// <inheritdoc/>
    public VolumeCurve VolumeCurve => QueueControl.VolumeCurve;

    /// <inheritdoc/>
    public IPlayerControl? Control => this._control;

    #endregion
}
