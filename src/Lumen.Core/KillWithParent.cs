using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lumen.Core;

/// <summary>
/// Ties a child process to Lumen with a Windows job object: when Lumen exits or crashes, Windows ends the
/// engine too, so no orphaned engine is left holding the port with a dead output pipe.
/// </summary>
public static class KillWithParent
{
    static readonly IntPtr job = Create();

    /// <summary>Called once at start: Lumen joins the job, so every process it starts is in it from birth (no race).</summary>
    public static void Join()
    {
        if (job != IntPtr.Zero) AssignProcessToJobObject(job, Process.GetCurrentProcess().Handle);
    }

    /// <summary>
    /// Starts a process that must outlive Lumen (the update installer): it breaks away from the job, so closing
    /// Lumen does not end it. Returns false if it could not start.
    /// </summary>
    public static bool StartOutside(string exe, string args)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var cmd = "\"" + exe + "\" " + args;
        if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x01000000 /* CREATE_BREAKAWAY_FROM_JOB */, IntPtr.Zero, null, ref si, out var pi))
            return false;
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string? app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    /// <summary>Everything Lumen started (the engine and its child) runs below normal priority.</summary>
    public static void LowerChildren()
    {
        if (job == IntPtr.Zero) return;
        var size = 8 + 8 * 64;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(job, 3, buf, (uint)size, IntPtr.Zero)) return; // JobObjectBasicProcessIdList
            var count = Marshal.ReadInt32(buf, 4);
            var self = Environment.ProcessId;
            for (var i = 0; i < count && i < 64; i++)
            {
                var pid = (int)Marshal.ReadIntPtr(buf, 8 + i * IntPtr.Size);
                if (pid == self) continue;
                try { using var p = Process.GetProcessById(pid); p.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    static IntPtr Create()
    {
        var h = CreateJobObject(IntPtr.Zero, null);
        if (h == IntPtr.Zero) return h;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = new() { LimitFlags = 0x2000 | 0x800 } }; // KILL_ON_JOB_CLOSE | BREAKAWAY_OK
        var size = Marshal.SizeOf(info);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(h, 9, ptr, (uint)size); // JobObjectExtendedLimitInformation
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return h;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS { public ulong a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(IntPtr job, int cls, IntPtr info, uint size, IntPtr ret);
}
