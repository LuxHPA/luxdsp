// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading.Channels;

namespace LuxDsp.Sources;

/// <summary>
/// The session of a player whose source runs in LuxDSP: the commands wait in memory for the engine, and the reports
/// have nothing to be written to
/// </summary>
public abstract class InProcessSession : ICommandSource, IReportSink
{
    #region Fields

    /// <summary>
    /// The commands the engine has not taken yet
    /// </summary>
    private readonly Channel<SessionCommand> _commands = Channel.CreateUnbounded<SessionCommand>();

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async ValueTask<SessionCommand?> NextAsync(CancellationToken cancellation)
    {
        while (await this._commands.Reader.WaitToReadAsync(cancellation))
        {
            if (this._commands.Reader.TryRead(out SessionCommand? command))
                return command;
        }

        return null;
    }

    /// <inheritdoc/>
    public ValueTask ReserveAsync(CancellationToken cancellation) => ValueTask.CompletedTask;

    /// <inheritdoc/>
    public abstract void Send(SessionEvent sessionEvent, in PlaybackReport report);

    /// <inheritdoc/>
    public void SourceResponse(ReadOnlySpan<byte> head)
    {
    }

    /// <inheritdoc/>
    public void Metadata(ReadOnlySpan<byte> bytes)
    {
    }

    /// <inheritdoc/>
    public abstract void RefuseTrack();

    /// <inheritdoc/>
    public void Ir(uint code, uint playerJiffies)
    {
    }

    /// <inheritdoc/>
    public virtual Task CloseAsync()
    {
        this._commands.Writer.TryComplete();
        return Task.CompletedTask;
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Gives the engine a command, which a closed session drops
    /// </summary>
    /// <param name="command">The command</param>
    protected void Enqueue(SessionCommand command) => this._commands.Writer.TryWrite(command);

    /// <summary>
    /// Gives the engine a volume: a muted one is silence at the same volume
    /// </summary>
    /// <param name="curve">The curve of the volume</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <param name="muted">Whether the player is muted</param>
    protected void EnqueueVolume(VolumeCurve curve, int volume, bool muted)
    {
        uint gain = muted ? 0 : (uint)curve.GainForVolume(volume);
        this.Enqueue(new SessionCommand.Volume(gain, gain, volume, false));
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    #endregion
}
