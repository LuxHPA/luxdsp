// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// A task of the pipeline with the token that aborts it
/// </summary>
internal class JoinHandle
{
    #region Fields

    /// <summary>
    /// Cancels the token of the task
    /// </summary>
    private readonly CancellationTokenSource _abort;

    /// <summary>
    /// The token of the task has been freed
    /// </summary>
    private bool _released;

    #endregion

    #region Constructor

    /// <summary>
    /// A handle on <paramref name="task"/>, which stops when <paramref name="abort"/> is cancelled
    /// </summary>
    /// <param name="task">The running task</param>
    /// <param name="abort">Cancels the token of the task</param>
    protected JoinHandle(Task task, CancellationTokenSource abort)
    {
        this.Task = task;
        this._abort = abort;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts <paramref name="body"/> with a token cancelled by <see cref="Abort"/> or by <paramref name="parent"/>
    /// </summary>
    /// <param name="body">The task to run</param>
    /// <param name="parent">Also cancels the token of the task</param>
    /// <returns>The handle of the running task</returns>
    public static JoinHandle Spawn(Func<CancellationToken, Task> body, CancellationToken parent = default)
    {
        CancellationTokenSource abort = CancellationTokenSource.CreateLinkedTokenSource(parent);
        return new JoinHandle(Task.Run(() => body(abort.Token)), abort);
    }

    /// <summary>
    /// Asks the task to stop at its next wait; a joined task is left as it is
    /// </summary>
    public void Abort()
    {
        if (!this._released)
            this._abort.Cancel();
    }

    /// <summary>
    /// Frees the token of the task, once it has ended
    /// </summary>
    public void Release()
    {
        this._released = true;
        this._abort.Dispose();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The running task
    /// </summary>
    public Task Task { get; }

    /// <summary>
    /// Whether the task has ended
    /// </summary>
    public bool IsFinished => this.Task.IsCompleted;

    #endregion
}

/// <summary>
/// A task of the pipeline that returns a <typeparamref name="T"/>
/// </summary>
/// <typeparam name="T">What the task returns</typeparam>
internal sealed class JoinHandle<T> : JoinHandle
{
    #region Constructor

    /// <summary>
    /// A handle on <paramref name="task"/>, which stops when <paramref name="abort"/> is cancelled
    /// </summary>
    /// <param name="task">The running task</param>
    /// <param name="abort">Cancels the token of the task</param>
    private JoinHandle(Task<T> task, CancellationTokenSource abort)
        : base(task, abort)
    {
        this.Task = task;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts <paramref name="body"/> with a token cancelled by <see cref="JoinHandle.Abort"/> or by <paramref name="parent"/>
    /// </summary>
    /// <param name="body">The task to run</param>
    /// <param name="parent">Also cancels the token of the task</param>
    /// <returns>The handle of the running task</returns>
    public static JoinHandle<T> Spawn(Func<CancellationToken, Task<T>> body, CancellationToken parent = default)
    {
        CancellationTokenSource abort = CancellationTokenSource.CreateLinkedTokenSource(parent);
        return new JoinHandle<T>(System.Threading.Tasks.Task.Run(() => body(abort.Token)), abort);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The running task
    /// </summary>
    public new Task<T> Task { get; }

    #endregion
}

/// <summary>
/// How a SoX child ended
/// </summary>
/// <param name="ExitCode">The exit code; a child killed by a signal has a nonzero one</param>
/// <param name="Stderr">The stderr kept</param>
internal sealed record Exit(int ExitCode, string Stderr)
{
    #region Public methods

    /// <summary>
    /// Fails with the stderr when the child did not succeed
    /// </summary>
    /// <param name="label">What the child was, as the message names it</param>
    /// <exception cref="InvalidOperationException">The child failed</exception>
    public void Check(string label)
    {
        if (!this.Success)
            throw new InvalidOperationException($"{label} failed: {this.Stderr.Trim()}");
    }

    #endregion

    #region Properties

    /// <summary>
    /// Whether the child succeeded
    /// </summary>
    public bool Success => this.ExitCode == 0;

    #endregion
}

/// <summary>
/// A SoX child just started, with the pipes the caller writes and reads
/// </summary>
/// <param name="Child">The child</param>
/// <param name="Stdin">Its standard input</param>
/// <param name="Stdout">Its standard output</param>
internal sealed record SpawnedSox(SoxChild Child, System.IO.Stream Stdin, System.IO.Stream Stdout);

/// <summary>
/// A SoX child with its stderr collected in the background. It must end in <see cref="FinishAsync"/>; disposing it
/// kills a child still running.
/// </summary>
internal sealed class SoxChild : IDisposable
{
    #region Fields

    /// <summary>
    /// The SoX process
    /// </summary>
    private readonly Process _process;

    /// <summary>
    /// The pipes of the child: the process leaves the ones read by hand open when it is disposed
    /// </summary>
    private readonly System.IO.Stream[] _pipes;

    /// <summary>
    /// Collects the stderr of the child; returns what is kept of it
    /// </summary>
    private readonly JoinHandle<byte[]> _stderr;

    /// <summary>
    /// The log of the player the child works for
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// The child <paramref name="process"/>, with its <paramref name="pipes"/> and the task that collects its stderr
    /// </summary>
    /// <param name="process">The SoX process</param>
    /// <param name="pipes">Its standard input, output and error</param>
    /// <param name="stderr">Collects its stderr</param>
    /// <param name="logger">The log of the player the child works for</param>
    private SoxChild(Process process, System.IO.Stream[] pipes, JoinHandle<byte[]> stderr, ILogger logger)
    {
        this._process = process;
        this._pipes = pipes;
        this._stderr = stderr;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts SoX with <paramref name="command"/>, see <see cref="Invocation.Command"/>, piped on all three streams
    /// and without the inherited <c>SOX_OPTS</c>. With <paramref name="progress"/>, the run shows its progress
    /// (<c>-S</c> among the arguments): the clipped samples it counts go to <paramref name="progress"/> as they grow,
    /// and the progress lines and the description of the files stay out of the stderr kept.
    /// </summary>
    /// <param name="command">The command line: the executable, then its arguments</param>
    /// <param name="progress">Takes the clipped samples of a run with progress</param>
    /// <param name="logger">The log of the player the child works for, which gets its exit</param>
    /// <returns>The child and its pipes</returns>
    /// <exception cref="InvalidOperationException">SoX could not be started</exception>
    public static SpawnedSox Spawn(IReadOnlyList<string> command, ChainProbe? progress, ILogger logger)
    {
        Process process = new Process { StartInfo = SoxEngine.StartInfo(command[0], command.Skip(1)) };
        try
        {
            process.Start();
        }
        catch (Exception error)
        {
            if (!(error is Win32Exception || error is IOException))
                throw;
            process.Dispose();
            throw new InvalidOperationException(error.Message, error);
        }
        SoxLog.Started(logger, process);
        System.IO.Stream stdin = process.StandardInput.BaseStream;
        System.IO.Stream stdout = process.StandardOutput.BaseStream;
        System.IO.Stream stderr = process.StandardError.BaseStream;
        SoxChild child = new SoxChild(
            process,
            [stdin, stdout, stderr],
            JoinHandle<byte[]>.Spawn(token => PipelineProcess.CollectStderrAsync(stderr, progress, token)),
            logger);
        return new SpawnedSox(child, stdin, stdout);
    }

    /// <summary>
    /// Waits for the child, killing it first when <paramref name="terminate"/>; a child that does not exit within the
    /// cleanup budget is killed and reaped. Its exit goes to the log: a failure of a child not killed as a warning
    /// </summary>
    /// <param name="terminate">Kill the child first</param>
    /// <returns>Its exit code and the stderr kept</returns>
    /// <exception cref="InvalidOperationException">The child could not be reaped</exception>
    public async Task<Exit> FinishAsync(bool terminate)
    {
        if (terminate)
            this.Kill();
        if (!await this.ReapAsync())
        {
            this.Kill();
            if (!await this.ReapAsync())
            {
                SoxLog.NotReaped(this._logger, this._process.Id);
                throw new InvalidOperationException("SoX child could not be reaped");
            }
        }
        string stderr = await PipelineProcess.JoinWithinAsync(this._stderr, PipelineProcess.ProcessCleanupBudget) && this._stderr.Task.IsCompletedSuccessfully
            ? Encoding.UTF8.GetString(this._stderr.Task.Result)
            : string.Empty;
        Exit exit = new Exit(this._process.ExitCode, stderr);
        if (exit.Success || terminate)
            SoxLog.Exited(this._logger, this._process.Id, exit.ExitCode, stderr.Trim());
        else
            SoxLog.Failed(this._logger, this._process.Id, exit.ExitCode, stderr.Trim());
        return exit;
    }

    /// <summary>
    /// Kills the child if it still runs, and frees the process and its pipes
    /// </summary>
    public void Dispose()
    {
        this.Kill();
        this._stderr.Abort();
        foreach (System.IO.Stream pipe in this._pipes)
            pipe.Dispose();
        this._process.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Waits for the exit within the cleanup budget
    /// </summary>
    /// <returns>Whether the child exited</returns>
    private async Task<bool> ReapAsync()
    {
        using CancellationTokenSource budget = new CancellationTokenSource(PipelineProcess.ProcessCleanupBudget);
        try
        {
            await this._process.WaitForExitAsync(budget.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Kills the child; one that has exited already is left as it is
    /// </summary>
    private void Kill()
    {
        try
        {
            this._process.Kill();
        }
        catch (Exception error)
        {
            // An InvalidOperationException or a Win32Exception means the child exited in the meantime
            if (!(error is InvalidOperationException || error is Win32Exception))
                throw;
        }
    }

    #endregion
}

/// <summary>
/// SoX child processes of the pipeline and the time allowed to clean them up
/// </summary>
internal static class PipelineProcess
{
    #region Constants

    /// <summary>
    /// Bytes of SoX stderr kept for error messages
    /// </summary>
    private const int StderrLimit = 32 * 1024;

    /// <summary>
    /// Longest stderr line read from a run with progress
    /// </summary>
    private const int LineLimit = 4096;

    /// <summary>
    /// Characters of a progress line: SoX cuts it to the width of the terminal, 80 without one
    /// </summary>
    private const int ProgressWidth = 80;

    /// <summary>
    /// What a count in the progress of SoX may hold besides its digits
    /// </summary>
    private const NumberStyles SigfigsStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for a child or a helper task to end
    /// </summary>
    public static readonly TimeSpan ProcessCleanupBudget = TimeSpan.FromSeconds(12);

    /// <summary>
    /// The fields SoX describes a file with when it shows its progress
    /// </summary>
    private static readonly string[] s_fileDescription =
    [
        "Input File",
        "Output File",
        "Channels",
        "Sample Rate",
        "Precision",
        "Duration",
        "File Size",
        "Bit Rate",
        "Sample Encoding",
        "Endian Type",
        "Reverse Nibbles",
        "Reverse Bits",
        "Comment",
        "Comments",
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the stderr of a child to its end; a read error ends it as the end of the stream does. With
    /// <paramref name="progress"/>, the lines go through <see cref="ProgressLine"/>.
    /// </summary>
    /// <param name="stderr">The stderr of the child</param>
    /// <param name="progress">Takes the clipped samples of a run with progress</param>
    /// <param name="cancel">Stops the reads</param>
    /// <returns>What is kept of the stderr</returns>
    public static async Task<byte[]> CollectStderrAsync(System.IO.Stream stderr, ChainProbe? progress, CancellationToken cancel)
    {
        byte[] kept = new byte[StderrLimit];
        int keptLength = 0;
        byte[] line = new byte[LineLimit];
        int lineLength = 0;
        byte[] buffer = new byte[4096];
        while (true)
        {
            int count;
            try
            {
                count = await stderr.ReadAsync(buffer, cancel);
            }
            catch (IOException)
            {
                break;
            }
            if (count == 0)
                break;
            if (progress is null)
            {
                Keep(kept, ref keptLength, buffer.AsSpan(0, count));
                continue;
            }
            foreach (byte value in buffer.AsSpan(0, count))
            {
                if (value == (byte)'\r' || value == (byte)'\n')
                {
                    ProgressLine(line.AsSpan(0, lineLength), progress, kept, ref keptLength);
                    lineLength = 0;
                }
                else if (lineLength < LineLimit)
                {
                    line[lineLength++] = value;
                }
            }
        }
        if (progress is not null)
            ProgressLine(line.AsSpan(0, lineLength), progress, kept, ref keptLength);
        return kept.AsSpan(0, keptLength).ToArray();
    }

    /// <summary>
    /// The exact clipped counts SoX prints when a chain ends, per source
    /// </summary>
    /// <param name="stderr">The stderr of the chain</param>
    /// <returns>The counts, in the order printed</returns>
    public static List<Clip> Clips(string stderr)
    {
        List<Clip> clips = new List<Clip>();
        foreach (string line in ImpulseStorage.Lines(stderr))
        {
            int split = line.IndexOf(" clipped ", StringComparison.Ordinal);
            if (split < 0)
                continue;
            string before = line.Substring(0, split);
            string? count = line.Substring(split + " clipped ".Length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            // A count may carry a leading plus sign
            if (count is null || !ulong.TryParse(count.StartsWith('+') ? count.Substring(1) : count, NumberStyles.None, CultureInfo.InvariantCulture, out ulong samples))
                continue;
            ClipSource source;
            if (before.EndsWith("' output", StringComparison.Ordinal))
            {
                source = new ClipSource.Output();
            }
            else if (before.EndsWith("' input", StringComparison.Ordinal))
            {
                source = new ClipSource.Input();
            }
            else if (before.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is string effect)
            {
                source = new ClipSource.Effect(effect);
            }
            else
            {
                continue;
            }
            clips.Add(new Clip(source, samples));
        }
        return clips;
    }

    /// <summary>
    /// Joins a helper task within the cleanup budget, aborting it past that; rethrows the failure of the task
    /// </summary>
    /// <param name="task">The task to join</param>
    /// <exception cref="InvalidOperationException">The task did not end within the budget</exception>
    public static async Task JoinAsync(JoinHandle task)
    {
        if (!await JoinWithinAsync(task, ProcessCleanupBudget))
            throw new InvalidOperationException("pipeline task did not terminate");
        await task.Task;
    }

    /// <summary>
    /// Joins a helper task within the cleanup budget, aborting it past that
    /// </summary>
    /// <param name="task">The task to join</param>
    /// <returns>What the task returned</returns>
    /// <exception cref="InvalidOperationException">The task did not end within the budget</exception>
    public static async Task<T> JoinAsync<T>(JoinHandle<T> task)
    {
        await JoinAsync((JoinHandle)task);
        return await task.Task;
    }

    /// <summary>
    /// Joins <paramref name="task"/> within <paramref name="limit"/>; past that, aborts it, waits until it has stopped
    /// and answers <see langword="false"/>. The outcome of a joined task stays in <see cref="JoinHandle.Task"/>.
    /// </summary>
    /// <param name="task">The task to join</param>
    /// <param name="limit">The longest wait</param>
    /// <returns>Whether the task ended within <paramref name="limit"/></returns>
    public static async Task<bool> JoinWithinAsync(JoinHandle task, TimeSpan limit)
    {
        await task.Task.WaitAsync(limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        bool joined = task.IsFinished;
        if (!joined)
        {
            task.Abort();
            await task.Task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        task.Release();
        return joined;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Appends to the kept stderr up to <see cref="StderrLimit"/>
    /// </summary>
    /// <param name="kept">The kept stderr</param>
    /// <param name="keptLength">Bytes of <paramref name="kept"/> in use</param>
    /// <param name="bytes">The bytes to append</param>
    private static void Keep(byte[] kept, ref int keptLength, ReadOnlySpan<byte> bytes)
    {
        int taken = Math.Min(bytes.Length, StderrLimit - keptLength);
        bytes.Slice(0, taken).CopyTo(kept.AsSpan(keptLength));
        keptLength += taken;
    }

    /// <summary>
    /// One line of a run with progress: a progress line updates the count of clipped samples, and what SoX printed
    /// right after it on the same line is kept; the description of the files and the final <c>Done.</c> are dropped.
    /// A progress line cut before its count, as with a DSD input whose length the chain does not know, leaves the
    /// count unknown.
    /// </summary>
    /// <param name="line">The line, without its end</param>
    /// <param name="progress">Takes the clipped samples</param>
    /// <param name="kept">The kept stderr</param>
    /// <param name="keptLength">Bytes of <paramref name="kept"/> in use</param>
    private static void ProgressLine(ReadOnlySpan<byte> line, ChainProbe progress, byte[] kept, ref int keptLength)
    {
        ReadOnlySpan<byte> rest = line.Trim(AsciiWhitespace);
        if (rest.StartsWith("In:"u8))
        {
            int clip = rest.IndexOf("Clip:"u8);
            if (clip >= 0)
            {
                ReadOnlySpan<byte> after = rest.Slice(clip + "Clip:"u8.Length).TrimStart(AsciiWhitespace);
                int space = after.IndexOf((byte)' ');
                if (Sigfigs(space < 0 ? after : after.Slice(0, space)) is ulong samples)
                    progress.LiveClips(samples);
                rest = space < 0 ? [] : after.Slice(space).Trim(AsciiWhitespace);
            }
            else
            {
                progress.LiveClips(null);
                ReadOnlySpan<byte> start = line.TrimStart(AsciiWhitespace);
                rest = start.Length >= ProgressWidth ? start.Slice(ProgressWidth).Trim(AsciiWhitespace) : [];
            }
        }
        int separator = rest.IndexOf((byte)':');
        bool described = false;
        if (separator >= 0)
        {
            ReadOnlySpan<byte> key = rest.Slice(0, separator).TrimEnd(AsciiWhitespace);
            foreach (string field in s_fileDescription)
                described |= Ascii.Equals(key, field);
        }
        if (rest.IsEmpty || rest.SequenceEqual("Done."u8) || described)
            return;
        Keep(kept, ref keptLength, rest);
        Keep(kept, ref keptLength, "\n"u8);
    }

    /// <summary>
    /// A count as SoX shows it in its progress: three significant digits and a <c>k</c>, <c>M</c> or <c>G</c> multiplier
    /// </summary>
    /// <param name="text">The count as shown</param>
    /// <returns>The count, or <see langword="null"/> when it does not parse</returns>
    private static ulong? Sigfigs(ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty)
            return null;
        double scale = text[text.Length - 1] switch
        {
            (byte)'k' => 1e3,
            (byte)'M' => 1e6,
            (byte)'G' => 1e9,
            _ => 1.0,
        };
        ReadOnlySpan<byte> number = scale == 1.0 ? text : text.Slice(0, text.Length - 1);
        if (!double.TryParse(number, SigfigsStyles, CultureInfo.InvariantCulture, out double parsed))
            return null;
        double value = parsed * scale;
        // The conversion saturates past the largest count
        return double.IsFinite(value) && value >= 0.0 ? (ulong)Math.Round(value, MidpointRounding.AwayFromZero) : null;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Space, tab, line feed, vertical tab, form feed and carriage return
    /// </summary>
    private static ReadOnlySpan<byte> AsciiWhitespace => " \t\n\v\f\r"u8;

    #endregion
}
