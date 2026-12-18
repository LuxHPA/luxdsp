// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LuxDsp.Tray;

/// <summary>
/// The Windows job object that holds the server and its child processes: the system ends them when the tray app ends,
/// because its handle is the last one of the job and the job kills its processes when it closes
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsJob
{
    #region Constants

    /// <summary>
    /// <c>JobObjectExtendedLimitInformation</c>, the class of the limits of <see cref="SetInformationJobObject"/>
    /// </summary>
    private const int EXTENDED_LIMIT_INFORMATION = 9;

    /// <summary>
    /// <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>
    /// </summary>
    private const uint KILL_ON_JOB_CLOSE = 0x2000;

    #endregion

    #region Static fields

    /// <summary>
    /// The job, created at the first process; its handle stays open for the life of the tray app
    /// </summary>
    private static IntPtr s_job;

    #endregion

    #region Public methods

    /// <summary>
    /// Puts <paramref name="process"/> in the job
    /// </summary>
    /// <param name="process">A process just started</param>
    /// <exception cref="Win32Exception">The system refused to create the job or to add the process</exception>
    public static void Assign(Process process)
    {
        if (s_job == IntPtr.Zero)
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            ExtendedLimitInformation limits = new ExtendedLimitInformation();
            limits.BasicLimitInformation.LimitFlags = KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, EXTENDED_LIMIT_INFORMATION, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            s_job = job;
        }
        if (!AssignProcessToJobObject(s_job, process.Handle))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    #endregion

    #region Private methods

    /// <summary>
    /// <c>CreateJobObjectW</c>
    /// </summary>
    /// <param name="attributes">The security attributes, none</param>
    /// <param name="name">The name of the job, none</param>
    /// <returns>The handle of the job, or zero on failure</returns>
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    /// <summary>
    /// <c>SetInformationJobObject</c> with the extended limits
    /// </summary>
    /// <param name="job">The handle of the job</param>
    /// <param name="informationClass">The class of the information, <see cref="EXTENDED_LIMIT_INFORMATION"/></param>
    /// <param name="information">The limits</param>
    /// <param name="length">The size of the limits</param>
    /// <returns>Whether the system set the limits</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, ref ExtendedLimitInformation information, uint length);

    /// <summary>
    /// <c>AssignProcessToJobObject</c>
    /// </summary>
    /// <param name="job">The handle of the job</param>
    /// <param name="process">The handle of the process</param>
    /// <returns>Whether the system added the process</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    #endregion

    #region Nested classes

    /// <summary>
    /// <c>JOBOBJECT_BASIC_LIMIT_INFORMATION</c>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        #region Fields

        /// <summary>
        /// <c>PerProcessUserTimeLimit</c>
        /// </summary>
        public long PerProcessUserTimeLimit;

        /// <summary>
        /// <c>PerJobUserTimeLimit</c>
        /// </summary>
        public long PerJobUserTimeLimit;

        /// <summary>
        /// <c>LimitFlags</c>
        /// </summary>
        public uint LimitFlags;

        /// <summary>
        /// <c>MinimumWorkingSetSize</c>
        /// </summary>
        public UIntPtr MinimumWorkingSetSize;

        /// <summary>
        /// <c>MaximumWorkingSetSize</c>
        /// </summary>
        public UIntPtr MaximumWorkingSetSize;

        /// <summary>
        /// <c>ActiveProcessLimit</c>
        /// </summary>
        public uint ActiveProcessLimit;

        /// <summary>
        /// <c>Affinity</c>
        /// </summary>
        public UIntPtr Affinity;

        /// <summary>
        /// <c>PriorityClass</c>
        /// </summary>
        public uint PriorityClass;

        /// <summary>
        /// <c>SchedulingClass</c>
        /// </summary>
        public uint SchedulingClass;

        #endregion
    }

    /// <summary>
    /// <c>IO_COUNTERS</c>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        #region Fields

        /// <summary>
        /// <c>ReadOperationCount</c>
        /// </summary>
        public ulong ReadOperationCount;

        /// <summary>
        /// <c>WriteOperationCount</c>
        /// </summary>
        public ulong WriteOperationCount;

        /// <summary>
        /// <c>OtherOperationCount</c>
        /// </summary>
        public ulong OtherOperationCount;

        /// <summary>
        /// <c>ReadTransferCount</c>
        /// </summary>
        public ulong ReadTransferCount;

        /// <summary>
        /// <c>WriteTransferCount</c>
        /// </summary>
        public ulong WriteTransferCount;

        /// <summary>
        /// <c>OtherTransferCount</c>
        /// </summary>
        public ulong OtherTransferCount;

        #endregion
    }

    /// <summary>
    /// <c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        #region Fields

        /// <summary>
        /// <c>BasicLimitInformation</c>
        /// </summary>
        public BasicLimitInformation BasicLimitInformation;

        /// <summary>
        /// <c>IoInfo</c>
        /// </summary>
        public IoCounters IoInfo;

        /// <summary>
        /// <c>ProcessMemoryLimit</c>
        /// </summary>
        public UIntPtr ProcessMemoryLimit;

        /// <summary>
        /// <c>JobMemoryLimit</c>
        /// </summary>
        public UIntPtr JobMemoryLimit;

        /// <summary>
        /// <c>PeakProcessMemoryUsed</c>
        /// </summary>
        public UIntPtr PeakProcessMemoryUsed;

        /// <summary>
        /// <c>PeakJobMemoryUsed</c>
        /// </summary>
        public UIntPtr PeakJobMemoryUsed;

        #endregion
    }

    #endregion
}
