using System.Diagnostics;
using System.Runtime.InteropServices;
using MatchReady.Sys;

namespace MatchReady.Scan;

/// <summary>One process at one moment. CPU time is in 100 ns ticks.</summary>
public sealed record ProcSample(string Name, int Pid, int SessionId, long CpuTicks, long RamBytes);

public sealed record GpuSample(double Percent, long MemoryBytes);

/// <summary>A running Windows service and the process it lives in.</summary>
public sealed record ServiceProc(string Name, string Label, int Pid);

public sealed record FileFacts(string Company, string Description);

/// <summary>Everything the scan reads. Nothing here can close, stop or change anything.</summary>
public interface IScanSource
{
    IReadOnlyList<ProcSample> SampleProcesses();
    /// <summary>Graphics use per process ID. Empty when the PC can't say.</summary>
    IReadOnlyDictionary<int, GpuSample> SampleGpu();
    IReadOnlyList<ServiceProc> ListServices();
    /// <summary>Throws for protected names before any handle is opened.</summary>
    string? GetProcessPath(ProcInfo p);
    /// <summary>Maker and description, read from the file on disk.</summary>
    FileFacts ReadFile(string path);
}

/// <summary>
/// Real numbers. Process CPU and RAM come from one system-wide snapshot (NtQuerySystemInformation, the call
/// .NET's own process list uses) and graphics use from Windows' performance counters (the ones Task Manager shows).
/// Neither opens a handle to any process.
/// </summary>
public sealed class WindowsScanSource : IScanSource, IDisposable
{
    readonly ISystemOps _os;
    IntPtr _query, _gpuPercent, _gpuMemory;

    public WindowsScanSource(ISystemOps os)
    {
        _os = os;
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
        if (PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpuPercent) != 0) _gpuPercent = IntPtr.Zero;
        if (PdhAddEnglishCounter(_query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out _gpuMemory) != 0) _gpuMemory = IntPtr.Zero;
        PdhCollectQueryData(_query); // percentages need a first reading to compare with
    }

    public string? GetProcessPath(ProcInfo p) => _os.GetProcessPath(p);

    public FileFacts ReadFile(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            return new FileFacts((v.CompanyName ?? "").Trim(), (v.FileDescription ?? "").Trim());
        }
        catch { return new FileFacts("", ""); }
    }

    // ---------------- CPU and RAM ----------------

    const int SystemProcessInformation = 5;
    const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    public IReadOnlyList<ProcSample> SampleProcesses()
    {
        var list = new List<ProcSample>();
        if (IntPtr.Size != 8) return list; // the offsets below are the 64-bit layout
        var size = 1 << 20;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buf, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + (1 << 16));
                    continue;
                }
                if (status != 0) return list;
                var at = buf;
                while (true)
                {
                    var next = Marshal.ReadInt32(at, 0);
                    var pid = (int)Marshal.ReadInt64(at, 80);
                    var nameBytes = (ushort)Marshal.ReadInt16(at, 56);
                    var nameAt = Marshal.ReadIntPtr(at, 64);
                    var name = pid == 0 ? "Idle" : nameAt == IntPtr.Zero ? "" : Marshal.PtrToStringUni(nameAt, nameBytes / 2) ?? "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                    var cpu = Marshal.ReadInt64(at, 40) + Marshal.ReadInt64(at, 48); // user + kernel
                    list.Add(new ProcSample(name, pid, Marshal.ReadInt32(at, 100), cpu, Marshal.ReadInt64(at, 8)));
                    if (next == 0) break;
                    at += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }

    // ---------------- Graphics card ----------------

    public IReadOnlyDictionary<int, GpuSample> SampleGpu()
    {
        var result = new Dictionary<int, GpuSample>();
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return result;
        foreach (var (instance, value) in ReadAll(_gpuPercent, FmtDouble))
        {
            if (PidOf(instance) is not int pid) continue;
            var old = result.GetValueOrDefault(pid) ?? new GpuSample(0, 0);
            result[pid] = old with { Percent = Math.Max(old.Percent, BitConverter.Int64BitsToDouble(value)) }; // busiest engine, like Task Manager
        }
        foreach (var (instance, value) in ReadAll(_gpuMemory, FmtLarge))
        {
            if (PidOf(instance) is not int pid) continue;
            var old = result.GetValueOrDefault(pid) ?? new GpuSample(0, 0);
            result[pid] = old with { MemoryBytes = old.MemoryBytes + value };
        }
        return result;
    }

    /// <summary>Counter names look like "pid_1234_luid_0x0_0x1_phys_0_eng_0_engtype_3D".</summary>
    internal static int? PidOf(string instance)
    {
        var parts = instance.Split('_');
        return parts.Length > 1 && parts[0] == "pid" && int.TryParse(parts[1], out var pid) ? pid : null;
    }

    const uint FmtDouble = 0x200, FmtLarge = 0x400, MoreData = 0x800007D2;

    static List<(string Instance, long Bits)> ReadAll(IntPtr counter, uint format)
    {
        var list = new List<(string, long)>();
        if (counter == IntPtr.Zero || IntPtr.Size != 8) return list;
        uint size = 0;
        if (PdhGetFormattedCounterArray(counter, format, ref size, out _, IntPtr.Zero) != MoreData || size == 0) return list;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, format, ref size, out var count, buf) != 0) return list;
            for (var i = 0; i < count; i++)
            {
                var at = buf + i * 24; // name pointer (8), status (4 + 4 padding), value (8)
                var status = (uint)Marshal.ReadInt32(at, 8);
                if (status > 1) continue; // 0 and 1 are the two "valid" codes
                list.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) ?? "", Marshal.ReadInt64(at, 16)));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    // ---------------- Services ----------------

    public IReadOnlyList<ServiceProc> ListServices()
    {
        var list = new List<ServiceProc>();
        var scm = OpenSCManager(null, null, 0x0004 /* SC_MANAGER_ENUMERATE_SERVICE */);
        if (scm == IntPtr.Zero) return list;
        try
        {
            var resume = 0;
            EnumServicesStatusEx(scm, 0, 0x30 /* Win32 services */, 1 /* running */, IntPtr.Zero, 0, out var needed, out _, ref resume, null);
            if (needed == 0) return list;
            var size = needed + 8192;
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                resume = 0;
                if (!EnumServicesStatusEx(scm, 0, 0x30, 1, buf, size, out _, out var count, ref resume, null)) return list;
                var step = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
                for (var i = 0; i < count; i++)
                {
                    var s = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(buf + i * step);
                    var name = Marshal.PtrToStringUni(s.Name) ?? "";
                    list.Add(new ServiceProc(name, Marshal.PtrToStringUni(s.DisplayName) ?? name, s.ProcessId));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { CloseServiceHandle(scm); }
        return list;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    // ---------------- Windows calls (all read-only) ----------------

    [StructLayout(LayoutKind.Sequential)]
    struct ENUM_SERVICE_STATUS_PROCESS
    {
        public IntPtr Name, DisplayName;
        public int Type, State, Accepts, ExitCode, SpecificExitCode, CheckPoint, WaitHint, ProcessId, Flags;
    }

    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int needed);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
    static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
    static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
    static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenSCManagerW")]
    static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumServicesStatusExW")]
    static extern bool EnumServicesStatusEx(IntPtr scm, int level, int type, int state, IntPtr buffer, int size,
        out int needed, out int count, ref int resume, string? group);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CloseServiceHandle(IntPtr handle);
}
