using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AxePower.Core.Models;

namespace AxePower.Core.Services;

public class MemoryOptimizerService : IMemoryOptimizerService
{
    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    private const int MemoryPurgeLowPriorityStandbyList = 5;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const string SeProfileSingleProcessName = "SeProfileSingleProcessPrivilege";
    private const string SeIncreaseQuotaName = "SeIncreaseQuotaPrivilege";

    private readonly LogService _log;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;

        public MEMORYSTATUSEX()
        {
            dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_MEMORY_LIST_INFORMATION
    {
        public UIntPtr ZeroPageCount;
        public UIntPtr FreePageCount;
        public UIntPtr ModifiedPageCount;
        public UIntPtr ModifiedNoWritePageCount;
        public UIntPtr BadPageCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public UIntPtr[] PageCountByPriority;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public UIntPtr[] RepurposedPagesByPriority;
        public UIntPtr ModifiedPageCountPageFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll")]
    private static extern int EmptyWorkingSet(IntPtr hwProc);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int SystemInformationClass, IntPtr SystemInformation, int SystemInformationLength, out int ReturnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int SystemInformationClass, ref int SystemInformation, int SystemInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public MemoryOptimizerService(LogService log)
    {
        _log = log;
    }

    public MemoryStatusInfo GetMemoryStatus()
    {
        var memStatus = new MEMORYSTATUSEX();
        if (GlobalMemoryStatusEx(memStatus))
        {
            double totalGb = (double)memStatus.ullTotalPhys / (1024 * 1024 * 1024);
            double availGb = (double)memStatus.ullAvailPhys / (1024 * 1024 * 1024);
            double usedGb = totalGb - availGb;
            double loadPct = memStatus.dwMemoryLoad;

            return new MemoryStatusInfo
            {
                TotalPhysicalGb = totalGb,
                AvailablePhysicalGb = availGb,
                UsedPhysicalGb = usedGb,
                MemoryLoadPercent = loadPct
            };
        }

        return new MemoryStatusInfo
        {
            TotalPhysicalGb = 16.0,
            AvailablePhysicalGb = 8.0,
            UsedPhysicalGb = 8.0,
            MemoryLoadPercent = 50.0
        };
    }

    public async Task<double> PurgeStandbyMemoryAsync()
    {
        return await Task.Run(() =>
        {
            var initial = GetMemoryStatus();
            double initialStandbyGb = QueryStandbyListGb();
            _log.LogInfo($"[MemoryOptimizer] Starting native Empty Standby List & Working Set purge. Initial available: {initial.AvailablePhysicalGb:F2} GB, standby: {initialStandbyGb:F2} GB");

            try
            {
                // Close any lingering RAMMap GUI/helper instances if open before/during Game Mode.
                CloseExternalRamMapProcesses();

                // 1. Enable required privileges and execute RAMMap's exact kernel commands natively.
                EnablePrivilege(SeProfileSingleProcessName);
                EnablePrivilege(SeIncreaseQuotaName);

                bool emptiedWorkingSets = TryExecuteMemoryListCommand(MemoryEmptyWorkingSets);
                bool flushedModified = TryExecuteMemoryListCommand(MemoryFlushModifiedList);
                bool purgedPriority0 = TryExecuteMemoryListCommand(MemoryPurgeLowPriorityStandbyList);
                bool purgedStandby = TryExecuteMemoryListCommand(MemoryPurgeStandbyList);

                // 2. Flush GC in current process.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                // 3. Empty working set for accessible user processes.
                var processes = Process.GetProcesses();
                int trimmedProcesses = 0;

                foreach (var proc in processes)
                {
                    try
                    {
                        if (!proc.HasExited && proc.Id > 4)
                        {
                            EmptyWorkingSet(proc.Handle);
                            trimmedProcesses++;
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // Access denied for protected system processes, or exited: skipped.
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }

                var final = GetMemoryStatus();
                double finalStandbyGb = QueryStandbyListGb();
                double availGainGb = Math.Max(0, final.AvailablePhysicalGb - initial.AvailablePhysicalGb);
                double standbyClearedGb = Math.Max(0, initialStandbyGb - finalStandbyGb);
                double freedGb = Math.Max(availGainGb, standbyClearedGb);

                _log.LogInfo($"[MemoryOptimizer] Native purge completed (Standby={purgedStandby}, P0={purgedPriority0}, Modified={flushedModified}, WorkingSets={emptiedWorkingSets}, Processes={trimmedProcesses}). Cleared ~{freedGb * 1024:F0} MB.");
                return freedGb;
            }
            catch (Exception ex)
            {
                _log.LogError("[MemoryOptimizer] Failed to purge standby memory", ex);
                return 0.0;
            }
        });
    }

    private void CloseExternalRamMapProcesses()
    {
        foreach (var name in new[] { "RAMMap", "RAMMap64", "RAMMap64a" })
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill();
                            proc.WaitForExit(1500);
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // Already exited or protected.
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process enumeration skipped.
            }
        }
    }

    private double QueryStandbyListGb()
    {
        int size = Marshal.SizeOf<SYSTEM_MEMORY_LIST_INFORMATION>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            int status = NtQuerySystemInformation(SystemMemoryListInformation, buffer, size, out _);
            if (status != 0) return 0.0;

            var info = Marshal.PtrToStructure<SYSTEM_MEMORY_LIST_INFORMATION>(buffer);
            ulong standbyPages = 0;
            if (info.PageCountByPriority != null)
            {
                foreach (var count in info.PageCountByPriority)
                    standbyPages += count.ToUInt64();
            }
            return (double)(standbyPages * (ulong)Environment.SystemPageSize) / (1024 * 1024 * 1024);
        }
        catch (Exception ex)
        {
            _log.LogInfo($"[MemoryOptimizer] Standby list query skipped: {ex.Message}");
            return 0.0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private bool TryExecuteMemoryListCommand(int command)
    {
        try
        {
            int cmd = command;
            return NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int)) == 0;
        }
        catch (Exception ex)
        {
            _log.LogInfo($"[MemoryOptimizer] Memory list command {command} skipped: {ex.Message}");
            return false;
        }
    }

    private static void EnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenAdjustPrivileges | TokenQuery, out var token))
            return;

        try
        {
            if (!LookupPrivilegeValue(null, privilegeName, out var luid))
                return;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };
            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }
}
