using System.Runtime.InteropServices;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Process;

public readonly record struct ProcessParentLink(int Pid, int ParentPid);

/// <summary>
/// Reads process memory metrics aligned with Windows Task Manager (Private Working Set)
/// and aggregates unique process trees without double-counting shared pages or duplicate PIDs.
/// </summary>
public static class ProcessMemoryMetrics
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Th32csSnapProcess = 0x00000002;
    private const int ProcessVmCounters = 3;
    private const double BytesPerMegabyte = 1024.0 * 1024.0;
    private static readonly IntPtr InvalidHandleValue = new(-1);
    private static readonly long ChildStartToleranceTicks = TimeSpan.FromSeconds(1).Ticks;

    public static double BytesToMegabytes(long bytes)
        => bytes <= 0 ? 0.0 : Math.Round(bytes / BytesPerMegabyte, 1);

    public static long SelectProcessMemoryBytes(long privateWorkingSetBytes, long workingSetBytes)
    {
        if (privateWorkingSetBytes > 0)
            return privateWorkingSetBytes;

        return workingSetBytes > 0 ? workingSetBytes : 0;
    }

    public static long SumUniqueProcessMemoryBytes(IEnumerable<(int Pid, long MemoryBytes)> samples)
    {
        var seenPids = new HashSet<int>();
        long total = 0;

        foreach (var (pid, memoryBytes) in samples)
        {
            if (pid <= 0 || memoryBytes <= 0)
                continue;

            if (seenPids.Add(pid))
                total += memoryBytes;
        }

        return total;
    }

    public static IReadOnlyList<int> CollectUniqueProcessTreePids(
        int rootPid,
        IReadOnlyList<ProcessParentLink> snapshot,
        Func<int, long?>? getStartTimeUtcTicks = null,
        IReadOnlySet<int>? excludedPids = null)
    {
        if (rootPid <= 0)
            return [];

        var childrenByParent = new Dictionary<int, List<int>>();
        foreach (var link in snapshot)
        {
            if (link.Pid <= 0 || link.Pid == link.ParentPid)
                continue;

            if (!childrenByParent.TryGetValue(link.ParentPid, out var children))
            {
                children = [];
                childrenByParent[link.ParentPid] = children;
            }

            children.Add(link.Pid);
        }

        var visited = new HashSet<int> { rootPid };
        var result = new List<int> { rootPid };
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);

        Dictionary<int, long?>? startTimeCache = getStartTimeUtcTicks is not null ? [] : null;
        long? GetCachedStartTime(int pid)
        {
            if (getStartTimeUtcTicks is null || startTimeCache is null)
                return null;

            if (!startTimeCache.TryGetValue(pid, out var ticks))
            {
                ticks = getStartTimeUtcTicks(pid);
                startTimeCache[pid] = ticks;
            }

            return ticks;
        }

        while (queue.Count > 0)
        {
            var parentPid = queue.Dequeue();
            if (!childrenByParent.TryGetValue(parentPid, out var children))
                continue;

            var parentStartTicks = GetCachedStartTime(parentPid);
            foreach (var childPid in children)
            {
                if (excludedPids is not null && excludedPids.Contains(childPid))
                    continue;

                if (visited.Contains(childPid))
                    continue;

                if (parentStartTicks.HasValue)
                {
                    var childStartTicks = GetCachedStartTime(childPid);
                    if (childStartTicks.HasValue && childStartTicks.Value + ChildStartToleranceTicks < parentStartTicks.Value)
                        continue;
                }

                visited.Add(childPid);
                result.Add(childPid);
                queue.Enqueue(childPid);
            }
        }

        return result;
    }

    public static IReadOnlyList<ProcessParentLink> CaptureWindowsProcessSnapshot()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var snapshotHandle = IntPtr.Zero;
        try
        {
            snapshotHandle = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
            if (snapshotHandle == IntPtr.Zero || snapshotHandle == InvalidHandleValue)
                return [];

            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>(), szExeFile = string.Empty };
            if (!Process32FirstW(snapshotHandle, ref entry))
                return [];

            var links = new List<ProcessParentLink>();
            do
            {
                if (entry.th32ProcessID > 0)
                    links.Add(new ProcessParentLink((int)entry.th32ProcessID, (int)entry.th32ParentProcessID));
            }
            while (Process32NextW(snapshotHandle, ref entry));

            return links;
        }
        catch
        {
            return [];
        }
        finally
        {
            if (snapshotHandle != IntPtr.Zero && snapshotHandle != InvalidHandleValue)
                CloseHandle(snapshotHandle);
        }
    }

    public static long TryGetWindowsPrivateWorkingSetBytes(int pid)
    {
        if (pid <= 0 || !OperatingSystem.IsWindows())
            return 0;

        var handle = IntPtr.Zero;
        try
        {
            handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero)
                return 0;

            var ex2Size = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>();
            if (GetProcessMemoryInfo(handle, out var ex2, ex2Size))
            {
                var pws = ex2.PrivateWorkingSetSize.ToUInt64();
                if (pws > 0)
                    return (long)Math.Min(pws, (ulong)long.MaxValue);
            }

            var vm2Size = Marshal.SizeOf<VM_COUNTERS_EX2>();
            var status = NtQueryInformationProcess(handle, ProcessVmCounters, out var vm2, vm2Size, out var returnLength);
            if (status == 0 && returnLength >= vm2Size)
            {
                var pws = vm2.PrivateWorkingSetSize.ToUInt64();
                if (pws > 0)
                    return (long)Math.Min(pws, (ulong)long.MaxValue);
            }

            return 0;
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (handle != IntPtr.Zero)
                CloseHandle(handle);
        }
    }

    public static double MeasureProcessTreeMemoryMb(
        SystemProcess rootProcess,
        IReadOnlyList<ProcessParentLink>? processSnapshot = null,
        IReadOnlySet<int>? excludedPids = null)
    {
        try
        {
            rootProcess.Refresh();
            if (rootProcess.HasExited)
                return 0.0;
        }
        catch
        {
            return 0.0;
        }

        if (!OperatingSystem.IsWindows())
            return BytesToMegabytes(SafeGetWorkingSet64(rootProcess));

        var rootPid = rootProcess.Id;
        var snapshot = processSnapshot ?? CaptureWindowsProcessSnapshot();
        var treePids = CollectUniqueProcessTreePids(rootPid, snapshot, TryGetProcessStartTimeUtcTicks, excludedPids);

        var samples = new List<(int Pid, long MemoryBytes)>(treePids.Count);
        foreach (var pid in treePids)
        {
            if (pid == rootPid)
            {
                var privateWs = TryGetWindowsPrivateWorkingSetBytes(pid);
                var fallbackWs = privateWs > 0 ? 0 : SafeGetWorkingSet64(rootProcess);
                samples.Add((pid, SelectProcessMemoryBytes(privateWs, fallbackWs)));
                continue;
            }

            var childPrivateWs = TryGetWindowsPrivateWorkingSetBytes(pid);
            if (childPrivateWs > 0)
            {
                samples.Add((pid, SelectProcessMemoryBytes(childPrivateWs, 0)));
                continue;
            }

            SystemProcess? child = null;
            try
            {
                child = SystemProcess.GetProcessById(pid);
                child.Refresh();
                if (!child.HasExited)
                    samples.Add((pid, SelectProcessMemoryBytes(0, SafeGetWorkingSet64(child))));
            }
            catch
            {
                // Child exited or access was denied during measurement
            }
            finally
            {
                child?.Dispose();
            }
        }

        return BytesToMegabytes(SumUniqueProcessMemoryBytes(samples));
    }

    private static long SafeGetWorkingSet64(SystemProcess proc)
    {
        try { return proc.WorkingSet64; }
        catch { return 0; }
    }

    private static long? TryGetProcessStartTimeUtcTicks(int pid)
    {
        SystemProcess? proc = null;
        try
        {
            proc = SystemProcess.GetProcessById(pid);
            return proc.StartTime.ToUniversalTime().Ticks;
        }
        catch
        {
            return null;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
        public UIntPtr PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VM_COUNTERS_EX2
    {
        public UIntPtr PeakVirtualSize;
        public UIntPtr VirtualSize;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
        public UIntPtr PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(
        IntPtr hProcess,
        out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters,
        uint cb);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        out VM_COUNTERS_EX2 processInformation,
        int processInformationLength,
        out int returnLength);
}
