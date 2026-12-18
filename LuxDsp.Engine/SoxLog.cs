// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace LuxDsp.Engine;

/// <summary>
/// The log of the SoX runs
/// </summary>
internal static partial class SoxLog
{
    #region Public methods

    /// <summary>
    /// A SoX run just started, with its command line as the process receives it, quoted for a POSIX shell
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="process">The started run</param>
    public static void Started(ILogger logger, Process process)
    {
        if (logger.IsEnabled(LogLevel.Debug))
            LogStarted(logger, process.Id, CommandLine.Posix([process.StartInfo.FileName, .. process.StartInfo.ArgumentList]));
    }

    /// <summary>
    /// A SoX run that ended as expected: with success, or killed by the server
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="pid">The process id of the run</param>
    /// <param name="code">The exit code</param>
    /// <param name="stderr">The stderr of the run</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "sox exited pid={Pid} code={Code} stderr={Stderr}")]
    public static partial void Exited(ILogger logger, int pid, int code, string stderr);

    /// <summary>
    /// A SoX run that failed
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="pid">The process id of the run</param>
    /// <param name="code">The exit code</param>
    /// <param name="stderr">The stderr of the run</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "sox failed pid={Pid} code={Code} stderr={Stderr}")]
    public static partial void Failed(ILogger logger, int pid, int code, string stderr);

    /// <summary>
    /// A SoX run that could not start
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="path">The executable</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "sox not started path={Path} error={Error}")]
    public static partial void NotStarted(ILogger logger, string path, string error);

    /// <summary>
    /// A SoX run whose output could not be read
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="pid">The process id of the run</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "sox output not read pid={Pid} error={Error}")]
    public static partial void OutputLost(ILogger logger, int pid, string error);

    /// <summary>
    /// A SoX child that did not exit after being killed
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="pid">The process id of the child</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "sox child could not be reaped pid={Pid}")]
    public static partial void NotReaped(ILogger logger, int pid);

    #endregion

    #region Private methods

    /// <summary>
    /// A SoX run that started
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="pid">The process id of the run</param>
    /// <param name="command">The command line of the run</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "sox started pid={Pid} command={Command}")]
    private static partial void LogStarted(ILogger logger, int pid, string command);

    #endregion
}
