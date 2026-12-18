// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LuxDsp.Engine.Impulses;

/// <summary>
/// Private on-disk storage of impulse coefficients under the data directory: files reached without symbolic
/// links, created with owner-only permissions, and the SoX runs that read the uploads
/// </summary>
internal sealed class ImpulseStorage
{
    #region Fields

    /// <summary>
    /// The log of the storage failures
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the storage under <paramref name="dataDirectory"/>
    /// </summary>
    /// <param name="dataDirectory">The data directory of the server</param>
    /// <param name="logger">The log of the storage failures</param>
    public ImpulseStorage(string dataDirectory, ILogger logger)
    {
        this._logger = logger;
        this.DataDirectory = Path.TrimEndingDirectorySeparator(dataDirectory);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Directory of one impulse
    /// </summary>
    /// <param name="impulseId">The id of the impulse</param>
    /// <returns>The path of the directory, under the library directory</returns>
    public string ImpulseDirectory(string impulseId) => Path.Combine(this.LibraryDirectory, impulseId);

    /// <summary>
    /// File of one channel of a variant, under the data directory as configured
    /// </summary>
    /// <param name="impulseId">The id of the impulse</param>
    /// <param name="fileStem">The common start of the file names of the variant</param>
    /// <param name="channel">The file channel, from 1</param>
    /// <returns>The path of the file</returns>
    public string ChannelPath(string impulseId, string fileStem, int channel) =>
        Path.Combine(this.ImpulseDirectory(impulseId), $"{fileStem}-{channel}.txt");

    /// <summary>
    /// The stored form of a channel: one coefficient per line, in exponent notation with full precision, as
    /// <c>1.25000000000000000e-3</c>
    /// </summary>
    /// <param name="coefficients">The coefficients of the channel</param>
    /// <returns>The text, each line ending with <c>\n</c></returns>
    public static string CanonicalText(IReadOnlyList<double> coefficients)
    {
        StringBuilder output = new StringBuilder(coefficients.Count * 26);
        foreach (double coefficient in coefficients)
        {
            // "E17" is exact; the exponent is written without sign padding and leading zeros
            string text = coefficient.ToString("E17", CultureInfo.InvariantCulture);
            int marker = text.IndexOf('E');
            output.Append(text, 0, marker)
                .Append('e')
                .Append(int.Parse(text.AsSpan(marker + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
                .Append('\n');
        }
        return output.ToString();
    }

    /// <summary>
    /// Creates <paramref name="directory"/> under the data directory if needed, refusing symbolic links and paths
    /// that leave the data directory; returns its canonical path
    /// </summary>
    /// <param name="directory">The directory, under the data directory as configured</param>
    /// <returns>The canonical path of the directory</returns>
    /// <exception cref="EngineError">The storage is not private, or the file system failed</exception>
    public string EnsurePrivateDirectory(string directory)
    {
        this.RejectSymlink(this.DataDirectory);
        if (!directory.StartsWith(this.DataDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw EngineError.Unprocessable("invalid_impulse_storage");
        string current = this.DataDirectory;
        foreach (string component in directory.Substring(this.DataDirectory.Length + 1).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            FileInfo entry = new FileInfo(current);
            if (entry.LinkTarget is not null || File.Exists(current))
                throw EngineError.Unprocessable("invalid_impulse_storage");
            if (!Directory.Exists(current))
            {
                try
                {
                    Directory.CreateDirectory(current);
                }
                catch (Exception error)
                {
                    if (error is not IOException && error is not UnauthorizedAccessException)
                        throw;
                    throw this.Failure("create private impulse directory", error);
                }
                this.RejectSymlink(current);
            }
        }
        string canonicalData;
        string canonicalDirectory;
        try
        {
            canonicalData = Canonical(this.DataDirectory);
            canonicalDirectory = Canonical(directory);
        }
        catch (Exception error)
        {
            if (error is not IOException && error is not UnauthorizedAccessException)
                throw;
            throw this.Failure("canonicalize impulse directory", error);
        }
        if (!IsWithin(canonicalDirectory, canonicalData))
            throw EngineError.Unprocessable("invalid_impulse_storage");
        return canonicalDirectory;
    }

    /// <summary>
    /// Checks that <paramref name="path"/> is a regular file of the library reached without symbolic links, and
    /// returns its canonical path
    /// </summary>
    /// <param name="path">The file, under the library directory as configured</param>
    /// <returns>The canonical path of the file</returns>
    /// <exception cref="EngineError">The file is missing, linked or not regular, or the file system failed</exception>
    public string ValidatePrivateRegularFile(string path)
    {
        EngineError refused = EngineError.Unprocessable("missing_impulse_data");
        string root = this.EnsurePrivateDirectory(this.LibraryDirectory);
        if (!path.StartsWith(this.LibraryDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw refused;
        string current = this.LibraryDirectory;
        foreach (string component in path.Substring(this.LibraryDirectory.Length + 1).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (new FileInfo(current).LinkTarget is not null || !Path.Exists(current))
                throw refused;
        }
        if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null)
            throw refused;
        string canonical;
        try
        {
            canonical = Canonical(path);
        }
        catch (Exception error)
        {
            if (error is not IOException && error is not UnauthorizedAccessException)
                throw;
            throw this.Failure("canonicalize private impulse file", error);
        }
        return IsWithin(canonical, root) ? canonical : throw refused;
    }

    /// <summary>
    /// Creates <paramref name="path"/> with owner-only permissions, writes <paramref name="bytes"/> and syncs
    /// them; the file must not exist yet and is removed if writing fails
    /// </summary>
    /// <param name="path">The file to create</param>
    /// <param name="bytes">The content of the file</param>
    /// <exception cref="EngineError">The file system failed</exception>
    public async Task WriteNewPrivateAsync(string path, ReadOnlyMemory<byte> bytes)
    {
        this.RejectSymlink(Path.GetDirectoryName(path)!);
        FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        FileStream file;
        try
        {
            file = new FileStream(path, options);
        }
        catch (Exception error)
        {
            if (error is not IOException && error is not UnauthorizedAccessException)
                throw;
            throw this.Failure("create private impulse file", error);
        }
        try
        {
            await using (file)
            {
                await file.WriteAsync(bytes);
                // On disk before the database refers to it
                file.Flush(flushToDisk: true);
            }
        }
        catch (IOException error)
        {
            File.Delete(path);
            throw this.Failure("write private impulse file", error);
        }
    }

    /// <summary>
    /// Reads a stored coefficient file, one finite value per line, at least one and at most
    /// <see cref="ImpulseLibrary.MaxVariantTaps"/>
    /// </summary>
    /// <param name="path">The coefficient file</param>
    /// <returns>The coefficients, in the order of the lines</returns>
    /// <exception cref="EngineError">The file cannot be read or is not a coefficient file</exception>
    public async Task<double[]> ReadCoefficientsAsync(string path)
    {
        string source;
        try
        {
            source = await File.ReadAllTextAsync(path, new UTF8Encoding(false, true));
        }
        catch (Exception error)
        {
            if (error is not IOException && error is not UnauthorizedAccessException && error is not DecoderFallbackException)
                throw;
            throw this.Failure("read private impulse coefficients", error);
        }
        List<double> coefficients = new List<double>();
        foreach (string line in Lines(source))
        {
            if (!double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                this._logger.LogError("stored impulse coefficient is not a finite number path={Path}", path);
                throw EngineError.Internal();
            }
            coefficients.Add(value);
            if (coefficients.Count > ImpulseLibrary.MaxVariantTaps)
            {
                this._logger.LogError("stored impulse exceeds the tap limit path={Path}", path);
                throw EngineError.Internal();
            }
        }
        if (coefficients.Count == 0)
        {
            this._logger.LogError("stored impulse has no coefficients path={Path}", path);
            throw EngineError.Internal();
        }
        return coefficients.ToArray();
    }

    /// <summary>
    /// Runs SoX with <paramref name="arguments"/> and no inherited options, reading at most
    /// <paramref name="limit"/> bytes of stdout within <paramref name="budget"/>
    /// </summary>
    /// <param name="sox">The SoX executable</param>
    /// <param name="arguments">The arguments of the run</param>
    /// <param name="limit">The most bytes of stdout accepted</param>
    /// <param name="budget">Time the run has to finish</param>
    /// <param name="cancellation">Kills SoX</param>
    /// <returns>The stdout of the run, or why it gave none</returns>
    /// <exception cref="EngineError">SoX could not be started</exception>
    /// <exception cref="OperationCanceledException">The run was cancelled; SoX was killed</exception>
    public async Task<SoxRun> RunSoxAsync(
        string sox,
        IEnumerable<string> arguments,
        int limit,
        TimeSpan budget,
        CancellationToken cancellation)
    {
        using Process process = new Process { StartInfo = SoxEngine.StartInfo(sox, arguments) };
        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            this._logger.LogWarning("could not start the SoX engine for an impulse error={Error}", error.Message);
            throw EngineError.Unprocessable("engine_unavailable");
        }
        SoxLog.Started(this._logger, process);
        process.StandardInput.Close();
        Task<byte[]> output = SoxEngine.ReadAtMostAsync(process.StandardOutput.BaseStream, limit + 1);
        Task<byte[]> diagnostics = SoxEngine.ReadAtMostAsync(process.StandardError.BaseStream, SoxEngine.DiagnosticsLimit + 1);
        if (!await SoxEngine.WaitOrKillAsync(process, budget, cancellation))
        {
            cancellation.ThrowIfCancellationRequested();
            return new SoxRun.TimedOut();
        }
        byte[] stdout;
        byte[] stderr;
        try
        {
            stdout = await output.WaitAsync(SoxEngine.ProbeReap);
            stderr = await diagnostics.WaitAsync(SoxEngine.ProbeReap);
        }
        catch (Exception error)
        {
            if (error is not TimeoutException && error is not IOException)
                throw;
            this._logger.LogWarning("SoX impulse run output failed error={Error}", error.Message);
            throw EngineError.Internal();
        }
        if (stdout.Length > limit)
            return new SoxRun.TooLarge();
        if (process.ExitCode != 0)
        {
            this._logger.LogWarning("SoX rejected an impulse error={Error}", Lines(Encoding.UTF8.GetString(stderr)).LastOrDefault()?.Trim() ?? "no diagnostic");
            return new SoxRun.Rejected();
        }
        SoxLog.Exited(this._logger, process.Id, process.ExitCode, Encoding.UTF8.GetString(stderr).Trim());
        return new SoxRun.Output(stdout);
    }

    /// <summary>
    /// The lines of <paramref name="text"/>, each without its <c>\n</c> or <c>\r\n</c>
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>The lines, in order; none for an empty text</returns>
    public static IEnumerable<string> Lines(string text)
    {
        int start = 0;
        while (start < text.Length)
        {
            int end = text.IndexOf('\n', start);
            string line = end < 0 ? text.Substring(start) : text.Substring(start, end - start);
            yield return end >= 0 && line.EndsWith('\r') ? line.Substring(0, line.Length - 1) : line;
            start = end < 0 ? text.Length : end + 1;
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Fails when <paramref name="path"/> is a symbolic link or cannot be inspected
    /// </summary>
    /// <param name="path">The path to inspect</param>
    /// <exception cref="EngineError">The path is a symbolic link, or it cannot be inspected</exception>
    private void RejectSymlink(string path)
    {
        if (!Path.Exists(path) && new FileInfo(path).LinkTarget is null)
            throw this.Failure("inspect private impulse path", new FileNotFoundException($"{path} does not exist"));
        if (new FileInfo(path).LinkTarget is not null)
            throw EngineError.Unprocessable("invalid_impulse_storage");
    }

    /// <summary>
    /// A failure of the file system, logged; the client receives an internal error
    /// </summary>
    /// <param name="context">What the storage was doing, for the log</param>
    /// <param name="error">The failure of the file system</param>
    /// <returns>The internal error</returns>
    private EngineError Failure(string context, Exception error)
    {
        this._logger.LogError("impulse I/O failed context={Context} error={Error}", context, error.Message);
        return EngineError.Internal();
    }

    /// <summary>
    /// The absolute path of <paramref name="path"/> with every symbolic link resolved
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The canonical path</returns>
    /// <exception cref="IOException">The path does not exist</exception>
    private static string Canonical(string path)
    {
        string full = Path.GetFullPath(path);
        string current = Path.GetPathRoot(full)!;
        foreach (string component in full.Substring(current.Length).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (new FileInfo(current).ResolveLinkTarget(returnFinalTarget: true) is FileSystemInfo target)
                current = Canonical(target.FullName);
        }
        return Path.Exists(current) ? current : throw new FileNotFoundException($"{path} does not exist");
    }

    /// <summary>
    /// Whether <paramref name="path"/> is <paramref name="ancestor"/> or lies under it, component by component
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="ancestor">The directory it should lie in</param>
    /// <returns>Whether the path is the directory or lies under it</returns>
    private static bool IsWithin(string path, string ancestor) =>
        path == ancestor
        || path.StartsWith(ancestor.EndsWith(Path.DirectorySeparatorChar) ? ancestor : ancestor + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    #endregion

    #region Properties

    /// <summary>
    /// The data directory as configured
    /// </summary>
    public string DataDirectory { get; }

    /// <summary>
    /// Directory of the whole impulse library
    /// </summary>
    public string LibraryDirectory => Path.Combine(this.DataDirectory, "fir-impulses");

    #endregion
}

/// <summary>
/// Result of a bounded SoX run
/// </summary>
internal abstract record SoxRun
{
    /// <summary>
    /// The run succeeded with this stdout
    /// </summary>
    /// <param name="Bytes">The stdout</param>
    public sealed record Output(byte[] Bytes) : SoxRun;

    /// <summary>
    /// SoX failed; the last line of its diagnostics is in the log
    /// </summary>
    public sealed record Rejected : SoxRun;

    /// <summary>
    /// The output exceeded its bound
    /// </summary>
    public sealed record TooLarge : SoxRun;

    /// <summary>
    /// The run did not end in time and was killed
    /// </summary>
    public sealed record TimedOut : SoxRun;
}
