using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Detailed process list with per-process CPU usage sampled between calls.</summary>
internal static class ProcessTools
{
    private const uint ProcessSuspendResume = 0x0800;

    private static readonly ConcurrentDictionary<int, (TimeSpan Cpu, DateTime Time)> Samples = new();

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Reads a process counter that protected processes may refuse.</summary>
    private static long SafeValue(Func<long> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return 0;
        }
    }

    public static ProcessListDto List()
    {
        var now = DateTime.UtcNow;
        var cores = Environment.ProcessorCount;
        var entries = new List<ProcessEntryDto>();
        var parents = GetParentPids();

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var title = "";
                    long workingSet = 0;
                    DateTimeOffset? started = null;
                    string path = "";
                    string company = "";
                    string description = "";
                    double cpu = 0;

                    try
                    {
                        title = process.MainWindowTitle;
                    }
                    catch
                    {
                        // Protected process.
                    }

                    try
                    {
                        workingSet = process.WorkingSet64;
                    }
                    catch
                    {
                        // Protected process.
                    }

                    try
                    {
                        started = new DateTimeOffset(process.StartTime);
                    }
                    catch
                    {
                        // Protected process.
                    }

                    try
                    {
                        path = process.MainModule?.FileName ?? "";
                    }
                    catch
                    {
                        // Protected process.
                    }

                    if (path.Length > 0)
                    {
                        try
                        {
                            var version = FileVersionInfo.GetVersionInfo(path);
                            company = version.CompanyName ?? "";
                            description = version.FileDescription ?? "";
                        }
                        catch
                        {
                            // No version resource.
                        }
                    }

                    try
                    {
                        var cpuTime = process.TotalProcessorTime;
                        if (Samples.TryGetValue(process.Id, out var previous))
                        {
                            var elapsed = (now - previous.Time).TotalMilliseconds;
                            if (elapsed > 0)
                            {
                                cpu = Math.Clamp(
                                    (cpuTime - previous.Cpu).TotalMilliseconds / elapsed / cores * 100.0,
                                    0,
                                    100);
                            }
                        }

                        Samples[process.Id] = (cpuTime, now);
                    }
                    catch
                    {
                        // Protected process.
                    }

                    entries.Add(new ProcessEntryDto(
                        process.Id,
                        parents.TryGetValue(process.Id, out var parentPid) ? parentPid : 0,
                        process.ProcessName,
                        Math.Round(cpu, 1),
                        workingSet,
                        title,
                        started,
                        path,
                        company,
                        description,
                        SafeValue(() => process.PrivateMemorySize64),
                        SafeValue(() => process.PagedMemorySize64),
                        (int)SafeValue(() => process.HandleCount),
                        (int)SafeValue(() => process.Threads.Count),
                        SafeValue(() => process.VirtualMemorySize64)));
                }
                catch
                {
                    // Process vanished.
                }
            }
        }

        // Forget samples of processes that no longer exist.
        var alive = entries.Select(entry => entry.Pid).ToHashSet();
        foreach (var pid in Samples.Keys)
        {
            if (!alive.Contains(pid))
            {
                Samples.TryRemove(pid, out _);
            }
        }

        return new ProcessListDto(entries.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>PID -> parent PID for every running process (Toolhelp snapshot).</summary>
    private static Dictionary<int, int> GetParentPids()
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return parents;
        }

        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    parents[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return parents;
    }

    private const uint Th32csSnapProcess = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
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
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll")]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    public static void Kill(int pid, bool tree)
    {
        using var process = Process.GetProcessById(pid);
        try
        {
            // Ask the window to close first (WM_CLOSE), like Task Manager's "End task".
            if (!tree && process.CloseMainWindow() && process.WaitForExit(2000))
            {
                return;
            }
        }
        catch
        {
            // The process may have exited already.
        }

        if (!process.HasExited)
        {
            process.Kill(tree);
        }
    }

    public static void SetPriority(int pid, string priority)
    {
        if (!Enum.TryParse<ProcessPriorityClass>(priority, true, out var value))
        {
            throw new ArgumentException($"Unknown priority '{priority}'");
        }

        using var process = Process.GetProcessById(pid);
        process.PriorityClass = value;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(IntPtr processHandle, int processInformationClass, ref int processInformation, int processInformationLength);

    private const int ProcessIoPriority = 33;

    /// <summary>Sets the I/O priority of a running process (VeryLow, Low, Normal, High).</summary>
    public static void SetIoPriority(int pid, string priority)
    {
        var value = priority.ToLowerInvariant() switch
        {
            "verylow" => 0,
            "low" => 1,
            "normal" => 2,
            "high" => 3,
            _ => throw new ArgumentException($"Unknown I/O priority '{priority}'")
        };
        using var process = Process.GetProcessById(pid);
        var status = NtSetInformationProcess(process.Handle, ProcessIoPriority, ref value, sizeof(int));
        if (status < 0)
        {
            throw new InvalidOperationException($"NtSetInformationProcess failed (0x{status:X8}) - the process may be protected.");
        }
    }

    public static void Suspend(int pid) => ToggleSuspend(pid, true);

    public static void Resume(int pid) => ToggleSuspend(pid, false);

    /// <summary>Threads of a process with their state and priority.</summary>
    public static ThreadListDto Threads(int pid)
    {
        using var process = Process.GetProcessById(pid);
        var threads = new List<ThreadDto>();
        foreach (ProcessThread thread in process.Threads)
        {
            using (thread)
            {
                var state = "?";
                var wait = "?";
                var priority = "?";
                long cpu = 0;
                try
                {
                    state = thread.ThreadState.ToString();
                    wait = thread.WaitReason.ToString();
                    priority = thread.PriorityLevel.ToString();
                    cpu = (long)thread.TotalProcessorTime.TotalMilliseconds;
                }
                catch
                {
                    // Protected thread.
                }

                threads.Add(new ThreadDto(thread.Id, state, wait, priority, cpu));
            }
        }

        return new ThreadListDto(threads.OrderByDescending(thread => thread.CpuMs).ToArray());
    }

    // ---------------------------------------------------------------- window enumeration

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int max);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    public static WindowListDto ListWindows()
    {
        var windows = new List<WindowEntryDto>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window))
            {
                return true;
            }

            var length = GetWindowTextLength(window);
            if (length == 0)
            {
                return true;
            }

            var title = new System.Text.StringBuilder(length + 1);
            GetWindowText(window, title, title.Capacity);
            GetWindowThreadProcessId(window, out var pid);
            var className = new System.Text.StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            windows.Add(new WindowEntryDto(window.ToInt64(), (int)pid, title.ToString(), className.ToString(), true));
            return true;
        }, IntPtr.Zero);

        return new WindowListDto(windows.OrderBy(window => window.Title, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static object ActivateWindow(long handle)
    {
        var window = new IntPtr(handle);
        ShowWindow(window, 9); // SW_RESTORE
        SetForegroundWindow(window);
        return new { };
    }

    /// <summary>Owner (user and domain) of a process, through WMI.</summary>
    public static OwnerDto Owner(int pid)
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            $"SELECT * FROM Win32_Process WHERE ProcessId = {pid}");
        foreach (System.Management.ManagementObject process in searcher.Get())
        {
            using (process)
            {
                var owner = (System.Management.ManagementBaseObject?)process.InvokeMethod("GetOwner", null, null);
                return new OwnerDto(
                    owner?["User"]?.ToString() ?? "",
                    owner?["Domain"]?.ToString() ?? "");
            }
        }

        throw new InvalidOperationException("Process not found.");
    }

    /// <summary>Checks the Authenticode signature of a process' executable.</summary>
    public static SignatureDto Signature(int pid)    {
        using var process = Process.GetProcessById(pid);
        var path = process.MainModule?.FileName ?? throw new InvalidOperationException("No executable path.");
        try
        {
            using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
            return new SignatureDto(true, certificate.Subject);
        }
        catch
        {
            return new SignatureDto(false, "");
        }
    }

    /// <summary>Reads or changes the CPU affinity mask of a process.</summary>
    public static AffinityDto Affinity(int pid, long mask)
    {
        using var process = Process.GetProcessById(pid);
        if (mask > 0)
        {
            process.ProcessorAffinity = (IntPtr)mask;
        }

        return new AffinityDto(process.ProcessorAffinity.ToInt64());
    }

    public static ProcessModuleListDto Modules(int pid)    {
        using var process = Process.GetProcessById(pid);
        var modules = new List<ProcessModuleDto>();
        foreach (ProcessModule module in process.Modules)
        {
            using (module)
            {
                var version = "";
                try
                {
                    version = module.FileVersionInfo.FileVersion ?? "";
                }
                catch
                {
                    // No version resource.
                }

                modules.Add(new ProcessModuleDto(module.ModuleName, module.FileName, module.ModuleMemorySize, version));
            }
        }

        return new ProcessModuleListDto(modules.OrderBy(module => module.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private const uint ProcessQueryInformation = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr process, IntPtr address, out MemoryBasicInformation information, nuint length);

    public static MemoryMapDto MemoryMap(int pid)
    {
        var handle = OpenProcess(ProcessQueryInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var regions = new List<MemoryRegionDto>();
            var address = IntPtr.Zero;
            var size = (nuint)Marshal.SizeOf<MemoryBasicInformation>();
            while (regions.Count < 5000 && VirtualQueryEx(handle, address, out var info, size) != 0)
            {
                if (info.State != 0x10000) // skip free regions
                {
                    regions.Add(new MemoryRegionDto(
                        $"0x{info.BaseAddress.ToInt64():X}",
                        (long)info.RegionSize,
                        StateText(info.State),
                        TypeText(info.Type),
                        ProtectText(info.Protect)));
                }

                var next = info.BaseAddress.ToInt64() + (long)info.RegionSize;
                if (next <= address.ToInt64())
                {
                    break;
                }

                address = new IntPtr(next);
            }

            return new MemoryMapDto(regions.ToArray());
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string StateText(uint state) => state switch
    {
        0x1000 => "Commit",
        0x2000 => "Reserve",
        _ => $"0x{state:X}"
    };

    private static string TypeText(uint type) => type switch
    {
        0x20000 => "Private",
        0x40000 => "Mapped",
        0x1000000 => "Image",
        _ => "-"
    };

    private static string ProtectText(uint protect) => (protect & 0xFF) switch
    {
        0x01 => "No access",
        0x02 => "R",
        0x04 => "RW",
        0x08 => "WC",
        0x10 => "X",
        0x20 => "RX",
        0x40 => "RWX",
        0x80 => "WCX",
        _ => $"0x{protect:X}"
    };

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    /// <summary>Minimizes, maximizes, restores or pins the main window of a process.</summary>
    public static object Window(int pid, string action)
    {
        using var process = Process.GetProcessById(pid);
        var handle = process.MainWindowHandle;
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("This process has no main window.");
        }

        if (action is "ontop" or "normal")
        {
            // HWND_TOPMOST / HWND_NOTOPMOST, SWP_NOMOVE | SWP_NOSIZE
            SetWindowPos(handle, action == "ontop" ? new IntPtr(-1) : new IntPtr(-2), 0, 0, 0, 0, 0x0003);
            return new { };
        }

        ShowWindow(handle, action switch
        {
            "minimize" => 6,
            "maximize" => 3,
            _ => 9
        });
        return new { };
    }

    /// <summary>Suspends or resumes every process owned by a user (owner read from tasklist).</summary>
    public static AdminShellResultDto SuspendUserProcesses(string user, bool suspend)
    {
        user = (user ?? "").Trim();
        if (user.Length == 0)
        {
            throw new ArgumentException("A user name is required.");
        }

        var startInfo = new ProcessStartInfo("tasklist.exe", "/FO CSV /NH")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var tasklist = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start tasklist.exe");
        var output = tasklist.StandardOutput.ReadToEnd();
        tasklist.WaitForExit(30000);

        var done = new List<string>();
        var failed = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            var fields = SplitCsvLine(line.Trim());
            if (fields.Count < 6 || !int.TryParse(fields[1], out var pid))
            {
                continue;
            }

            var owner = fields[5];
            if (!owner.Equals(user, StringComparison.OrdinalIgnoreCase)
                && !owner.EndsWith("\\" + user, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                ToggleSuspend(pid, suspend);
                done.Add($"{fields[0]} ({pid})");
            }
            catch (Exception exception)
            {
                failed.Add($"{fields[0]} ({pid}): {exception.Message}");
            }
        }

        return new AdminShellResultDto(
            $"{(suspend ? "Suspended" : "Resumed")} {done.Count} process(es) of {user}: {string.Join(", ", done)}"
            + (failed.Count > 0 ? Environment.NewLine + "Failed: " + string.Join("; ", failed) : ""),
            failed.Count == 0 ? 0 : 1);
    }

    private static List<string> SplitCsvLine(string line)
    {
        var values = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var character in line)
        {
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (character == ',' && !quoted)
            {
                values.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(character);
            }
        }

        values.Add(current.ToString());
        return values;
    }

    private static void ToggleSuspend(int pid, bool suspend)
    {
        var handle = OpenProcess(ProcessSuspendResume, false, pid);
        if (handle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var status = suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle);
            if (status != 0)
            {
                throw new InvalidOperationException($"NTSTATUS 0x{status:X8}");
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
