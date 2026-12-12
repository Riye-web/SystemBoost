// 실제 게임 측정 on Windows: the PC's hardware (read once) and one second of system readings (read every second).
// Read-only Windows calls that need no administrator rights; nothing opens or reads the game process.
//   CPU use        GetSystemTimes (all cores)
//   RAM            GlobalMemoryStatusEx
//   GPU use        PDH "GPU Engine" 3D utilisation, the busiest adapter (Task Manager's figure)
//   VRAM           PDH "GPU Adapter Memory" dedicated usage (all processes), "GPU Process Memory" of the engine's PID,
//                  and DXGI IDXGIAdapter3::QueryVideoMemoryInfo's budget (local segment) on the largest adapter
//   GPU temp/power NVML (nvml.dll from the NVIDIA driver; the same read-only library the GPU page uses). Other cards: NaN.
//   CPU temp       not read: Windows has no documented way without a kernel driver (MeasureHardware.CpuTemperature).
// PDH takes English counter names (PdhAddEnglishCounter), so a Korean Windows reads the same counters.
// No Avalonia: tools/bench-scene/runner links this file with Services/Measure/Pure.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SystemBoost.App.Services.Measure;

[SupportedOSPlatform("windows")]
public static class HardwareReader
{
    /// Unknown parts stay empty or 0; never throws.
    public static MeasureHardware Read()
    {
        string cpu = Safe(() =>
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return HardwareParse.CleanCpuName(k?.GetValue("ProcessorNameString") as string);
        }, "");
        int cores = Safe(CountCores, 0);
        long ramMB = Safe(() => MeasureNative.GetPhysicallyInstalledSystemMemory(out var kb) ? (long)(kb / 1024) : 0L, 0L);
        var gpus = Safe(() => MeasureDxgi.Adapters().Select(a => new HardwareGpu(a.Name, HardwareParse.Vendor(a.VendorId), a.VramMB,
                                    a.Driver, HardwareParse.DriverDisplay(HardwareParse.Vendor(a.VendorId), a.Driver))).ToList(),
                        new List<HardwareGpu>());
        var v = Environment.OSVersion.Version;
        var (w, h, hz) = Safe(PrimaryDisplay, (0, 0, 0.0));
        return new MeasureHardware(cpu, cores, Environment.ProcessorCount, ramMB, HardwareParse.Distinct(gpus),
                                   HardwareParse.WindowsName(v.Major, v.Build), v.Build, w, h, hz);
    }

    /// The primary display's size and refresh rate now.
    public static (int Width, int Height, double Hz) PrimaryDisplay()
    {
        var m = new MeasureNative.DevMode { DeviceName = "", FormName = "", Size = (short)Marshal.SizeOf<MeasureNative.DevMode>() };
        if (!MeasureNative.EnumDisplaySettingsW(null, -1 /* ENUM_CURRENT_SETTINGS */, ref m)) return (0, 0, 0);
        return (m.PelsWidth, m.PelsHeight, m.DisplayFrequency > 1 ? m.DisplayFrequency : 0);
    }

    private static int CountCores()
    {
        uint length = 0;
        MeasureNative.GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, null, ref length);
        if (length == 0) return 0;
        var buffer = new byte[length];
        if (!MeasureNative.GetLogicalProcessorInformationEx(0, buffer, ref length)) return 0;
        int count = 0;
        for (int at = 0; at + 8 <= length;)
        {
            int size = BitConverter.ToInt32(buffer, at + 4);
            if (size <= 0) break;
            count++;
            at += size;
        }
        return count;
    }

    private static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); }
        catch (Exception) { return fallback; }
    }
}

/// One reading per call; call about once a second. The first GPU use reading is NaN (a rate needs two samples).
[SupportedOSPlatform("windows")]
public sealed class SystemSampler : IDisposable
{
    private readonly MeasurePdh? _pdh;
    private readonly MeasureDxgi.Budget? _budget;
    private long _idle, _kernel, _user;
    private bool _haveCpu;

    public SystemSampler()
    {
        try { _pdh = MeasurePdh.Open(); } catch (Exception) { _pdh = null; }
        try { _budget = MeasureDxgi.Budget.OfLargestAdapter(); } catch (Exception) { _budget = null; }
        Cpu();   // prime
    }

    public SystemSnapshot Read(int? enginePid)
    {
        double cpu = Cpu();
        double ramUsed = double.NaN, ramTotal = double.NaN;
        var mem = new MeasureNative.MemoryStatusEx { Length = (uint)Marshal.SizeOf<MeasureNative.MemoryStatusEx>() };
        if (MeasureNative.GlobalMemoryStatusEx(ref mem))
        {
            ramTotal = mem.TotalPhys / 1048576.0;
            ramUsed = (mem.TotalPhys - mem.AvailPhys) / 1048576.0;
        }
        var (gpu, vram, engineVram) = _pdh?.Read(enginePid) ?? (double.NaN, double.NaN, double.NaN);
        double budget = double.NaN;
        try { budget = _budget?.ReadMB() ?? double.NaN; } catch (Exception) { }
        var (temp, power) = NvmlLive.Read();
        return new SystemSnapshot(cpu, ramUsed, ramTotal, gpu, vram, budget, engineVram, temp, power);
    }

    private double Cpu()
    {
        if (!MeasureNative.GetSystemTimes(out var idle, out var kernel, out var user)) return double.NaN;
        double result = double.NaN;
        if (_haveCpu)
        {
            long di = idle - _idle, dk = kernel - _kernel, du = user - _user;   // kernel time includes idle time
            long total = dk + du;
            if (total > 0) result = Math.Clamp((total - di) * 100.0 / total, 0, 100);
        }
        (_idle, _kernel, _user, _haveCpu) = (idle, kernel, user, true);
        return result;
    }

    public void Dispose()
    {
        _pdh?.Dispose();
        _budget?.Dispose();
    }
}

/// NVML: GPU temperature and board power, read-only, no elevation. NaN when there is no NVIDIA driver.
[SupportedOSPlatform("windows")]
internal static class NvmlLive
{
    private const string Dll = "nvml.dll";
    [DllImport(Dll, EntryPoint = "nvmlInit_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int Init();
    [DllImport(Dll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetHandle(uint index, out IntPtr device);
    [DllImport(Dll, EntryPoint = "nvmlDeviceGetTemperature"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport(Dll, EntryPoint = "nvmlDeviceGetPowerUsage"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetPowerUsage(IntPtr device, out uint milliwatts);

    private static IntPtr _device;
    private static bool _absent;

    public static (double TempC, double PowerW) Read()
    {
        if (_absent) return (double.NaN, double.NaN);
        try
        {
            if (_device == IntPtr.Zero && (Init() != 0 || GetHandle(0, out _device) != 0))
            {
                _absent = true;
                return (double.NaN, double.NaN);
            }
            double t = GetTemperature(_device, 0 /* NVML_TEMPERATURE_GPU */, out var c) == 0 ? c : double.NaN;
            double p = GetPowerUsage(_device, out var mw) == 0 ? mw / 1000.0 : double.NaN;
            return (t, p);
        }
        catch (DllNotFoundException) { _absent = true; }
        catch (EntryPointNotFoundException) { _absent = true; }
        return (double.NaN, double.NaN);
    }
}

/// PDH with English counter names and wildcard instances.
[SupportedOSPlatform("windows")]
internal sealed class MeasurePdh : IDisposable
{
    private IntPtr _query;
    private readonly IntPtr _engine, _adapterMem, _processMem;
    private bool _primed;

    private MeasurePdh(IntPtr q, IntPtr engine, IntPtr adapterMem, IntPtr processMem)
    {
        _query = q; _engine = engine; _adapterMem = adapterMem; _processMem = processMem;
    }

    public static MeasurePdh? Open()
    {
        if (MeasureNative.PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return null;
        MeasureNative.PdhAddEnglishCounterW(q, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out var engine);
        MeasureNative.PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out var adapter);
        MeasureNative.PdhAddEnglishCounterW(q, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out var process);
        var p = new MeasurePdh(q, engine, adapter, process);
        MeasureNative.PdhCollectQueryData(q);
        return p;
    }

    /// GPU 3D use of the busiest adapter (%), dedicated VRAM in use on the busiest adapter (MB), the engine's own (MB).
    public (double Gpu, double VramMB, double EngineVramMB) Read(int? enginePid)
    {
        if (_query == IntPtr.Zero || MeasureNative.PdhCollectQueryData(_query) != 0) return (double.NaN, double.NaN, double.NaN);
        double gpu = double.NaN;
        if (_primed && _engine != IntPtr.Zero)
        {
            var byAdapter = new Dictionary<string, double>();
            foreach (var (name, value) in Items(_engine))
            {
                int l = name.IndexOf("luid_", StringComparison.Ordinal), p = name.IndexOf("_phys", StringComparison.Ordinal);
                if (l < 0 || p < l) continue;
                var luid = name[l..p];
                byAdapter[luid] = byAdapter.GetValueOrDefault(luid) + value;
            }
            if (byAdapter.Count > 0) gpu = Math.Clamp(byAdapter.Values.Max(), 0, 100);
        }
        _primed = true;
        double vram = double.NaN;
        if (_adapterMem != IntPtr.Zero)
        {
            var items = Items(_adapterMem).ToList();
            if (items.Count > 0) vram = items.Max(i => i.Value) / 1048576.0;
        }
        double engineVram = double.NaN;
        if (enginePid is int pid && _processMem != IntPtr.Zero)
        {
            var prefix = $"pid_{pid}_";
            double sum = 0;
            bool any = false;
            foreach (var (name, value) in Items(_processMem))
                if (name.StartsWith(prefix, StringComparison.Ordinal)) { sum += value; any = true; }
            if (any) engineVram = sum / 1048576.0;
        }
        return (gpu, vram, engineVram);
    }

    private static IEnumerable<(string Name, double Value)> Items(IntPtr counter)
    {
        const uint Format = 0x00000200 /* PDH_FMT_DOUBLE */ | 0x00008000 /* PDH_FMT_NOCAP100 */;
        uint size = 0, count = 0;
        int r = MeasureNative.PdhGetFormattedCounterArrayW(counter, Format, ref size, out count, IntPtr.Zero);
        if (r != unchecked((int)0x800007D2) /* PDH_MORE_DATA */ || size == 0) return Array.Empty<(string, double)>();
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (MeasureNative.PdhGetFormattedCounterArrayW(counter, Format, ref size, out count, buf) != 0) return Array.Empty<(string, double)>();
            var list = new List<(string, double)>((int)count);
            int stride = IntPtr.Size + 16;   // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, CStatus (+pad), double
            for (int i = 0; i < count; i++)
            {
                var at = buf + i * stride;
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) ?? "";
                uint status = (uint)Marshal.ReadInt32(at + IntPtr.Size);
                if (status != 0 && status != 1 /* PDH_CSTATUS_VALID_DATA, NEW_DATA */) continue;
                double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at + IntPtr.Size + 8));
                if (double.IsFinite(v)) list.Add((name, v));
            }
            return list;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) MeasureNative.PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }
}

[SupportedOSPlatform("windows")]
internal static class MeasureDxgi
{
    public sealed record AdapterInfo(string Name, uint VendorId, long VramMB, string Driver);

    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private const uint FlagSoftware = 2;

    public static List<AdapterInfo> Adapters()
    {
        var list = new List<AdapterInfo>();
        foreach (var a in Enumerate())
        {
            try
            {
                if (a.GetDesc1(out var d) < 0 || (d.Flags & FlagSoftware) != 0) continue;
                var name = (d.Description ?? "").Trim();
                if (HardwareParse.IsSoftwareAdapter(name, d.VendorId)) continue;
                var iid = IidDxgiDevice;
                string driver = a.CheckInterfaceSupport(ref iid, out long umd) >= 0 ? HardwareParse.UmdVersion(umd) : "";
                list.Add(new AdapterInfo(name, d.VendorId, (long)(d.DedicatedVideoMemory / (1024 * 1024)), driver));
            }
            finally { Marshal.ReleaseComObject(a); }
        }
        return list;
    }

    private static List<IDXGIAdapter3> Enumerate()
    {
        var list = new List<IDXGIAdapter3>();
        var iid = IidFactory1;
        if (CreateDXGIFactory1(ref iid, out var factory) < 0 || factory == null) return list;
        try
        {
            for (uint i = 0; i < 16; i++)
            {
                if (factory.EnumAdapters1(i, out var o) < 0 || o == null) break;
                if (o is IDXGIAdapter3 a) list.Add(a);
                else Marshal.ReleaseComObject(o);
            }
        }
        finally { Marshal.ReleaseComObject(factory); }
        return list;
    }

    /// The budget DXGI gives a process on the adapter with the most video memory (local segment, MB).
    public sealed class Budget : IDisposable
    {
        private IDXGIAdapter3? _a;
        private Budget(IDXGIAdapter3 a) { _a = a; }

        public static Budget? OfLargestAdapter()
        {
            IDXGIAdapter3? best = null;
            ulong bestMem = 0;
            foreach (var a in Enumerate())
            {
                if (a.GetDesc1(out var d) >= 0 && (d.Flags & FlagSoftware) == 0 && d.DedicatedVideoMemory > bestMem)
                {
                    if (best != null) Marshal.ReleaseComObject(best);
                    best = a;
                    bestMem = d.DedicatedVideoMemory;
                }
                else Marshal.ReleaseComObject(a);
            }
            return best == null ? null : new Budget(best);
        }

        public double ReadMB()
        {
            if (_a == null || _a.QueryVideoMemoryInfo(0, 0 /* DXGI_MEMORY_SEGMENT_GROUP_LOCAL */, out var info) < 0) return double.NaN;
            return info.Budget / 1048576.0;
        }

        public void Dispose()
        {
            if (_a != null) Marshal.ReleaseComObject(_a);
            _a = null;
        }
    }

    [DllImport("dxgi", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? factory);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        [PreserveSig] int SetPrivateData();
        [PreserveSig] int SetPrivateDataInterface();
        [PreserveSig] int GetPrivateData();
        [PreserveSig] int GetParent();
        [PreserveSig] int EnumAdapters();
        [PreserveSig] int MakeWindowAssociation();
        [PreserveSig] int GetWindowAssociation();
        [PreserveSig] int CreateSwapChain();
        [PreserveSig] int CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object? adapter);
        [PreserveSig] int IsCurrent();
    }

    [ComImport, Guid("645967A4-1392-4310-A798-8053CE3E93FD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter3
    {
        // IDXGIObject
        [PreserveSig] int SetPrivateData();
        [PreserveSig] int SetPrivateDataInterface();
        [PreserveSig] int GetPrivateData();
        [PreserveSig] int GetParent();
        // IDXGIAdapter
        [PreserveSig] int EnumOutputs();
        [PreserveSig] int GetDesc();
        [PreserveSig] int CheckInterfaceSupport(ref Guid iid, out long umdVersion);
        // IDXGIAdapter1
        [PreserveSig] int GetDesc1(out AdapterDesc1 desc);
        // IDXGIAdapter2
        [PreserveSig] int GetDesc2();
        // IDXGIAdapter3
        [PreserveSig] int RegisterHardwareContentProtectionTeardownStatusEvent();
        [PreserveSig] int UnregisterHardwareContentProtectionTeardownStatus();
        [PreserveSig] int QueryVideoMemoryInfo(uint nodeIndex, int segmentGroup, out VideoMemoryInfo info);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VideoMemoryInfo
    {
        public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation;
    }
}

[SupportedOSPlatform("windows")]
internal static class MeasureNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("kernel32", SetLastError = true)] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32", SetLastError = true)] public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    [DllImport("kernel32", SetLastError = true)] public static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);
    [DllImport("kernel32", SetLastError = true)] public static extern bool GetLogicalProcessorInformationEx(int relationship, byte[]? buffer, ref uint length);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)] public static extern bool EnumDisplaySettingsW(string? device, int mode, ref DevMode info);
    [DllImport("pdh", CharSet = CharSet.Unicode, ExactSpelling = true)] public static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh", CharSet = CharSet.Unicode, ExactSpelling = true)] public static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh", ExactSpelling = true)] public static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh", CharSet = CharSet.Unicode, ExactSpelling = true)] public static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
    [DllImport("pdh", ExactSpelling = true)] public static extern int PdhCloseQuery(IntPtr query);
}
