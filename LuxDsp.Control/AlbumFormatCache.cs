// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;

namespace LuxDsp.Control;

/// <summary>
/// The formats of the albums of a music server that tells only those of the tracks: an album takes the one of its first
/// track, read once until the library changes
/// </summary>
public sealed class AlbumFormatCache
{
    #region Constants

    /// <summary>
    /// The formats read from the music server at the same time at most
    /// </summary>
    private const int MaxReads = 4;

    #endregion

    #region Fields

    /// <summary>
    /// Reads the format of the first track of the album with an id
    /// </summary>
    private readonly Func<string, CancellationToken, Task<TrackFormat>> _read;

    /// <summary>
    /// The formats read, by the id of the album
    /// </summary>
    private readonly ConcurrentDictionary<string, TrackFormat> _formats =
        new ConcurrentDictionary<string, TrackFormat>(StringComparer.Ordinal);

    /// <summary>
    /// Limits the formats read at the same time to <see cref="MaxReads"/>
    /// </summary>
    private readonly SemaphoreSlim _reads = new SemaphoreSlim(MaxReads);

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the formats with <paramref name="read"/>
    /// </summary>
    /// <param name="read">Reads the format of the first track of the album with an id</param>
    public AlbumFormatCache(Func<string, CancellationToken, Task<TrackFormat>> read)
    {
        this._read = read;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The format of an album, read from the music server the first time
    /// </summary>
    /// <param name="albumId">The id of the album</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The format</returns>
    public async Task<TrackFormat> GetAsync(string albumId, CancellationToken cancellationToken)
    {
        if (this._formats.TryGetValue(albumId, out TrackFormat? known))
            return known;

        await this._reads.WaitAsync(cancellationToken);
        try
        {
            TrackFormat format = await this._read(albumId, cancellationToken);
            this._formats[albumId] = format;
            return format;
        }
        finally
        {
            this._reads.Release();
        }
    }

    /// <summary>
    /// The formats of albums, as <see cref="IMusicLibrary.GetAlbumFormatsAsync"/> gives them
    /// </summary>
    /// <param name="albums">The references of the albums</param>
    /// <param name="cancellationToken">Stops the readings</param>
    /// <returns>The formats, in the order of the references</returns>
    public async Task<IReadOnlyList<AlbumFormat>> GetAsync(
        IReadOnlyList<LibraryRef> albums, CancellationToken cancellationToken)
    {
        TrackFormat[] formats = await Task.WhenAll(albums.Select(album => this.GetAsync(album.Id, cancellationToken)));
        return
        [
            .. albums.Select((album, index) => new AlbumFormat(
                album.Term, formats[index].Codec, formats[index].SampleRate, formats[index].BitDepth, false)),
        ];
    }

    /// <summary>
    /// An album with its format, when it was already read
    /// </summary>
    /// <param name="album">The album</param>
    /// <param name="albumId">Its id, if it has one</param>
    /// <param name="format">Its format; <see langword="null"/> for the one read before, if any</param>
    /// <returns>The album</returns>
    public Album WithFormat(Album album, string? albumId, TrackFormat? format = null)
    {
        format ??= albumId is null ? null : this._formats.GetValueOrDefault(albumId);
        return format is null
            ? album
            : album with { Codec = format.Codec, SampleRate = format.SampleRate, BitDepth = format.BitDepth };
    }

    /// <summary>
    /// Forgets the formats read, as the library changed
    /// </summary>
    public void Clear() => this._formats.Clear();

    #endregion
}
