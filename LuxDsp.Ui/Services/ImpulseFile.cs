// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Http.Headers;

namespace LuxDsp.Ui.Services;

/// <summary>
/// A file to import into the FIR library
/// </summary>
/// <param name="FileName">The name of the file, which the server keeps as the origin of the variants</param>
/// <param name="Bytes">The content of the file</param>
/// <param name="Format">How the server reads it</param>
/// <param name="SampleRateHz">The rate of the coefficients of a text file; absent for a WAV file, which declares its own</param>
public sealed record ImpulseFile(string FileName, ReadOnlyMemory<byte> Bytes, ImpulseFileFormat Format, uint? SampleRateHz = null)
{
    #region Constants

    /// <summary>
    /// The file types a chooser offers for an impulse: the extensions for desktop browsers and the MIME types Android
    /// reports for text, CSV and WAV files
    /// </summary>
    public const string Accept = ".txt,.csv,.wav,text/plain,text/csv,text/comma-separated-values,audio/wav,audio/x-wav,audio/wave";

    #endregion

    #region Internal methods

    /// <summary>
    /// The body of the request that uploads the file
    /// </summary>
    /// <returns>The content</returns>
    internal HttpContent Content()
    {
        ReadOnlyMemoryContent content = new ReadOnlyMemoryContent(this.Bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(this.Format == ImpulseFileFormat.Wav ? "audio/wav" : "text/plain");
        return content;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The query that describes the file to the server
    /// </summary>
    internal string Query
    {
        get
        {
            string format = this.Format == ImpulseFileFormat.Wav ? "wav" : "text";
            string query = $"filename={Uri.EscapeDataString(this.FileName)}&format={format}";
            if (this.Format == ImpulseFileFormat.Text && this.SampleRateHz.HasValue)
                return $"{query}&sample_rate_hz={this.SampleRateHz.Value}";
            return query;
        }
    }

    #endregion
}

/// <summary>
/// How the server reads an impulse file
/// </summary>
public enum ImpulseFileFormat
{
    /// <summary>
    /// One line per tap and one coefficient per channel
    /// </summary>
    Text,

    /// <summary>
    /// A WAV file
    /// </summary>
    Wav,
}
