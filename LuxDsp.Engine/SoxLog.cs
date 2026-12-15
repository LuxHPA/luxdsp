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

    #endregion
}
