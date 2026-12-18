// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Configuration;
using LuxHPA.Common;
using System.Text;

namespace LuxDsp.Server.Api;

/// <summary>
/// The images of the control of the music server kept in the <c>images</c> folder of the data directory, one file per
/// music server, key and side, named by the hash of the three. Each file holds the media type on its first line, then
/// the image. Reading a file marks it as used; once the folder grows past <see cref="Capacity"/>, the files used least
/// recently go until it is back under <see cref="Trimmed"/>
/// </summary>
public sealed class ImageCache
{
    #region Constants

    /// <summary>
    /// The size of the folder past which the files used least recently go
    /// </summary>
    private const long Capacity = 256L << 20;

    /// <summary>
    /// The size of the folder once trimmed
    /// </summary>
    private const long Trimmed = 192L << 20;

    #endregion

    #region Fields

    /// <summary>
    /// The <c>images</c> folder of the data directory
    /// </summary>
    private readonly string _directory;

    /// <summary>
    /// Serializes the trimming of the folder
    /// </summary>
    private readonly Lock _trimming = new Lock();

    #endregion

    #region Constructor

    /// <summary>
    /// Opens the folder of the images and deletes the writes a stopped server left in it
    /// </summary>
    /// <param name="config">The configuration with the data directory</param>
    public ImageCache(StartupConfig config)
    {
        this._directory = Path.Combine(config.DataDirectory, "images");
        if (!Directory.Exists(this._directory))
            return;
        foreach (string partial in Directory.EnumerateFiles(this._directory, "*.part"))
            File.Delete(partial);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The image <paramref name="key"/> of <paramref name="control"/> scaled to fit a square of
    /// <paramref name="pixels"/>, from the folder or from the music server
    /// </summary>
    /// <param name="musicServer">The music server the control reaches, its kind and host, which the keys belong to</param>
    /// <param name="control">The control that reads an image missing from the folder</param>
    /// <param name="key">The key of the image</param>
    /// <param name="pixels">The side of the square in pixels</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The image</returns>
    /// <exception cref="ControlException">The control did not read the image</exception>
    public async Task<ControlImage> GetAsync(
        string musicServer, IPlayerControl control, string key, int pixels, CancellationToken cancellationToken)
    {
        string name = Support.Sha256Hex($"{musicServer}\n{key}\n{pixels}");
        string path = Path.Combine(this._directory, name);
        try
        {
            byte[] stored = await File.ReadAllBytesAsync(path, cancellationToken);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            int line = Array.IndexOf(stored, (byte)'\n');
            return new ControlImage(stored.AsSpan(line + 1).ToArray(), Encoding.ASCII.GetString(stored, 0, line));
        }
        catch (IOException error)
        {
            if (error is not FileNotFoundException && error is not DirectoryNotFoundException)
                throw;
        }

        // The image is not in the folder: the music server gives it and the folder keeps it
        ControlImage image = await control.GetImageAsync(key, pixels, cancellationToken);
        Directory.CreateDirectory(this._directory);
        string partial = $"{path}.{Guid.NewGuid():N}.part";
        try
        {
            await using (FileStream file = File.Create(partial))
            {
                await file.WriteAsync(Encoding.ASCII.GetBytes($"{image.ContentType}\n"), cancellationToken);
                await file.WriteAsync(image.Content, cancellationToken);
            }
            File.Move(partial, path, true);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }

        this.TrimFolder();
        return image;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Deletes the files used least recently while the folder is past <see cref="Capacity"/>, until it is back under
    /// <see cref="Trimmed"/>
    /// </summary>
    private void TrimFolder()
    {
        lock (this._trimming)
        {
            List<FileInfo> files = new DirectoryInfo(this._directory).GetFiles()
                .Where(file => file.Extension != ".part")
                .OrderBy(file => file.LastWriteTimeUtc)
                .ToList();
            long total = files.Sum(file => file.Length);
            if (total <= Capacity)
                return;
            foreach (FileInfo file in files)
            {
                if (total <= Trimmed)
                    break;
                total -= file.Length;
                file.Delete();
            }
        }
    }

    #endregion
}
