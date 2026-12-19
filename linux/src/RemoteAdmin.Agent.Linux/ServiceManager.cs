using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Lists and controls systemd services (Linux equivalent of the Windows service manager).</summary>
internal static class ServiceManager
{
    public static ServiceEntryDto[] List()
    {
        if (Platform.IsMac)
        {
            return ListMac();
        }

        if (!Platform.HasTool("systemctl"))
        {
            throw new NotSupportedException("systemd is not available on this machine.");
        }

        var startupTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        var (_, unitFiles) = Platform.Exec("systemctl", new[] { "list-unit-files", "--type=service", "--no-pager", "--no-legend", "--plain" }, timeoutMs: 30000);
        foreach (var line in unitFiles.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                startupTypes[parts[0]] = parts[1] switch
                {
                    "enabled" => "Automatic",
                    "disabled" => "Manual",
                    "masked" => "Disabled",
                    "static" => "Static",
                    _ => parts[1]
                };
            }
        }

        var mainPids = ReadMainPids();
        var result = new List<ServiceEntryDto>();
        var (_, units) = Platform.Exec(
            "systemctl",
            new[] { "list-units", "--type=service", "--all", "--no-pager", "--no-legend", "--plain" },
            timeoutMs: 30000);
        foreach (var line in units.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // "ssh.service loaded active running OpenBSD Secure Shell server"
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || !parts[0].EndsWith(".service", StringComparison.Ordinal))
            {
                continue;
            }

            var name = parts[0];
            var active = parts[2];
            var sub = parts[3];
            var description = parts.Length > 4 ? string.Join(' ', parts[4..]) : name;
            result.Add(new ServiceEntryDto(
                name,
                description,
                StatusText(active, sub),
                startupTypes.TryGetValue(name, out var startup) ? startup : "Unknown",
                mainPids.TryGetValue(name, out var pid) ? pid : 0));
        }

        return result.OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>macOS services are launchd jobs.</summary>
    private static ServiceEntryDto[] ListMac()
    {
        var (exitCode, output) = Platform.Exec("launchctl", new[] { "list" }, timeoutMs: 15000);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(output.Trim());
        }

        var result = new List<ServiceEntryDto>();
        foreach (var line in output.Split('\n').Skip(1))
        {
            var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                continue;
            }

            var pid = int.TryParse(parts[0], out var parsed) ? parsed : 0;
            var status = parts[1] == "0"
                ? (pid > 0 ? "Running" : "Stopped")
                : "Failed";
            result.Add(new ServiceEntryDto(parts[2], parts[2], status, "launchd", pid));
        }

        return result.OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Maps service unit names to PIDs by reading the cgroup of each process (fast, no systemctl per unit).</summary>
    private static Dictionary<string, int> ReadMainPids()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var pidText = Path.GetFileName(dir);
                if (!int.TryParse(pidText, out var pid))
                {
                    continue;
                }

                try
                {
                    var cgroup = File.ReadAllText(Path.Combine(dir, "cgroup"));
                    var index = cgroup.IndexOf(".service", StringComparison.Ordinal);
                    if (index < 0)
                    {
                        continue;
                    }

                    var start = cgroup.LastIndexOf('/', index);
                    var unit = cgroup[(start + 1)..(index + ".service".Length)];
                    if (!map.ContainsKey(unit) || pid < map[unit])
                    {
                        map[unit] = pid;
                    }
                }
                catch
                {
                    // Process vanished.
                }
            }
        }
        catch
        {
            // /proc unavailable.
        }

        return map;
    }

    private static string StatusText(string active, string sub) => active switch
    {
        "active" => sub == "running" ? "Running" : "Active",
        "inactive" => "Stopped",
        "failed" => "Failed",
        "activating" => "Start pending",
        "deactivating" => "Stop pending",
        _ => active
    };

    public static void Control(string name, string action, string? startupType)
    {
        ValidateUnit(name);
        if (Platform.IsMac)
        {
            switch (action)
            {
                case "start":
                    Run("launchctl", "start", name);
                    break;
                case "stop":
                    Run("launchctl", "stop", name);
                    break;
                case "restart":
                    Run("launchctl", "stop", name, allowFailure: true);
                    Run("launchctl", "start", name);
                    break;
                case "config":
                    break;
                default:
                    throw new ArgumentException($"Unknown service action '{action}'");
            }

            return;
        }

        if (!string.IsNullOrEmpty(startupType))
        {
            switch (startupType)
            {
                case "Automatic" or "auto":
                    Run("systemctl", "enable", name);
                    break;
                case "Disabled" or "disabled":
                    Run("systemctl", "disable", name);
                    Run("systemctl", "mask", name, allowFailure: true);
                    break;
                case "Manual" or "manual":
                    Run("systemctl", "unmask", name, allowFailure: true);
                    Run("systemctl", "disable", name);
                    break;
            }
        }

        switch (action)
        {
            case "start":
                Run("systemctl", "start", name);
                break;
            case "stop":
                Run("systemctl", "stop", name);
                break;
            case "restart":
                Run("systemctl", "restart", name);
                break;
            case "config":
                break;
            default:
                throw new ArgumentException($"Unknown service action '{action}'");
        }
    }

    public static ServiceDetailsDto Details(string name)
    {
        ValidateUnit(name);
        if (Platform.IsMac)
        {
            var uid = Platform.Exec("id", new[] { "-u" }, timeoutMs: 5000).Output.Trim();
            var (_, print) = Platform.Exec("launchctl", new[] { "print", $"gui/{uid}/{name}" }, timeoutMs: 15000);
            return new ServiceDetailsDto(name, name, "", "", print.Length > 4000 ? print[..4000] : print);
        }

        var (_, output) = Platform.Exec(
            "systemctl",
            new[] { "show", name, "-p", "Id", "-p", "Description", "-p", "ExecStart", "-p", "User", "-p", "FragmentPath" },
            timeoutMs: 15000);

        var values = output.Split('\n')
            .Where(line => line.Contains('='))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);

        return new ServiceDetailsDto(
            name,
            values.GetValueOrDefault("Description", name),
            values.GetValueOrDefault("ExecStart", "").TrimStart('{', ' ').Split(';')[0].Trim(),
            values.GetValueOrDefault("User", "root"),
            values.GetValueOrDefault("FragmentPath", "") is { Length: > 0 } path ? $"Unit file: {path}" : "");
    }

    public static void Create(string name, string displayName, string binaryPath, string startupType)
    {
        ValidateUnit(name);
        if (!Platform.IsElevated)
        {
            throw new UnauthorizedAccessException("Creating a system service requires root.");
        }

        var unit = name.EndsWith(".service", StringComparison.Ordinal) ? name : name + ".service";
        var wantedBy = startupType is "Automatic" or "auto" ? "\n[Install]\nWantedBy=multi-user.target" : "";
        var content =
            "[Unit]\n" +
            $"Description={displayName}\n" +
            "After=network-online.target\n\n" +
            "[Service]\n" +
            $"ExecStart={binaryPath}\n" +
            "Restart=on-failure\n" +
            wantedBy + "\n";
        File.WriteAllText(Path.Combine("/etc/systemd/system", unit), content);
        Run("systemctl", "daemon-reload");
        if (wantedBy.Length > 0)
        {
            Run("systemctl", "enable", unit);
        }
    }

    public static void Delete(string name)
    {
        ValidateUnit(name);
        Run("systemctl", "stop", name, allowFailure: true);
        Run("systemctl", "disable", name, allowFailure: true);
        var path = Path.Combine("/etc/systemd/system", name.EndsWith(".service", StringComparison.Ordinal) ? name : name + ".service");
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        Run("systemctl", "daemon-reload");
    }

    private static void ValidateUnit(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !name.All(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_' or '@'))
        {
            throw new ArgumentException("Invalid service name.");
        }
    }

    private static void Run(string file, string argument, bool allowFailure = false) =>
        Run(file, new[] { argument }, allowFailure);

    private static void Run(string file, string first, string second, bool allowFailure = false) =>
        Run(file, new[] { first, second }, allowFailure);

    private static void Run(string file, string[] args, bool allowFailure = false)
    {
        var (exitCode, output) = Platform.Exec(file, args, timeoutMs: 60000);
        if (exitCode != 0 && !allowFailure)
        {
            throw new InvalidOperationException(output.Trim().Length > 0 ? output.Trim() : $"{file} exited with {exitCode}");
        }
    }
}
