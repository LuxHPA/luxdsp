// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace LuxDsp.Tray;

/// <summary>
/// The server as a child process whose life is bound to the tray app. The tray app holds the standard input of the
/// server, which stops when it closes: on Quit, and when the tray app ends for any reason, because the system closes
/// the pipe. On Windows the server is also in a job object that the system ends with the tray app
/// </summary>
public sealed class ServerProcess
{
    #region Constants

    /// <summary>
    /// The prefix of the line with which the server reports on its standard error why it stopped
    /// </summary>
    private const string ERROR_PREFIX = "Error: ";

    #endregion

    #region Fields

    /// <summary>
    /// The process of the server
    /// </summary>
    private readonly Process _process;

    /// <summary>
    /// The last error the server reported on its standard error, <see langword="null"/> until one
    /// </summary>
    private string? _error;

    #endregion

    #region Constructor

    /// <summary>
    /// Wraps the process of the server, not started yet
    /// </summary>
    /// <param name="process">The process of the server</param>
    private ServerProcess(Process process)
    {
        this._process = process;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the server
    /// </summary>
    /// <param name="executable">The executable of the server</param>
    /// <param name="settings">The environment and the data folder of the server</param>
    /// <returns>The running server</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The process could not start or join the job object</exception>
    public static ServerProcess Start(string executable, ServerSettings settings)
    {
        ProcessStartInfo start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = settings.DataDirectory,
        };
        foreach (KeyValuePair<string, string> variable in settings.Variables)
            start.Environment[variable.Key] = variable.Value;
        Process process = new Process { StartInfo = start };
        ServerProcess server = new ServerProcess(process);
        // The log goes to its file: the standard output is only drained, so that the server never blocks on it
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not null && line.Data.StartsWith(ERROR_PREFIX, StringComparison.Ordinal))
                server._error = line.Data.Substring(ERROR_PREFIX.Length);
        };
        process.Start();
        if (OperatingSystem.IsWindows())
        {
            try
            {
                WindowsJob.Assign(process);
            }
            catch
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return server;
    }

    /// <summary>
    /// Stops the server in order, closing its standard input; past <paramref name="timeout"/> ends it with its child
    /// processes
    /// </summary>
    /// <param name="timeout">The time the server has to stop</param>
    public async Task StopAsync(TimeSpan timeout)
    {
        if (this._process.HasExited)
            return;
        this._process.StandardInput.Close();
        try
        {
            await this._process.WaitForExitAsync().WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            this._process.Kill(entireProcessTree: true);
            await this._process.WaitForExitAsync();
        }
    }

    /// <summary>
    /// Waits for the end of the server and of its output
    /// </summary>
    /// <returns>The exit code and the last error the server reported</returns>
    public async Task<ServerExit> WaitForExitAsync()
    {
        await this._process.WaitForExitAsync();
        return new ServerExit(this._process.ExitCode, this._error);
    }

    #endregion
}

/// <summary>
/// How the server ended
/// </summary>
/// <param name="Code">The exit code</param>
/// <param name="Error">The last error the server reported on its standard error, <see langword="null"/> without one</param>
public sealed record ServerExit(int Code, string? Error);
