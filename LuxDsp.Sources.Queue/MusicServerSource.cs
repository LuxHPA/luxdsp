// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// A running music server whose players LuxDSP keeps the queues of, reading the files from the server
/// </summary>
public sealed class MusicServerSource : IControlSource
{
    #region Fields

    /// <summary>
    /// The control, which has the queues
    /// </summary>
    private readonly MusicServerControl _control;

    #endregion

    #region Constructor

    /// <summary>
    /// Makes a source of a control, which it disposes
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="control">The control, which connects in the background</param>
    public MusicServerSource(string kind, MusicServerControl control)
    {
        this.Kind = kind;
        this._control = control;
    }

    #endregion

    #region Events

    /// <inheritdoc cref="MusicServerControl.Renewed"/>
    public event Action<MusicServerSettings>? Renewed
    {
        add => this._control.Renewed += value;
        remove => this._control.Renewed -= value;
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
    public string Kind { get; }

    /// <inheritdoc/>
    public VolumeCurve VolumeCurve => QueueControl.VolumeCurve;

    /// <inheritdoc/>
    public IPlayerControl? Control => this._control;

    #endregion
}
