// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace LuxDsp.Server.Logging;

/// <summary>
/// The log file: past half of <see cref="MaxFileBytes"/> it becomes the previous part, <c>&lt;path&gt;.1</c>,
/// replacing the one before, and a new file starts. The lines of an earlier run stay
/// </summary>
public sealed class LogFile
{
    #region Constants

    /// <summary>
    /// The most the log file takes, its previous part included
    /// </summary>
    private const long MaxFileBytes = 10 * 1024 * 1024;

    #endregion

    #region Fields

    /// <summary>
    /// The path of the file
    /// </summary>
    private readonly string _path;

    /// <summary>
    /// The file the lines are appended to, readable by other processes
    /// </summary>
    private FileStream _file;

    #endregion

    #region Constructor

    /// <summary>
    /// Opens the file for appending
    /// </summary>
    /// <param name="path">The path of the file</param>
    public LogFile(string path)
    {
        this._path = path;
        this._file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Appends <paramref name="line"/>; the caller serializes the writes
    /// </summary>
    /// <param name="line">The line, without its end</param>
    public void WriteLine(string line)
    {
        if (this._file.Length >= MaxFileBytes / 2)
        {
            // When the file cannot be parted the lines keep going to it
            try
            {
                File.Move(this._path, this._path + ".1", overwrite: true);
                FileStream next = new FileStream(this._path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                this._file.Dispose();
                this._file = next;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException))
                    throw;
            }
        }

        try
        {
            this._file.Write(Encoding.UTF8.GetBytes(line + "\n"));
            this._file.Flush();
        }
        catch (IOException)
        {
            // A full disk does not stop the server: the line is lost from the file only
        }
    }

    #endregion
}
