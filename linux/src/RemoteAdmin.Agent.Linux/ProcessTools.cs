using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Process tools backed by /proc, with per-process CPU usage sampled between calls.</summary>
internal static class ProcessTools
{
    private static readonly ConcurrentDictionary<int, (double CpuSeconds, long Timestamp)> Samples = new();

    private static double ClockTicks => 100.0; // _SC_CLK_TCK is 100 on every mainstream Linux.

    public static ProcessListDto List()
    {
        if (OperatingSystem.IsWindows())
        {
            return ListWindowsProcesses();
        }

        if (Platform.IsMac)
        {
            return ListMac();
        }

        var now = Environment.TickCount64;
        var cores = Environment.ProcessorCount;
        var entries = new List<ProcessEntryDto>();

        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            var pidText = Path.GetFileName(dir);
            if (!int.TryParse(pidText, out var pid))
            {
                continue;
            }

            try
            {
                var stat = ReadStat(pid);
                if (stat is null)
                {
                    continue;
                }

                var (name, parentPid, cpuSeconds, state) = stat.Value;
                double cpu = 0;
                if (Samples.TryGetValue(pid, out var previous))
                {
                    var elapsed = (now - previous.Timestamp) / 1000.0;
                    if (elapsed > 0)
                    {
                        cpu = Math.Clamp((cpuSeconds - previous.CpuSeconds) / elapsed / cores * 100.0, 0, 100);
                    }
                }

                Samples[pid] = (cpuSeconds, now);

                var rss = Platform.ProcValue(Path.Combine(dir, "status"), "VmRSS:") * 1024;
                var privateBytes = 0L;
                var handles = 0;
                var threads = 0;
                try
                {
                    // Private resident memory = resident pages minus pages shared with other mappings.
                    var statm = File.ReadAllText(Path.Combine(dir, "statm")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (statm.Length >= 3 && long.TryParse(statm[1], out var resident) && long.TryParse(statm[2], out var shared))
                    {
                        privateBytes = Math.Max(0, resident - shared) * Environment.SystemPageSize;
                    }
                }
                catch
                {
                    // Vanished.
                }

                try
                {
                    handles = Directory.EnumerateFileSystemEntries(Path.Combine(dir, "fd")).Count();
                }
                catch
                {
                    // Permission denied or vanished.
                }

                threads = (int)Platform.ProcValue(Path.Combine(dir, "status"), "Threads:");
                string path = "";
                try
                {
                    path = new FileInfo(Path.Combine(dir, "exe")).LinkTarget ?? "";
                }
                catch
                {
                    // Kernel thread or protected process.
                }

                var title = state == 'Z' ? "(zombie)" : "";
                try
                {
                    var cmdline = File.ReadAllText(Path.Combine(dir, "cmdline")).Replace('\0', ' ').Trim();
                    if (cmdline.Length > 0)
                    {
                        title = cmdline.Length > 200 ? cmdline[..200] : cmdline;
                    }
                }
                catch
                {
                    // Vanished.
                }

                DateTimeOffset? started = null;
                try
                {
                    started = new DateTimeOffset(Process.GetProcessById(pid).StartTime);
                }
                catch
                {
                    // Protected process.
                }

                var (company, description) = ReadElfMetadata(path);
                entries.Add(new ProcessEntryDto(
                    pid,
                    parentPid,
                    name,
                    Math.Round(cpu, 1),
                    rss,
                    title,
                    started,
                    path,
                    company,
                    description,
                    privateBytes,
                    handles,
                    threads));
            }
            catch
            {
                // Process vanished while reading.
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

    /// <summary>Windows process list through the .NET API (development build of the Linux agent).</summary>
    private static ProcessListDto ListWindowsProcesses()
    {
        var now = Environment.TickCount64;
        var cores = Environment.ProcessorCount;
        var entries = new List<ProcessEntryDto>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var title = "";
                    try { title = process.MainWindowTitle; } catch { /* protected */ }
                    long workingSet = 0;
                    try { workingSet = process.WorkingSet64; } catch { /* protected */ }
                    DateTimeOffset? started = null;
                    try { started = new DateTimeOffset(process.StartTime); } catch { /* protected */ }
                    string path = "";
                    try { path = process.MainModule?.FileName ?? ""; } catch { /* protected */ }

                    double cpu = 0;
                    try
                    {
                        var cpuSeconds = process.TotalProcessorTime.TotalSeconds;
                        if (Samples.TryGetValue(process.Id, out var previous))
                        {
                            var elapsed = (now - previous.Timestamp) / 1000.0;
                            if (elapsed > 0)
                            {
                                cpu = Math.Clamp((cpuSeconds - previous.CpuSeconds) / elapsed / cores * 100.0, 0, 100);
                            }
                        }

                        Samples[process.Id] = (cpuSeconds, now);
                    }
                    catch
                    {
                        // Protected process.
                    }

                    entries.Add(new ProcessEntryDto(
                        process.Id, 0, process.ProcessName, Math.Round(cpu, 1), workingSet, title, started, path, "", ""));
                }
                catch
                {
                    // Process vanished.
                }
            }
        }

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

    /// <summary>macOS process list through ps (no /proc on Apple systems).</summary>
    private static ProcessListDto ListMac()
    {
        var entries = new List<ProcessEntryDto>();
        var (exitCode, output) = Platform.Exec(
            "ps",
            new[] { "-axo", "pid=,ppid=,pcpu=,rss=,comm=,args=" },
            timeoutMs: 15000);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(output.Trim());
        }

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5
                || !int.TryParse(parts[0], out var pid)
                || !int.TryParse(parts[1], out var parentPid)
                || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var cpu)
                || !long.TryParse(parts[3], out var rss))
            {
                continue;
            }

            var path = parts[4];
            var title = parts.Length > 5 ? parts[5].Trim() : "";
            entries.Add(new ProcessEntryDto(
                pid, parentPid, Path.GetFileName(path), Math.Round(cpu, 1), rss * 1024,
                title.Length > 200 ? title[..200] : title, null, path, "", ""));
        }

        return new ProcessListDto(entries.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>Reads /proc/pid/stat: name, ppid, total CPU seconds.</summary>
    private static (string Name, int ParentPid, double CpuSeconds, char State)? ReadStat(int pid)
    {
        try
        {
            var text = File.ReadAllText($"/proc/{pid}/stat");
            var open = text.IndexOf('(');
            var close = text.LastIndexOf(')');
            if (open < 0 || close < open)
            {
                return null;
            }

            var name = text[(open + 1)..close];
            var fields = text[(close + 2)..].Split(' ');
            // Fields start at #3 (state); utime is #14, stime #15, cutime #16, cstime #17 → index 11..14 here.
            var state = fields[0].Length > 0 ? fields[0][0] : '?';
            var ppid = int.Parse(fields[1], CultureInfo.InvariantCulture);
            var utime = double.Parse(fields[11], CultureInfo.InvariantCulture);
            var stime = double.Parse(fields[12], CultureInfo.InvariantCulture);
            return (name, ppid, (utime + stime) / ClockTicks, state);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Company and description from the ELF binary when it comes from a package.</summary>
    private static (string Company, string Description) ReadElfMetadata(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return ("", "");
        }

        try
        {
            if (Platform.HasTool("dpkg") && File.Exists(path))
            {
                var (exitCode, output) = Platform.Exec("dpkg", new[] { "-S", path }, timeoutMs: 5000);
                if (exitCode == 0 && output.Contains(':'))
                {
                    var package = output.Split(':')[0].Trim();
                    return (package, "Package " + package);
                }
            }
        }
        catch
        {
            // Metadata is best effort.
        }

        return ("", "");
    }

    public static void Kill(int pid, bool tree)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.GetProcessById(pid);
            try
            {
                // Ask the window to close first, like Task Manager's "End task".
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

            return;
        }

        if (tree)
        {
            foreach (var child in Descendants(pid))
            {
                TrySignal(child, "KILL");
            }
        }

        TrySignal(pid, "TERM");
        for (var i = 0; i < 20; i++)
        {
            if (!Directory.Exists($"/proc/{pid}"))
            {
                return;
            }

            Thread.Sleep(100);
        }

        TrySignal(pid, "KILL");
    }

    private static IEnumerable<int> Descendants(int pid)
    {
        var children = new Dictionary<int, List<int>>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var candidate))
            {
                continue;
            }

            var stat = ReadStat(candidate);
            if (stat is null)
            {
                continue;
            }

            if (!children.TryGetValue(stat.Value.ParentPid, out var list))
            {
                children[stat.Value.ParentPid] = list = new List<int>();
            }

            list.Add(candidate);
        }

        var stack = new Stack<int>();
        stack.Push(pid);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (children.TryGetValue(current, out var list))
            {
                foreach (var child in list)
                {
                    stack.Push(child);
                    yield return child;
                }
            }
        }
    }

    private static void TrySignal(int pid, string signal)
    {
        try
        {
            Platform.Exec("kill", new[] { $"-{signal}", pid.ToString() }, timeoutMs: 5000);
        }
        catch
        {
            // Already gone.
        }
    }

    public static void SetPriority(int pid, string priority)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.GetProcessById(pid);
            process.PriorityClass = Enum.Parse<ProcessPriorityClass>(priority, true);
            return;
        }

        var nice = priority.ToLowerInvariant() switch
        {
            "idle" => 19,
            "belownormal" => 10,
            "abovenormal" => -5,
            "high" => -10,
            "realtime" => -20,
            "normal" => 0,
            _ when int.TryParse(priority, out var value) => Math.Clamp(value, -20, 19),
            _ => throw new ArgumentException($"Unknown priority '{priority}'")
        };

        var (exitCode, output) = Platform.Exec("renice", new[] { nice.ToString(), "-p", pid.ToString() }, timeoutMs: 5000);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(output.Trim());
        }
    }

    public static void Suspend(int pid) => TrySignal(pid, "STOP");

    public static void Resume(int pid) => TrySignal(pid, "CONT");

    /// <summary>Threads of a process with their state and priority.</summary>
    public static ThreadListDto Threads(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.GetProcessById(pid);
            var windowsThreads = new List<ThreadDto>();
            foreach (ProcessThread thread in process.Threads)
            {
                using (thread)
                {
                    string threadState = "?", wait = "?", threadPriority = "?";
                    long cpuMs = 0;
                    try
                    {
                        threadState = thread.ThreadState.ToString();
                        wait = thread.WaitReason.ToString();
                        threadPriority = thread.PriorityLevel.ToString();
                        cpuMs = (long)thread.TotalProcessorTime.TotalMilliseconds;
                    }
                    catch
                    {
                        // Protected thread.
                    }

                    windowsThreads.Add(new ThreadDto(thread.Id, threadState, wait, threadPriority, cpuMs));
                }
            }

            return new ThreadListDto(windowsThreads.OrderByDescending(thread => thread.CpuMs).ToArray());
        }

        if (Platform.IsMac)
        {
            throw new NotSupportedException("Thread details are not available on macOS yet.");
        }

        var threads = new List<ThreadDto>();
        var taskDir = $"/proc/{pid}/task";
        if (!Directory.Exists(taskDir))
        {
            throw new InvalidOperationException("Process not found.");
        }

        foreach (var threadDir in Directory.EnumerateDirectories(taskDir))
        {
            if (!int.TryParse(Path.GetFileName(threadDir), out var tid))
            {
                continue;
            }

            try
            {
                var text = File.ReadAllText(Path.Combine(threadDir, "stat"));
                var close = text.LastIndexOf(')');
                var fields = text[(close + 2)..].Split(' ');
                var state = fields[0];
                var utime = double.Parse(fields[11], CultureInfo.InvariantCulture);
                var stime = double.Parse(fields[12], CultureInfo.InvariantCulture);
                var priority = fields[15];
                threads.Add(new ThreadDto(
                    tid,
                    StateText(state),
                    "",
                    priority,
                    (long)((utime + stime) / ClockTicks * 1000)));
            }
            catch
            {
                // Thread vanished.
            }
        }

        return new ThreadListDto(threads.OrderByDescending(thread => thread.CpuMs).ToArray());
    }

    private static string StateText(string state) => state switch
    {
        "R" => "Running",
        "S" => "Sleeping",
        "D" => "Disk wait",
        "Z" => "Zombie",
        "T" => "Stopped",
        "t" => "Tracing stop",
        "X" => "Dead",
        "I" => "Idle",
        _ => state
    };

    // ---------------------------------------------------------------- windows

    public static WindowListDto ListWindows()
    {
        var windows = new List<WindowEntryDto>();
        if (!Platform.HasDisplay || !Platform.HasTool("wmctrl"))
        {
            return new WindowListDto(windows.ToArray());
        }

        var (_, output) = Platform.Exec("wmctrl", new[] { "-l", "-p" }, timeoutMs: 10000);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // "0x01200007  0 1234   host title"
            var parts = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !long.TryParse(parts[0].Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle))
            {
                continue;
            }

            if (!int.TryParse(parts[2], out var pid))
            {
                continue;
            }

            windows.Add(new WindowEntryDto(handle, pid, parts[4], "", true));
        }

        return new WindowListDto(windows.OrderBy(window => window.Title, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static object ActivateWindow(long handle)
    {
        if (!Platform.HasTool("wmctrl"))
        {
            throw new NotSupportedException("Install wmctrl to control windows.");
        }

        Platform.Exec("wmctrl", new[] { "-i", "-a", "0x" + handle.ToString("x8") }, timeoutMs: 5000);
        return new { };
    }

    /// <summary>Minimizes, maximizes, restores or pins the main window of a process.</summary>
    public static object Window(int pid, string action)
    {
        if (!Platform.HasTool("wmctrl"))
        {
            throw new NotSupportedException("Install wmctrl to control windows.");
        }

        var window = ListWindows().Windows.FirstOrDefault(candidate => candidate.Pid == pid)
                     ?? throw new InvalidOperationException("This process has no window.");
        var id = "0x" + window.Handle.ToString("x8");
        switch (action)
        {
            case "minimize":
                Platform.Exec("xdotool", new[] { "windowminimize", id }, timeoutMs: 5000);
                break;
            case "maximize":
                Platform.Exec("wmctrl", new[] { "-i", "-r", id, "-b", "add,maximized_vert,maximized_horz" }, timeoutMs: 5000);
                break;
            case "ontop":
                Platform.Exec("wmctrl", new[] { "-i", "-r", id, "-b", "add,above" }, timeoutMs: 5000);
                break;
            case "normal":
                Platform.Exec("wmctrl", new[] { "-i", "-r", id, "-b", "remove,above" }, timeoutMs: 5000);
                break;
            default:
                Platform.Exec("wmctrl", new[] { "-i", "-a", id }, timeoutMs: 5000);
                break;
        }

        return new { };
    }

    /// <summary>Owner (user and group) of a process.</summary>
    public static OwnerDto Owner(int pid)
    {
        if (Platform.IsMac)
        {
            var (_, macOutput) = Platform.Exec("ps", new[] { "-o", "user=", "-p", pid.ToString() }, timeoutMs: 5000);
            return new OwnerDto(macOutput.Trim(), "");
        }

        var uid = Platform.ProcValue($"/proc/{pid}/status", "Uid:");
        if (!Directory.Exists($"/proc/{pid}"))
        {
            throw new InvalidOperationException("Process not found.");
        }

        var (_, output) = Platform.Exec("getent", new[] { "passwd", uid.ToString() }, timeoutMs: 5000);
        var parts = output.Trim().Split(':');
        return new OwnerDto(parts.Length > 0 ? parts[0] : uid.ToString(), parts.Length > 4 ? parts[4] : "");
    }

    /// <summary>Checks whether the executable belongs to a signed distribution package.</summary>
    public static SignatureDto Signature(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            using var windowsProcess = Process.GetProcessById(pid);
            var windowsPath = windowsProcess.MainModule?.FileName ?? throw new InvalidOperationException("No executable path.");
            try
            {
                using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(windowsPath);
                return new SignatureDto(true, certificate.Subject);
            }
            catch
            {
                return new SignatureDto(false, "");
            }
        }

        if (Platform.IsMac)
        {
            throw new NotSupportedException("Signature checks are not available on macOS yet.");
        }

        var path = new FileInfo($"/proc/{pid}/exe").LinkTarget ?? throw new InvalidOperationException("No executable path.");
        if (Platform.HasTool("dpkg"))
        {
            var (exitCode, output) = Platform.Exec("dpkg", new[] { "-S", path }, timeoutMs: 5000);
            if (exitCode == 0)
            {
                return new SignatureDto(true, output.Split(':')[0].Trim());
            }
        }

        return new SignatureDto(false, "");
    }

    /// <summary>Reads or changes the CPU affinity mask of a process.</summary>
    public static AffinityDto Affinity(int pid, long mask)
    {
        if (mask > 0 && Platform.HasTool("taskset"))
        {
            Platform.Exec("taskset", new[] { "-p", Convert.ToString(mask, 16), pid.ToString() }, timeoutMs: 5000);
        }

        var current = Platform.Exec("taskset", new[] { "-p", pid.ToString() }, timeoutMs: 5000);
        // "pid 1234's current affinity mask: f"
        var text = current.Output.Split(':').Last().Trim();
        return new AffinityDto(long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0);
    }

    public static ProcessModuleListDto Modules(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.GetProcessById(pid);
            var windowsModules = new List<ProcessModuleDto>();
            foreach (ProcessModule module in process.Modules)
            {
                using (module)
                {
                    windowsModules.Add(new ProcessModuleDto(module.ModuleName, module.FileName, module.ModuleMemorySize, ""));
                }
            }

            return new ProcessModuleListDto(windowsModules.OrderBy(module => module.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        }

        if (Platform.IsMac)
        {
            throw new NotSupportedException("Module lists are not available on macOS yet.");
        }

        var modules = new Dictionary<string, ProcessModuleDto>(StringComparer.Ordinal);
        try
        {
            foreach (var line in File.ReadLines($"/proc/{pid}/maps"))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 6)
                {
                    continue;
                }

                var path = string.Join(' ', parts[5..]);
                if (!path.StartsWith('/') || modules.ContainsKey(path))
                {
                    continue;
                }

                modules[path] = new ProcessModuleDto(Path.GetFileName(path), path, 0, "");
            }
        }
        catch
        {
            throw new InvalidOperationException("Process not found or access denied.");
        }

        return new ProcessModuleListDto(modules.Values.OrderBy(module => module.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static MemoryMapDto MemoryMap(int pid)
    {
        if (Platform.IsMac)
        {
            throw new NotSupportedException("Memory maps are not available on macOS yet.");
        }

        var regions = new List<MemoryRegionDto>();
        try
        {
            foreach (var line in File.ReadLines($"/proc/{pid}/maps"))
            {
                // 7f8e00000000-7f8e00021000 r-xp 00000000 08:01 1234 /usr/lib/x
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                var range = parts[0].Split('-');
                if (range.Length != 2
                    || !long.TryParse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var start)
                    || !long.TryParse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var end))
                {
                    continue;
                }

                var path = parts.Length >= 6 ? string.Join(' ', parts[5..]) : "";
                regions.Add(new MemoryRegionDto(
                    $"0x{start:X}",
                    end - start,
                    "Commit",
                    path.Length > 0 ? path : "anonymous",
                    parts[1]));
            }
        }
        catch
        {
            throw new InvalidOperationException("Process not found or access denied.");
        }

        return new MemoryMapDto(regions.ToArray());
    }
}
