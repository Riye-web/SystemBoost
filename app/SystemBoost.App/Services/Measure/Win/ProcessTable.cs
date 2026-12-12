// Windows side of OwnWindows: every process's id, parent id and program name from one Toolhelp snapshot (no process
// is opened), and the process id behind a window (GetWindowThreadProcessId). Read-only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SystemBoost.App.Services.Measure;

[SupportedOSPlatform("windows")]
public static class ProcessTable
{
    /// Empty only when Windows gives no list at all; then names come from Process.GetProcesses (no parents).
    public static IReadOnlyList<ProcEntry> Snapshot()
    {
        var list = new List<ProcEntry>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap != IntPtr.Zero && snap != new IntPtr(-1))
        {
            try
            {
                var e = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
                for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                    list.Add(new ProcEntry((int)e.th32ProcessID, (int)e.th32ParentProcessID, e.szExeFile ?? ""));
            }
            finally { CloseHandle(snap); }
        }
        if (list.Count > 0) return list;
        foreach (var p in Process.GetProcesses())
        {
            using (p) list.Add(new ProcEntry(p.Id, 0, p.ProcessName + ".exe"));
        }
        return list;
    }

    /// The process id of a window, 0 when it cannot be read (the window is gone).
    public static int WindowPid(ulong hwnd)
    {
        GetWindowThreadProcessId(new IntPtr(unchecked((long)hwnd)), out uint pid);
        return (int)pid;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref ProcessEntry32 e);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref ProcessEntry32 e);
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
