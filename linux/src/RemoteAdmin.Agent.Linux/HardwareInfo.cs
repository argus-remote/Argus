using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Collects machine hardware and session information for the dashboard (Linux edition).</summary>
internal static class HardwareInfo
{
    private static MonitorDto[]? _cachedMonitors;
    private static long _cachedAt;

    /// <summary>Monitors as reported by xrandr (X11) or wlr-randr (Wayland); a virtual screen otherwise.</summary>
    public static MonitorDto[] GetMonitors()
    {
        var now = Environment.TickCount64;
        if (_cachedMonitors is not null && now - _cachedAt < 10_000)
        {
            return _cachedMonitors;
        }

        MonitorDto[] monitors = Array.Empty<MonitorDto>();
        try
        {
            if (!Platform.IsWayland && Platform.HasTool("xrandr"))
            {
                var (_, output) = Platform.Exec("xrandr", new[] { "--listmonitors" }, timeoutMs: 5000);
                var index = 0;
                foreach (var line in output.Split('\n'))
                {
                    // " 0: +*eDP-1 1920/344x1080/194+0+0  eDP-1"
                    var match = Regex.Match(line, @"^\s*(\d+):\s+\+?\*?(\S+)\s+(\d+)/\d+x(\d+)/\d+\+(\d+)\+(\d+)");
                    if (!match.Success)
                    {
                        continue;
                    }

                    var primary = line.Contains("+*");
                    monitors = monitors.Append(new MonitorDto(
                        index++,
                        match.Groups[2].Value,
                        int.Parse(match.Groups[5].Value),
                        int.Parse(match.Groups[6].Value),
                        int.Parse(match.Groups[3].Value),
                        int.Parse(match.Groups[4].Value),
                        primary)).ToArray();
                }
            }
            else if (Platform.IsWayland && Platform.HasTool("wlr-randr"))
            {
                var (_, output) = Platform.Exec("wlr-randr", Array.Empty<string>(), timeoutMs: 5000);
                var index = 0;
                foreach (var line in output.Split('\n'))
                {
                    // "eDP-1 \"ViewSonic ...\" (enabled) 1920x1080 px, 0,0"
                    var match = Regex.Match(line, @"^(\S+).*?(\d+)x(\d+) px,\s*(-?\d+),\s*(-?\d+)");
                    if (!match.Success)
                    {
                        continue;
                    }

                    monitors = monitors.Append(new MonitorDto(
                        index++,
                        match.Groups[1].Value,
                        int.Parse(match.Groups[4].Value),
                        int.Parse(match.Groups[5].Value),
                        int.Parse(match.Groups[2].Value),
                        int.Parse(match.Groups[3].Value),
                        index == 1)).ToArray();
                }
            }
        }
        catch
        {
            // No display server: keep the virtual monitor.
        }

        if (monitors.Length == 0)
        {
            monitors = new[] { new MonitorDto(0, "Primary", 0, 0, 1920, 1080, true) };
        }

        _cachedMonitors = monitors;
        _cachedAt = now;
        return monitors;
    }

    /// <summary>Returns the requested monitor, -1 for the whole virtual screen, or the primary one.</summary>
    public static MonitorDto GetMonitor(int index)
    {
        var monitors = GetMonitors();
        if (index < 0)
        {
            var width = monitors.Max(m => m.X + m.Width);
            var height = monitors.Max(m => m.Y + m.Height);
            return new MonitorDto(-1, "All monitors", 0, 0, width, height, false);
        }

        return monitors.FirstOrDefault(monitor => monitor.Index == index)
               ?? monitors.FirstOrDefault(monitor => monitor.Primary)
               ?? monitors[0];
    }

    public static int ActiveMonitorIndex(MonitorDto[] monitors)
    {
        try
        {
            var cursor = InputSender.Cursor();
            for (var index = 0; index < monitors.Length; index++)
            {
                var monitor = monitors[index];
                if (cursor.X >= monitor.X && cursor.X < monitor.X + monitor.Width
                    && cursor.Y >= monitor.Y && cursor.Y < monitor.Y + monitor.Height)
                {
                    return index;
                }
            }
        }
        catch
        {
            // No pointer available.
        }

        return 0;
    }

    public static HardwareInfoDto Get()
    {
        long totalRam;
        long availableRam;
        if (Platform.IsMac)
        {
            var (_, memsize) = Platform.Exec("sysctl", new[] { "-n", "hw.memsize" }, timeoutMs: 5000);
            totalRam = long.TryParse(memsize.Trim(), out var macRam) ? macRam : 0;
            availableRam = 0;
        }
        else
        {
            totalRam = Platform.ProcValue("/proc/meminfo", "MemTotal:") * 1024;
            availableRam = Platform.ProcValue("/proc/meminfo", "MemAvailable:") * 1024;
        }

        var monitors = GetMonitors();
        return new HardwareInfoDto(
            Environment.MachineName,
            Environment.UserName,
            ReadFirstLine("/etc/hostname", Environment.MachineName),
            RuntimeInformation.OSDescription,
            ReadOsRelease("VERSION_ID", Environment.OSVersion.VersionString),
            RuntimeInformation.ProcessArchitecture.ToString(),
            GetCpuName(),
            Environment.ProcessorCount,
            totalRam,
            availableRam,
            GetGpus(),
            FileTools.GetDrives(),
            Platform.UptimeSeconds(),
            Platform.IsElevated,
            monitors.Select(m => $"{m.DeviceName}  {m.Width}x{m.Height}{(m.Primary ? " (primary)" : "")}").ToArray());
    }

    private static string ReadFirstLine(string path, string fallback)
    {
        try
        {
            var line = File.ReadLines(path).FirstOrDefault()?.Trim();
            return string.IsNullOrEmpty(line) ? fallback : line;
        }
        catch
        {
            return fallback;
        }
    }

    private static string ReadOsRelease(string key, string fallback)
    {
        try
        {
            foreach (var line in File.ReadLines("/etc/os-release"))
            {
                if (line.StartsWith(key + "=", StringComparison.Ordinal))
                {
                    return line[(key.Length + 1)..].Trim('"');
                }
            }
        }
        catch
        {
            // /etc/os-release is optional.
        }

        return fallback;
    }

    private static string GetCpuName()
    {
        if (Platform.IsMac)
        {
            var (_, brand) = Platform.Exec("sysctl", new[] { "-n", "machdep.cpu.brand_string" }, timeoutMs: 5000);
            return brand.Trim().Length > 0 ? brand.Trim() : RuntimeInformation.ProcessArchitecture.ToString();
        }

        try
        {
            foreach (var line in File.ReadLines("/proc/cpuinfo"))
            {
                if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                {
                    var name = line.Split(':', 2).Last().Trim();
                    if (name.Length > 0)
                    {
                        return name;
                    }
                }
            }
        }
        catch
        {
            // /proc/cpuinfo unreadable.
        }

        return RuntimeInformation.ProcessArchitecture.ToString();
    }

    private static string[] GetGpus()
    {
        var gpus = new List<string>();
        try
        {
            if (Platform.HasTool("lspci"))
            {
                var (_, output) = Platform.Exec("lspci", new[] { "-mm" }, timeoutMs: 10000);
                foreach (var line in output.Split('\n'))
                {
                    if (line.Contains("VGA compatible controller", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("3D controller", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Display controller", StringComparison.OrdinalIgnoreCase))
                    {
                        gpus.Add(line.Trim());
                    }
                }
            }
            else
            {
                foreach (var dir in Directory.EnumerateDirectories("/sys/class/drm"))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith("card", StringComparison.Ordinal) && !name.Contains('-'))
                    {
                        gpus.Add(name);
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
}
