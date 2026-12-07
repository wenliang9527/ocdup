using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ocdup.Launcher;

/// <summary>
/// Windows Job Object 封装（仅 Windows 调用）：KILL_ON_JOB_CLOSE——
/// 句柄关闭（含创建它的 ocdup 进程消亡）时内核自动终止作业内全部进程。
/// 批 D1 自 OpenOcdLauncher 拆出：进程生命周期逻辑不再混杂 P/Invoke。
/// </summary>
internal static class Win32Job
{
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint LimitFlagsKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob, int jobObjectInfoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, int cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>创建 kill-on-close 作业并把进程放进去；任何一步失败返回 IntPtr.Zero（主流程不受影响）。</summary>
    internal static IntPtr CreateAndAssign(Process process)
    {
        var handle = IntPtr.Zero;
        try
        {
            handle = CreateJobObjectW(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) return IntPtr.Zero;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = LimitFlagsKillOnJobClose;
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                return IntPtr.Zero;
            if (!AssignProcessToJobObject(handle, process.Handle))
                return IntPtr.Zero;
            return handle;
        }
        catch
        {
            Close(handle);
            return IntPtr.Zero;
        }
    }

    internal static void Close(IntPtr handle)
    {
        if (handle != IntPtr.Zero) CloseHandle(handle);
    }
}
