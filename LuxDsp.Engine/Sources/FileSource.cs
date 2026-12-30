// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// A track in a file its server can send from any byte. A track that starts after its beginning opens the file again
/// where it needs it; a track that starts at its beginning reads the stream it was opened with to the end.
/// </summary>
internal sealed class FileSource : StreamSource
{
    #region Constants

    /// <summary>
    /// The distance worth reading through: a new request costs more than these bytes
    /// </summary>
    public const long NearBytes = 256 * 1024;

    #endregion

    #region Fields

    /// <summary>
    /// The file
    /// </summary>
    private readonly ITrackFile _file;

    /// <summary>
    /// The byte of the file the open stream begins at, less the bytes received before it
    /// </summary>
    private long _origin;

    #endregion

    #region Constructor

    /// <summary>
    /// A source that reads <paramref name="opened"/> and owns it
    /// </summary>
    /// <param name="origin">The file and the start of the track in it</param>
    /// <param name="opened">The file open at its first byte</param>
    /// <param name="cancel">Stops every read and every opening</param>
    private FileSource(FileOrigin origin, TrackFileStream opened, CancellationToken cancel)
        : base(opened.Audio, cancel)
    {
        this._file = origin.File;
        this.Start = origin.Start;
        this.Length = opened.Length;
        this.Seekable = origin.Start > TimeSpan.Zero;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Opens the file at its first byte; <paramref name="cancel"/> stops every later read as well
    /// </summary>
    /// <param name="origin">The file and the start of the track in it</param>
    /// <param name="cancel">Stops the open and every later read</param>
    /// <returns>The source</returns>
    public static async Task<FileSource> OpenAsync(FileOrigin origin, CancellationToken cancel) =>
        new FileSource(origin, await origin.File.OpenAsync(0, cancel), cancel);

    /// <summary>
    /// Moves to <paramref name="position"/> without reading what comes before it, beyond <see cref="NearBytes"/>
    /// </summary>
    /// <param name="position">The byte of the file the next read returns</param>
    /// <returns>
    /// Whether the source is there; otherwise the server ignores offsets and the source is at an earlier byte
    /// </returns>
    /// <exception cref="InvalidDataException">The server sent the file from a later byte</exception>
    public async Task<bool> TryMoveAsync(long position)
    {
        long distance = position - this.Position;
        if (distance >= 0 && distance <= NearBytes)
        {
            await this.DropAsync((ulong)distance);
            return true;
        }

        if (distance > 0 && !this.Seekable)
            return false;

        this.DropReturned();
        this.Audio.Dispose();
        TrackFileStream opened = await this._file.OpenAsync(position, this.Interruption.Token);
        this.Audio = opened.Audio;
        this._origin = opened.Offset - (long)this.TransportBytes;
        if (opened.Offset > position)
            throw new InvalidDataException($"the server sent the file from byte {opened.Offset} instead of {position}");

        this.Seekable &= opened.Offset == position;
        return opened.Offset == position;
    }

    /// <summary>
    /// Moves to <paramref name="position"/>, reading up to it when the server ignores offsets
    /// </summary>
    /// <param name="position">The byte of the file the next read returns</param>
    /// <exception cref="InvalidDataException">The server sent the file from a later byte</exception>
    public async Task MoveToAsync(long position)
    {
        if (!await this.TryMoveAsync(position))
            await this.DropAsync((ulong)(position - this.Position));
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidDataException">The server sent the file from a later byte</exception>
    public override async ValueTask SkipAsync(ulong count)
    {
        long position = this.Position;
        await this.MoveToAsync(position + (long)Math.Min(count, (ulong)(long.MaxValue - position)));
    }

    #endregion

    #region Properties

    /// <summary>
    /// Where the track starts
    /// </summary>
    public TimeSpan Start { get; }

    /// <summary>
    /// The bytes of the file, when the server tells
    /// </summary>
    public long? Length { get; }

    /// <summary>
    /// The byte of the file the next read returns
    /// </summary>
    public long Position => this._origin + (long)this.TransportBytes - this.Returned;

    /// <summary>
    /// Whether the file can open again further on: the track starts after its beginning, and the server has honoured
    /// every offset so far
    /// </summary>
    public bool Seekable { get; private set; }

    #endregion
}
