using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Collects machine hardware and session information for the dashboard.</summary>
internal static class HardwareInfo
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public static MonitorDto[] GetMonitors()
    {
        var screens = Screen.AllScreens;
        return screens.Select((screen, index) => new MonitorDto(
            index,
            screen.DeviceName,
            screen.Bounds.X,
            screen.Bounds.Y,
            screen.Bounds.Width,
            screen.Bounds.Height,
            screen.Primary)).ToArray();
    }

    /// <summary>Returns the requested monitor, -1 for the whole virtual screen, or the primary one.</summary>
    public static MonitorDto GetMonitor(int index)
    {
        var monitors = GetMonitors();
        if (index < 0)
        {
            var bounds = SystemInformation.VirtualScreen;
            return new MonitorDto(-1, "All monitors", bounds.X, bounds.Y, bounds.Width, bounds.Height, false);
        }

        return monitors.FirstOrDefault(monitor => monitor.Index == index)
               ?? monitors.FirstOrDefault(monitor => monitor.Primary)
               ?? monitors[0];
    }

    public static HardwareInfoDto Get()
    {
        var (totalRam, availableRam) = GetMemory();
        var monitors = GetMonitors();
        return new HardwareInfoDto(
            Environment.MachineName,
            Environment.UserName,
            Environment.UserDomainName,
            RuntimeInformation.OSDescription,
            Environment.OSVersion.VersionString,
            RuntimeInformation.ProcessArchitecture.ToString(),
            GetCpuName(),
            Environment.ProcessorCount,
            totalRam,
            availableRam,
            GetGpus(),
            FileTools.GetDrives(),
            TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds,
            IsElevated(),
            monitors.Select(m => $"{m.DeviceName}  {m.Width}x{m.Height}{(m.Primary ? " (primary)" : "")}").ToArray());
    }

    private static (long Total, long Available) GetMemory()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status))
            {
                return ((long)status.TotalPhysical, (long)status.AvailablePhysical);
            }
        }
        catch
        {
            // Fall through to unknown.
        }

        return (0, 0);
    }

    private static string GetCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = key?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }
        catch
        {
            // Registry not readable.
        }

        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "Unknown CPU";
    }

    private static string[] GetGpus()
    {
        var gpus = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (key is not null)
            {
                foreach (var subName in key.GetSubKeyNames())
                {
                    if (!subName.All(char.IsDigit))
                    {
                        continue;
                    }

                    using var sub = key.OpenSubKey(subName);
                    var description = sub?.GetValue("DriverDesc")?.ToString();
                    if (!string.IsNullOrWhiteSpace(description) && !gpus.Contains(description))
                    {
                        gpus.Add(description);
                    }
                }
            }
        }
        catch
        {
            // Best effort.
        }

        return gpus.ToArray();
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
