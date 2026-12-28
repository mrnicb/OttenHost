using System.Runtime.InteropServices;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Process;

/// <summary>
/// Lightweight Windows P/Invoke inspector using iphlpapi.dll (IPv4 + IPv6) to locate processes
/// listening on a TCP or UDP port, plus a safe best-effort process CommandLine reader.
/// Returns empty/null cleanly on non-Windows platforms.
/// </summary>
public static class WindowsPortProcessInspector
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const int UdpTableOwnerPid = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const int NoError = 0;

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const int MaxCommandLineBufferBytes = 1024 * 1024;

    public static IReadOnlyList<(int Pid, string ProcessName)> GetListenersForPort(int port, bool isTcp)
    {
        if (port <= 0 || port > 65535 || !OperatingSystem.IsWindows())
            return [];

        var pids = new HashSet<int>();
        if (isTcp)
        {
            CollectTcpV4Listeners(port, pids);
            CollectTcpV6Listeners(port, pids);
        }
        else
        {
            CollectUdpV4Listeners(port, pids);
            CollectUdpV6Listeners(port, pids);
        }

        if (pids.Count == 0)
            return [];

        var result = new List<(int Pid, string ProcessName)>(pids.Count);
        foreach (var pid in pids.OrderBy(p => p))
        {
            result.Add((pid, SafeGetProcessName(pid)));
        }

        return result;
    }

    public static (int Pid, string ProcessName)? FindListener(int port, bool isTcp)
    {
        var listeners = GetListenersForPort(port, isTcp);
        return listeners.Count > 0 ? listeners[0] : null;
    }

    /// <summary>
    /// Best-effort read of a running process's executable path via QueryFullProcessImageNameW.
    /// Avoids the Process.MainModule PEB race immediately after Process.Start.
    /// Never throws; returns null on non-Windows, access denied, or exited processes.
    /// </summary>
    public static string? TryGetProcessExecutablePath(int pid)
    {
        if (pid <= 0 || !OperatingSystem.IsWindows())
            return null;

        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero)
                return null;

            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            if (!QueryFullProcessImageName(handle, 0, buffer, ref size) || size == 0)
                return null;

            return new string(buffer, 0, (int)size);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (handle != IntPtr.Zero)
                CloseHandle(handle);
        }
    }

    /// <summary>
    /// Best-effort read of a running process's command line via NtQueryInformationProcess.
    /// Never throws; returns null on non-Windows, access denied, or exited processes.
    /// </summary>
    public static string? TryGetProcessCommandLine(int pid)
    {
        if (pid <= 0 || !OperatingSystem.IsWindows())
            return null;

        IntPtr handle = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero)
                return null;

            _ = NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var requiredLength);
            if (requiredLength <= 0 || requiredLength > MaxCommandLineBufferBytes)
                return null;

            buffer = Marshal.AllocHGlobal(requiredLength);
            var status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, requiredLength, out _);
            if (status != 0)
                return null;

            var lengthBytes = Marshal.ReadInt16(buffer, 0);
            var dataPtr = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            if (lengthBytes <= 0 || dataPtr == IntPtr.Zero)
                return null;

            return Marshal.PtrToStringUni(dataPtr, lengthBytes / 2);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            if (handle != IntPtr.Zero)
                CloseHandle(handle);
        }
    }

    private static void CollectTcpV4Listeners(int targetPort, HashSet<int> pids)
    {
        try
        {
            var tablePtr = QueryTableBuffer((ptr, ref size) => GetExtendedTcpTable(ptr, ref size, false, AfInet, TcpTableOwnerPidListener, 0));
            if (tablePtr == IntPtr.Zero)
                return;

            try
            {
                var rowCount = Marshal.ReadInt32(tablePtr);
                var rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
                var rowPtr = IntPtr.Add(tablePtr, sizeof(int));

                for (var i = 0; i < rowCount; i++)
                {
                    var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr);
                    if (DecodeNetworkPort(row.LocalPort) == targetPort && row.OwningPid > 0)
                        pids.Add((int)row.OwningPid);

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(tablePtr);
            }
        }
        catch
        {
            // Best-effort network table query
        }
    }

    private static void CollectTcpV6Listeners(int targetPort, HashSet<int> pids)
    {
        try
        {
            var tablePtr = QueryTableBuffer((ptr, ref size) => GetExtendedTcpTable(ptr, ref size, false, AfInet6, TcpTableOwnerPidListener, 0));
            if (tablePtr == IntPtr.Zero)
                return;

            try
            {
                var rowCount = Marshal.ReadInt32(tablePtr);
                var rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();
                var rowPtr = IntPtr.Add(tablePtr, sizeof(int));

                for (var i = 0; i < rowCount; i++)
                {
                    var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(rowPtr);
                    if (DecodeNetworkPort(row.LocalPort) == targetPort && row.OwningPid > 0)
                        pids.Add((int)row.OwningPid);

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(tablePtr);
            }
        }
        catch
        {
            // Best-effort network table query
        }
    }

    private static void CollectUdpV4Listeners(int targetPort, HashSet<int> pids)
    {
        try
        {
            var tablePtr = QueryTableBuffer((ptr, ref size) => GetExtendedUdpTable(ptr, ref size, false, AfInet, UdpTableOwnerPid, 0));
            if (tablePtr == IntPtr.Zero)
                return;

            try
            {
                var rowCount = Marshal.ReadInt32(tablePtr);
                var rowSize = Marshal.SizeOf<MibUdpRowOwnerPid>();
                var rowPtr = IntPtr.Add(tablePtr, sizeof(int));

                for (var i = 0; i < rowCount; i++)
                {
                    var row = Marshal.PtrToStructure<MibUdpRowOwnerPid>(rowPtr);
                    if (DecodeNetworkPort(row.LocalPort) == targetPort && row.OwningPid > 0)
                        pids.Add((int)row.OwningPid);

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(tablePtr);
            }
        }
        catch
        {
            // Best-effort network table query
        }
    }

    private static void CollectUdpV6Listeners(int targetPort, HashSet<int> pids)
    {
        try
        {
            var tablePtr = QueryTableBuffer((ptr, ref size) => GetExtendedUdpTable(ptr, ref size, false, AfInet6, UdpTableOwnerPid, 0));
            if (tablePtr == IntPtr.Zero)
                return;

            try
            {
                var rowCount = Marshal.ReadInt32(tablePtr);
                var rowSize = Marshal.SizeOf<MibUdp6RowOwnerPid>();
                var rowPtr = IntPtr.Add(tablePtr, sizeof(int));

                for (var i = 0; i < rowCount; i++)
                {
                    var row = Marshal.PtrToStructure<MibUdp6RowOwnerPid>(rowPtr);
                    if (DecodeNetworkPort(row.LocalPort) == targetPort && row.OwningPid > 0)
                        pids.Add((int)row.OwningPid);

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(tablePtr);
            }
        }
        catch
        {
            // Best-effort network table query
        }
    }

    private delegate uint TableQueryFunc(IntPtr tablePtr, ref int bufferSize);

    private static IntPtr QueryTableBuffer(TableQueryFunc query)
    {
        var bufferSize = 0;
        var ret = query(IntPtr.Zero, ref bufferSize);
        if (ret != ErrorInsufficientBuffer || bufferSize <= 0)
            return IntPtr.Zero;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(bufferSize);
            ret = query(buffer, ref bufferSize);
            if (ret == NoError)
                return buffer;

            Marshal.FreeHGlobal(buffer);
            if (ret != ErrorInsufficientBuffer || bufferSize <= 0)
                return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private static int DecodeNetworkPort(uint rawPort)
        => (int)(((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF));

    private static string SafeGetProcessName(int pid)
    {
        try
        {
            using var proc = SystemProcess.GetProcessById(pid);
            return string.IsNullOrWhiteSpace(proc.ProcessName) ? $"PID {pid}" : proc.ProcessName;
        }
        catch
        {
            return $"PID {pid}";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;
        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdpRowOwnerPid
    {
        public uint LocalAddr;
        public uint LocalPort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int dwOutBufLen,
        [MarshalAs(UnmanagedType.Bool)] bool sort,
        int ipVersion,
        int tblClass,
        uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable,
        ref int dwOutBufLen,
        [MarshalAs(UnmanagedType.Bool)] bool sort,
        int ipVersion,
        int tblClass,
        uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        uint dwFlags,
        [Out] char[] lpExeName,
        ref uint lpdwSize);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        IntPtr processInformation,
        int processInformationLength,
        out int returnLength);
}
