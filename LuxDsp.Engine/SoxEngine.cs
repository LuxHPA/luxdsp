// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.Common;
using LuxHPA.Common.BaseModels;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace LuxDsp.Engine;

/// <summary>
/// The sox_ng2 executable shipped next to the server and the capabilities its verification found
/// </summary>
public sealed class SoxEngine
{
    #region Constants

    /// <summary>
    /// The global option that computes the chains on the CPU in double-double
    /// </summary>
    internal const string CpuReferenceOption = "--cpu-reference";

    /// <summary>
    /// Bytes kept from the diagnostics of a run
    /// </summary>
    internal const int DiagnosticsLimit = 16 * 1024;

    /// <summary>
    /// SoX jobs the API runs at once in each pool
    /// </summary>
    private const int ApiJobs = 2;

    /// <summary>
    /// Largest executable the verification reads
    /// </summary>
    private const long ExecutableLimit = 64 * 1024 * 1024;

    /// <summary>
    /// The exit status of a Windows process whose loader did not find a DLL, <c>STATUS_DLL_NOT_FOUND</c>
    /// </summary>
    private const int DllNotFoundStatus = unchecked((int)0xC0000135);

    #endregion

    #region Static fields

    /// <summary>
    /// Effects the profile compiler and the pipelines emit, with the usage tokens they rely on
    /// </summary>
    private static readonly RequiredEffect[] s_requiredEffects =
    [
        new RequiredEffect("gain", []),
        new RequiredEffect("vol", []),
        new RequiredEffect("remix", ["-m"]),
        new RequiredEffect("delay", []),
        new RequiredEffect("trim", []),
        new RequiredEffect("equalizer", ["--channels=list"]),
        new RequiredEffect("biquad", ["--channels=list"]),
        new RequiredEffect("bass", ["--channels=list"]),
        new RequiredEffect("treble", ["--channels=list"]),
        new RequiredEffect("lowpass", ["--channels=list", "-2"]),
        new RequiredEffect("highpass", ["--channels=list", "-2"]),
        new RequiredEffect("bandreject", ["--channels=list"]),
        new RequiredEffect("allpass", ["--channels=list"]),
        new RequiredEffect("rate", ["-q", "-l", "-m", "-g", "-h", "-e", "-v", "-u", "-x", "-z", "-M/-I/-L", "-s", "-f"]),
        new RequiredEffect("fir", ["channels=coefs-file"]),
        new RequiredEffect("firfit", ["-n taps", "<freq gain>"]),
        new RequiredEffect("dither", ["-S", "-f name", "shibata-A0 to shibata-B6", "-a", "-p bits"]),
        new RequiredEffect("sdm", ["-f filter", "-t order", "-n num", "-l latency"]),
    ];

    /// <summary>
    /// Effects that only some profiles use; a missing one fails only the chains that use it
    /// </summary>
    private static readonly string[] s_optionalEffects = ["crossfeed"];

    /// <summary>
    /// Formats the pipelines write or read themselves
    /// </summary>
    private static readonly string[] s_requiredFormats = ["raw", "wav", "f64", "dff"];

    /// <summary>
    /// Source decoders, one per container; a missing one fails only the tracks in that format
    /// </summary>
    private static readonly string[] s_optionalFormats = ["flac", "mp3", "dsf", "aiff", "m4a", "aac", "ogg", "wv", "ape", "mpc"];

    /// <summary>
    /// Options that <c>sox_ng2 --help</c> must list
    /// </summary>
    private static readonly string[] s_globalOptions = ["--plot", "--i, --info", "-n, --null", "-D, --no-dither", CpuReferenceOption];

    /// <summary>
    /// The test chain of the double-double computation: <c>rate -z</c> runs only there
    /// </summary>
    private static readonly string[] s_cpuReferenceProbe =
        [CpuReferenceOption, "-n", "-n", "synth", "0.01", "sine", "1000", "rate", "-z", "96k"];

    /// <summary>
    /// Time an informational run has to exit by itself
    /// </summary>
    private static readonly TimeSpan s_probeRun = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Time a killed probe has to be reaped, and its output readers to finish
    /// </summary>
    internal static readonly TimeSpan ProbeReap = TimeSpan.FromSeconds(2);

    #endregion

    #region Fields

    /// <summary>
    /// Content identity of the executable, empty when it could not be read
    /// </summary>
    private readonly string _fingerprint;

    #endregion

    #region Constructor

    /// <summary>
    /// An engine with the result of its verification
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="version">The version the executable declares; empty when it declares none</param>
    /// <param name="problems">The failed checks</param>
    /// <param name="effects">The effects found, the optional ones included</param>
    /// <param name="formats">The formats the executable reads</param>
    /// <param name="codecs">The codecs the containers decode with</param>
    /// <param name="cpuReferenceProblem">Why the chains cannot compute in double-double on the CPU; <see langword="null"/> when the test chain ran</param>
    /// <param name="loaderProblem">Why the dynamic loader could not start the executable; <see langword="null"/> when it started</param>
    /// <param name="fingerprint">Content identity of the executable, empty when it could not be read</param>
    private SoxEngine(
        string path,
        string version,
        List<EngineProblem> problems,
        List<string> effects,
        List<string> formats,
        List<string> codecs,
        EngineProblem? cpuReferenceProblem,
        EngineProblem? loaderProblem,
        string fingerprint)
    {
        this._fingerprint = fingerprint;
        this.CpuReferenceProblem = cpuReferenceProblem;
        this.LoaderProblem = loaderProblem;
        this.Path = path;
        this.Version = version;
        this.Problems = problems;
        this.Effects = effects;
        this.Formats = formats;
        this.Codecs = codecs;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The location of the bundled executable <paramref name="name"/>: the directory of the server executable
    /// </summary>
    /// <param name="name">The name of the executable, without extension</param>
    /// <returns>The path, with <c>.exe</c> appended on Windows</returns>
    public static string DefaultPath(string name) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? name + ".exe" : name);

    /// <summary>
    /// Verifies the executable at <paramref name="path"/>. A failed check leaves the server up with audio disabled;
    /// <paramref name="cancellation"/> kills the probes that are still running.
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="logger">The log of the runs</param>
    /// <param name="cancellation">Kills the probes that are still running</param>
    /// <returns>The engine with the result of its verification</returns>
    public static async Task<SoxEngine> VerifyAsync(string path, ILogger logger, CancellationToken cancellation)
    {
        List<EngineProblem> problems = new List<EngineProblem>();
        List<string> effects = new List<string>();
        List<string> formats = new List<string>();
        List<string> codecs = new List<string>();
        string version = "";
        string fingerprint = "";
        EngineProblem? cpuReference;
        EngineProblem? loader = null;
        UsageRun? run = await UsageAsync(path, ["--version"], logger, cancellation);

        // The identification is the first line from "SoX_ng2 v" on, in any case: `sox_ng2 --version` prefixes the
        // executable name, which is dropped
        if (run is null)
        {
            cpuReference = EngineProblem.Of("sox_not_started");
            problems.Add(cpuReference);
        }
        else if (run.Output.Split('\n').FirstOrDefault(line => line.Contains("sox_ng2 v", StringComparison.OrdinalIgnoreCase)) is not string line)
        {
            loader = MissingLibrary(run);
            cpuReference = loader ?? EngineProblem.Of("sox_not_sox_ng2");
            problems.Add(cpuReference);
        }
        else
        {
            version = line.Substring(line.IndexOf("sox_ng2 v", StringComparison.OrdinalIgnoreCase)).Trim();
            cpuReference = await VerifyCapabilitiesAsync(path, problems, effects, formats, codecs, logger, cancellation);
            try
            {
                await using FileStream file = File.OpenRead(path);
                if (file.Length > ExecutableLimit)
                    throw new IOException($"not a regular file of at most {ExecutableLimit} bytes");

                fingerprint = $"sox-sha256-v1:{await Support.Sha256HexAsync(file, cancellation)}";
            }
            catch (Exception error)
            {
                if (error is not IOException && error is not UnauthorizedAccessException)
                    throw;

                problems.Add(EngineProblem.Of("sox_unreadable") with { Detail = error.Message });
            }
        }
        return new SoxEngine(path, version, problems, effects, formats, codecs, cpuReference, loader, fingerprint);
    }

    /// <summary>
    /// Fails with the reason when the chains cannot compute in double-double on the CPU
    /// </summary>
    /// <exception cref="InvalidOperationException">The double-double computation is unavailable</exception>
    public void EnsureCpuReference()
    {
        this.EnsureReady();
        if (this.CpuReferenceProblem is EngineProblem problem)
            throw new InvalidOperationException($"the CPU reference computation is unavailable: {problem}");
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Fails with the verification problems when the engine is not ready
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine failed its verification</exception>
    internal void EnsureReady()
    {
        if (!this.Ready)
            throw new InvalidOperationException($"SoX failed startup verification: {string.Join("; ", this.Problems)}");
    }

    /// <summary>
    /// An optional effect the verification did not find
    /// </summary>
    /// <param name="effect">The name of the effect</param>
    /// <returns>Whether the effect is optional and the verification did not find it</returns>
    internal bool Lacks(string effect) => s_optionalEffects.Contains(effect) && !this.Effects.Contains(effect);

    /// <summary>
    /// Whether <paramref name="help"/>, the output of <c>--help-effect</c>, is the usage of <paramref name="effect"/>:
    /// the usage starts with a line that is the effect name, alone or followed by its arguments
    /// </summary>
    /// <param name="help">The output of <c>--help-effect</c>; <see langword="null"/> when the run gave none</param>
    /// <param name="effect">The name of the effect</param>
    /// <returns>Whether the output is the usage of the effect</returns>
    internal static bool DescribesEffect([NotNullWhen(true)] string? help, string effect)
    {
        if (help is null)
            return false;

        ReadOnlySpan<char> line = help.AsSpan().TrimStart();
        int end = line.IndexOf('\n');
        line = (end < 0 ? line : line.Slice(0, end)).TrimEnd();
        return line.StartsWith(effect, StringComparison.Ordinal) && (line.Length == effect.Length || line[effect.Length] == ' ');
    }

    /// <summary>
    /// The combined stdout and stderr of a short informational run, without the inherited <c>SOX_OPTS</c>, with its
    /// exit status; <see langword="null"/> when the run cannot start, does not end in time or its output cannot be
    /// read. Usage requests may exit non-zero.
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="arguments">The arguments of the run</param>
    /// <param name="logger">The log of the run</param>
    /// <param name="cancellation">Kills the process that is still running</param>
    /// <returns>The run; <see langword="null"/> when it cannot start, does not end in time or its output cannot be read</returns>
    internal static async Task<UsageRun?> UsageAsync(string path, string[] arguments, ILogger logger, CancellationToken cancellation)
    {
        using Process process = new Process { StartInfo = StartInfo(path, arguments) };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            SoxLog.NotStarted(logger, path, exception.Message);
            return null;
        }
        SoxLog.Started(logger, process);
        process.StandardInput.Close();
        Task<byte[]> output = ReadBoundedAsync(process.StandardOutput.BaseStream, DiagnosticsLimit);
        Task<byte[]> error = ReadBoundedAsync(process.StandardError.BaseStream, DiagnosticsLimit);
        bool reaped = await WaitOrKillAsync(process, s_probeRun, cancellation);
        byte[] text;
        try
        {
            text = [.. await output.WaitAsync(ProbeReap), .. await error.WaitAsync(ProbeReap)];
        }
        catch (Exception exception)
        {
            if (exception is not TimeoutException && exception is not IOException)
                throw;
            SoxLog.OutputLost(logger, process.Id, exception.Message);
            return null;
        }
        if (!reaped)
            return null;
        // A usage request may exit non-zero: the output says whether the executable has what was asked, and its help
        // text stays out of the log
        SoxLog.Exited(logger, process.Id, process.ExitCode, string.Empty);
        return new UsageRun(Encoding.UTF8.GetString(text), process.ExitCode);
    }

    /// <summary>
    /// Runs the executable to its end and keeps its output up to one byte past the limits, so that the caller can tell
    /// an output that exceeds them. A run past <paramref name="budget"/>, or cancelled, is killed.
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="arguments">The arguments of the run</param>
    /// <param name="limit">
    /// The most bytes of stdout the caller accepts; those of stderr are <see cref="DiagnosticsLimit"/>
    /// </param>
    /// <param name="budget">Time the run has to finish</param>
    /// <param name="logger">The log of the run</param>
    /// <param name="cancellation">Kills the run</param>
    /// <returns>The run; <see langword="null"/> when it was killed</returns>
    /// <exception cref="Win32Exception">The executable cannot start</exception>
    /// <exception cref="TimeoutException">The output did not end with the process</exception>
    /// <exception cref="IOException">The output cannot be read</exception>
    internal static async Task<BoundedRun?> RunAsync(
        string path,
        IEnumerable<string> arguments,
        int limit,
        TimeSpan budget,
        ILogger logger,
        CancellationToken cancellation)
    {
        using Process process = new Process { StartInfo = StartInfo(path, arguments) };
        process.Start();
        SoxLog.Started(logger, process);
        process.StandardInput.Close();
        Task<byte[]> output = ReadAtMostAsync(process.StandardOutput.BaseStream, limit + 1);
        Task<byte[]> diagnostics = ReadAtMostAsync(process.StandardError.BaseStream, DiagnosticsLimit + 1);
        if (!await WaitOrKillAsync(process, budget, cancellation))
            return null;

        byte[] stdout = await output.WaitAsync(ProbeReap);
        byte[] stderr = await diagnostics.WaitAsync(ProbeReap);
        return new BoundedRun(process.Id, process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// A run of the executable without a shell, with every stream redirected and no <c>SOX_OPTS</c>
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="arguments">The arguments of the run</param>
    /// <returns>The start information of the run</returns>
    internal static ProcessStartInfo StartInfo(string path, IEnumerable<string> arguments)
    {
        ProcessStartInfo info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment.Remove("SOX_OPTS");
        return info;
    }

    /// <summary>
    /// Waits for the process to exit within <paramref name="limit"/>; past it, or on cancellation, kills it and
    /// waits <see cref="ProbeReap"/> for it. Tells whether the process exited by itself.
    /// </summary>
    /// <param name="process">The started process</param>
    /// <param name="limit">Time the process has to exit</param>
    /// <param name="cancellation">Kills the process</param>
    /// <returns>Whether the process exited by itself</returns>
    internal static async Task<bool> WaitOrKillAsync(Process process, TimeSpan limit, CancellationToken cancellation)
    {
        try
        {
            await process.WaitForExitAsync(cancellation).WaitAsync(limit, cancellation);
            return true;
        }
        catch (Exception exception)
        {
            if (exception is not TimeoutException && exception is not OperationCanceledException)
                throw;

            try
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(ProbeReap);
            }
            catch (Exception reap)
            {
                // The process exited in the meantime, or does not die: it is left behind either way
                if (reap is not InvalidOperationException && reap is not TimeoutException && reap is not Win32Exception)
                    throw;
            }
            return false;
        }
    }

    /// <summary>
    /// Reads to the end, keeping at most <paramref name="limit"/> bytes
    /// </summary>
    /// <returns>The first bytes of the stream, at most <paramref name="limit"/></returns>
    /// <param name="stream">The stream to read</param>
    /// <param name="limit">The most bytes kept</param>
    internal static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit)
    {
        using MemoryStream kept = new MemoryStream();
        byte[] buffer = new byte[1024];
        int count;
        while ((count = await stream.ReadAsync(buffer)) > 0)
        {
            kept.Write(buffer, 0, Math.Min(count, limit - (int)kept.Length));
        }

        return kept.ToArray();
    }

    /// <summary>
    /// Reads at most <paramref name="limit"/> bytes and closes the stream: a writer with more to say gets a broken
    /// pipe instead of filling memory
    /// </summary>
    /// <returns>The bytes read, at most <paramref name="limit"/></returns>
    /// <param name="stream">The stream to read, closed afterwards</param>
    /// <param name="limit">The most bytes read</param>
    internal static async Task<byte[]> ReadAtMostAsync(Stream stream, int limit)
    {
        await using (stream)
        {
            using MemoryStream kept = new MemoryStream();
            byte[] buffer = new byte[64 * 1024];
            int count;
            while (kept.Length < limit && (count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - (int)kept.Length)))) > 0)
            {
                kept.Write(buffer, 0, count);
            }

            return kept.ToArray();
        }
    }

    /// <summary>
    /// The stderr of a finished probe, once its output readers are done; empty when they time out or fail
    /// </summary>
    /// <param name="output">The reader of stdout</param>
    /// <param name="error">The reader of stderr</param>
    /// <returns>The stderr, decoded as UTF-8; empty when the readers time out or fail</returns>
    internal static async Task<string> ReadStderrAsync(Task output, Task<byte[]> error)
    {
        try
        {
            await output.WaitAsync(ProbeReap);
            return Encoding.UTF8.GetString(await error.WaitAsync(ProbeReap));
        }
        catch (TimeoutException)
        {
            return "";
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>
    /// The error sox_ng2 printed after <c>FAIL</c> on <paramref name="stderr"/>, or the whole of it when there is none
    /// </summary>
    /// <param name="stderr">The stderr of the run</param>
    /// <returns>The error, trimmed</returns>
    internal static string FailureReason(string stderr)
    {
        foreach (string line in stderr.Split('\n'))
        {
            int at = line.IndexOf("FAIL", StringComparison.Ordinal);
            if (at >= 0)
                return line.Substring(at + "FAIL".Length).Trim();
        }
        return stderr.Trim();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The problem of an executable that the dynamic loader could not start because a shared library is missing,
    /// from the run that printed <paramref name="run"/>: <c>sox_missing_library</c> with the library the loader
    /// names, on Linux with glibc, FreeBSD and macOS; <c>sox_missing_dll</c> for the Windows exit status
    /// <c>STATUS_DLL_NOT_FOUND</c>, which names none. <see langword="null"/> for any other failure.
    /// </summary>
    /// <param name="run">The run of the executable</param>
    /// <returns>The problem; <see langword="null"/> for any other failure</returns>
    private static EngineProblem? MissingLibrary(UsageRun run)
    {
        if (run.ExitCode == DllNotFoundStatus)
            return EngineProblem.Of("sox_missing_dll");

        foreach (string line in run.Output.Split('\n'))
        {
            // glibc: "<program>: error while loading shared libraries: <library>: cannot open shared object file: ..."
            // FreeBSD: "ld-elf.so.1: Shared object "<library>" not found, required by "<program>""
            // macOS: "dyld[<pid>]: Library not loaded: <install name>", shown by its file name
            string? library = null;
            int at = line.IndexOf("error while loading shared libraries: ", StringComparison.Ordinal);
            int end = line.IndexOf(": cannot open shared object file", StringComparison.Ordinal);
            if (at >= 0 && end > at)
            {
                at += "error while loading shared libraries: ".Length;
                library = line.Substring(at, end - at);
            }
            at = line.IndexOf("Shared object \"", StringComparison.Ordinal);
            end = line.IndexOf("\" not found", StringComparison.Ordinal);
            if (at >= 0 && end > at)
            {
                at += "Shared object \"".Length;
                library = line.Substring(at, end - at);
            }
            at = line.IndexOf("Library not loaded: ", StringComparison.Ordinal);
            if (at >= 0)
                library = System.IO.Path.GetFileName(line.Substring(at + "Library not loaded: ".Length).Trim());

            if (!string.IsNullOrEmpty(library))
                return EngineProblem.Of("sox_missing_library", new ErrorParameter("library", library)) with { Detail = line.Trim() };
        }
        return null;
    }

    /// <summary>
    /// Checks the global options, the codecs, the effects and the formats, and runs the test chain of the
    /// double-double computation, whose failure it returns. The probes run concurrently, so an unresponsive
    /// executable delays the verification by one timeout.
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="problems">Receives the failed checks</param>
    /// <param name="effects">Receives the effects found</param>
    /// <param name="readableFormats">Receives the formats the executable reads</param>
    /// <param name="codecs">Receives the codecs of the general help</param>
    /// <param name="logger">The log of the runs</param>
    /// <param name="cancellation">Kills the probes that are still running</param>
    /// <returns>Why the double-double test chain failed; <see langword="null"/> when it ran</returns>
    private static async Task<EngineProblem?> VerifyCapabilitiesAsync(
        string path,
        List<EngineProblem> problems,
        List<string> effects,
        List<string> readableFormats,
        List<string> codecs,
        ILogger logger,
        CancellationToken cancellation)
    {
        string[] formats = [.. s_requiredFormats, .. s_optionalFormats];
        string[][] requests =
        [
            ["--help"],
            .. s_requiredEffects.Select(effect => new[] { "--help-effect", effect.Effect }),
            .. s_optionalEffects.Select(effect => new[] { "--help-effect", effect }),
            .. formats.Select(format => new[] { "--help-format", format }),
        ];

        Task<EngineProblem?> cpuReference = CpuReferenceAsync(path, logger, cancellation);
        string?[] outputs = (await Task.WhenAll(requests.Select(request => UsageAsync(path, request, logger, cancellation))))
            .Select(run => run?.Output).ToArray();

        if (outputs[0] is string help)
        {
            problems.AddRange(s_globalOptions.Where(option => !help.Contains(option, StringComparison.Ordinal))
                .Select(option => EngineProblem.Of("sox_missing_option", new ErrorParameter("option", option))));
            string? list = help.Split('\n').FirstOrDefault(line => line.StartsWith("AUDIO CODECS:", StringComparison.Ordinal));
            if (list is null)
            {
                problems.Add(EngineProblem.Of("sox_no_codecs"));
            }
            else
            {
                codecs.AddRange(list.Substring("AUDIO CODECS:".Length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }
        }
        else
        {
            problems.Add(EngineProblem.Of("sox_help_unreadable"));
        }

        int next = 1;
        foreach (RequiredEffect required in s_requiredEffects)
        {
            string? effectHelp = outputs[next++];
            if (DescribesEffect(effectHelp, required.Effect))
            {
                effects.Add(required.Effect);
                problems.AddRange(required.Tokens.Where(token => !effectHelp.Contains(token, StringComparison.Ordinal))
                    .Select(token => EngineProblem.Of("sox_effect_option", new ErrorParameter("effect", required.Effect), new ErrorParameter("option", token))));
            }
            else
            {
                problems.Add(EngineProblem.Of("sox_missing_effect", new ErrorParameter("effect", required.Effect)));
            }
        }
        foreach (string effect in s_optionalEffects)
        {
            if (DescribesEffect(outputs[next++], effect))
                effects.Add(effect);
        }
        foreach (string format in formats)
        {
            // `--help-format` says `Reads: yes` for a format it decodes
            string? formatHelp = outputs[next++];
            bool readable = false;
            if (formatHelp is not null)
            {
                foreach (string line in formatHelp.Split('\n'))
                {
                    string[] pair = line.Split(':', 2);
                    if (pair.Length == 2
                        && pair[0].Trim().Equals("Reads", StringComparison.OrdinalIgnoreCase)
                        && pair[1].Trim().Equals("yes", StringComparison.OrdinalIgnoreCase))
                    {
                        readable = true;
                        break;
                    }
                }
            }
            if (readable)
            {
                readableFormats.Add(format);
            }
            else if (s_requiredFormats.Contains(format))
            {
                problems.Add(EngineProblem.Of("sox_missing_format", new ErrorParameter("format", format)));
            }
        }
        return await cpuReference;
    }

    /// <summary>
    /// Runs the test chain of the double-double computation and returns why it failed, <see langword="null"/> when it
    /// ran. The reason is the error sox_ng2 printed after <c>FAIL</c>, or the whole of stderr.
    /// </summary>
    /// <param name="path">The executable</param>
    /// <param name="logger">The log of the run</param>
    /// <param name="cancellation">Kills the process that is still running</param>
    /// <returns>Why the test chain failed; <see langword="null"/> when it ran</returns>
    private static async Task<EngineProblem?> CpuReferenceAsync(string path, ILogger logger, CancellationToken cancellation)
    {
        using Process process = new Process { StartInfo = StartInfo(path, s_cpuReferenceProbe) };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            return EngineProblem.Of("cpu_reference_not_started") with { Detail = exception.Message };
        }
        SoxLog.Started(logger, process);
        process.StandardInput.Close();
        Task output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellation);
        Task<byte[]> error = ReadBoundedAsync(process.StandardError.BaseStream, DiagnosticsLimit);
        if (!await WaitOrKillAsync(process, s_probeRun, cancellation))
            return EngineProblem.Of("cpu_reference_timeout");

        string stderr = await ReadStderrAsync(output, error);
        if (process.ExitCode == 0)
        {
            SoxLog.Exited(logger, process.Id, process.ExitCode, stderr.Trim());
            return null;
        }
        SoxLog.Failed(logger, process.Id, process.ExitCode, stderr.Trim());

        string failure = FailureReason(stderr);
        return EngineProblem.Of("cpu_reference_failed", new ErrorParameter("status", process.ExitCode)) with { Detail = string.IsNullOrEmpty(failure) ? null : failure };
    }

    #endregion

    #region Properties

    /// <summary>
    /// The executable
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Decodings and generations of FIR impulses running at once
    /// </summary>
    internal SemaphoreSlim ImpulseJobs { get; } = new SemaphoreSlim(ApiJobs);

    /// <summary>
    /// Frequency response analyses running at once
    /// </summary>
    internal SemaphoreSlim AnalysisJobs { get; } = new SemaphoreSlim(ApiJobs);

    /// <summary>
    /// Content identity of the verified executable, part of every cache key derived from SoX output
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine failed its verification</exception>
    internal string Fingerprint
    {
        get
        {
            this.EnsureReady();
            return this._fingerprint;
        }
    }

    /// <summary>
    /// Whether every check passed: without it no track plays
    /// </summary>
    public bool Ready => this.Problems.Count == 0;

    /// <summary>
    /// The version the executable declares, such as <c>SoX_ng2 v15.0.0</c>
    /// </summary>
    public string Version { get; }

    /// <summary>
    /// The failed checks; empty when the engine is ready
    /// </summary>
    public IReadOnlyList<EngineProblem> Problems { get; }

    /// <summary>
    /// The effects found, the optional ones included
    /// </summary>
    public IReadOnlyList<string> Effects { get; }

    /// <summary>
    /// The formats the executable reads, the optional source decoders included
    /// </summary>
    public IReadOnlyList<string> Formats { get; }

    /// <summary>
    /// The codecs the containers decode with, from the general help
    /// </summary>
    public IReadOnlyList<string> Codecs { get; }

    /// <summary>
    /// Why the chains cannot compute in double-double on the CPU: the error of the test chain, or the first failed
    /// check when the executable does not start or is not sox_ng2. <see langword="null"/> when the test chain ran.
    /// </summary>
    public EngineProblem? CpuReferenceProblem { get; }

    /// <summary>
    /// Why the dynamic loader could not start the executable: the missing library or DLL. <see langword="null"/>
    /// when it started.
    /// </summary>
    internal EngineProblem? LoaderProblem { get; }

    #endregion

    #region Nested classes

    /// <summary>
    /// An effect the profile compiler and the pipelines emit, with the usage tokens they rely on
    /// </summary>
    /// <param name="Effect">The name of the effect</param>
    /// <param name="Tokens">The tokens its usage must list</param>
    private sealed record RequiredEffect(string Effect, string[] Tokens);

    /// <summary>
    /// A finished informational run
    /// </summary>
    /// <param name="Output">The combined stdout and stderr</param>
    /// <param name="ExitCode">The exit status</param>
    internal sealed record UsageRun(string Output, int ExitCode);

    /// <summary>
    /// A finished run whose output has a limit
    /// </summary>
    /// <param name="ProcessId">The id the process had</param>
    /// <param name="ExitCode">The exit status</param>
    /// <param name="Output">The stdout, up to one byte past its limit</param>
    /// <param name="Diagnostics">The stderr, up to one byte past <see cref="DiagnosticsLimit"/></param>
    internal sealed record BoundedRun(int ProcessId, int ExitCode, byte[] Output, byte[] Diagnostics);

    #endregion
}
