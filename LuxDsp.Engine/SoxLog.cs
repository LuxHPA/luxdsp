using Microsoft.Extensions.Logging;

namespace LuxDsp.Engine;

/// <summary>
/// The log of the SoX runs
/// </summary>
internal static partial class SoxLog
{
    #region Public methods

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
}
