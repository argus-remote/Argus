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

    public static ProcessListDto List()
    {
        var now = DateTime.UtcNow;
        var cores = Environment.ProcessorCount;
        var entries = new List<ProcessEntryDto>();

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
                        process.ProcessName,
                        Math.Round(cpu, 1),
                        workingSet,
                        title,
                        started,
                        path,
                        company,
                        description));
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

    public static void Kill(int pid, bool tree)
    {
        using var process = Process.GetProcessById(pid);
        process.Kill(tree);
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

    public static void Suspend(int pid) => ToggleSuspend(pid, true);

    public static void Resume(int pid) => ToggleSuspend(pid, false);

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
