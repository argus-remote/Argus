using System.Diagnostics;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Administration commands on Linux: the Windows features are mapped onto their
/// native equivalents (users/groups → useradd/usermod/getent, tasks → cron,
/// event log → journalctl, firewall → ufw, disks → lsblk/smartctl…).
/// </summary>
internal static class AdminTools
{
    private sealed class Job
    {
        public int Id { get; init; }
        public Process Process { get; init; } = null!;
        public string Command { get; init; } = "";
        public System.Text.StringBuilder Output { get; } = new();
    }

    private static readonly Dictionary<int, Job> Jobs = new();
    private static int _nextJobId;

    public static object? Dispatch(Message request)
    {
        var payload = request.Payload;
        T As<T>() => request.As<T>() ?? throw new InvalidDataException($"Invalid payload for {request.Command}");

        return request.Command switch
        {
            // ------------------------------------------------ users and groups
            Commands.AdminUsersList => ListUsers(),
            Commands.AdminUserCreate => CreateUser(As<UserCreateRequest>()),
            Commands.AdminUserDelete => DeleteUser(As<UserNameRequest>().Name),
            Commands.AdminUserActive => SetUserActive(As<UserActiveRequest>()),
            Commands.AdminUserPassword => SetUserPassword(As<UserPasswordRequest>()),
            Commands.AdminUserAdmin => SetUserAdmin(As<UserAdminRequest>()),
            Commands.AdminUserRename => RenameUser(As<UserRenameRequest>()),
            Commands.AdminGroupsList => ListGroups(),
            Commands.AdminGroupMember => ChangeGroupMember(As<GroupMemberRequest>()),

            // ------------------------------------------------ tasks / events / shell
            Commands.AdminTasksList => ListTasks(),
            Commands.AdminTaskCreate => CreateTask(As<ScheduledTaskCreateRequest>()),
            Commands.AdminTaskDelete => DeleteTask(As<UserNameRequest>().Name),
            Commands.AdminTaskChange => ChangeTask(As<TaskChangeRequest>()),
            Commands.AdminEventsList => ListEvents(As<EventLogRequest>()),
            Commands.AdminShell => AdminShell(As<AdminShellRequest>()),

            // ------------------------------------------------ drivers / devices
            Commands.AdminDriversList => ListDrivers(),
            Commands.AdminDriverSet => SetDriver(As<DriverStartRequest>()),
            Commands.AdminDevicesList => ListDevices(),

            // ------------------------------------------------ firewall / rdp / printers
            Commands.AdminFirewallState => FirewallState(),
            Commands.AdminFirewallSet => SetFirewall(As<FirewallSetRequest>()),
            Commands.AdminFirewallRules => FirewallRules(),
            Commands.AdminFirewallRuleSet => SetFirewallRule(As<FirewallRuleSetRequest>()),
            Commands.AdminRdpState => new RdpStateDto(IsActive("xrdp")),
            Commands.AdminRdpSet => SetRdp(As<RdpStateDto>()),
            Commands.AdminPrintersList => ListPrinters(),
            Commands.AdminPrinterDefault => SetDefaultPrinter(As<PrinterDefaultRequest>()),
            Commands.AdminPrintQueue => PrintQueue(),
            Commands.AdminPrintCancel => CancelPrintJob(As<PrintJobCancelRequest>()),

            // ------------------------------------------------ disks and volumes
            Commands.AdminDiskSpeed => DiskSpeed(),
            Commands.AdminDisksList => ListDisks(),
            Commands.AdminPartitionsList => ListPartitions(),
            Commands.AdminSmartList => ListSmart(),
            Commands.AdminVolumesList => ListVolumes(),
            Commands.AdminVolumeAssign => AssignMountPoint(As<AssignLetterRequest>()),

            // ------------------------------------------------ system maintenance
            Commands.AdminCleanup => Cleanup(),
            Commands.AdminSessionLogoff => LogoffSession(As<SessionIdRequest>()),
            Commands.AdminLicense => LicenseInfo(),
            Commands.AdminBattery => Battery(),
            Commands.AdminMsiInstall => InstallPackage(As<MsiInstallRequest>()),
            Commands.AdminSoftwareUninstall => UninstallSoftware(As<SoftwareUninstallRequest>()),
            Commands.AdminPageFileList => PageFileList(),
            Commands.AdminRestorePoint => CreateRestorePoint(As<RestorePointRequest>()),
            Commands.AdminStartProcess => StartProcess(As<StartProcessRequest>()),
            Commands.AdminNetworkRenew => RenewNetwork(),
            Commands.AdminUpdatesList => ListUpdates(),
            Commands.AdminUpdatesHistory => UpdatesHistory(),
            Commands.AdminServiceSchedule => ScheduleService(As<ServiceScheduleRequest>()),

            // ------------------------------------------------ background jobs
            Commands.AdminJobRun => RunInJob(As<JobRunRequest>()),
            Commands.AdminJobStart => StartJob(As<JobStartRequest>()),
            Commands.AdminJobList => ListJobs(),
            Commands.AdminJobOutput => JobOutput(As<JobIdRequest>()),
            Commands.AdminJobStop => StopJob(As<JobIdRequest>()),

            // Windows-only administration inside a Linux agent.
            Commands.AdminProductKey => throw NotSupported("product key"),
            Commands.AdminProductKeySet => throw NotSupported("product key"),
            Commands.AdminProductKeyClear => throw NotSupported("product key"),
            Commands.AdminEnvSet => SetEnvironment(As<EnvSetRequest>()),
            Commands.AdminEnvDelete => DeleteEnvironment(As<EnvDeleteRequest>()),
            Commands.AdminPageFileSet => throw NotSupported("page file configuration"),
            Commands.AdminRunAs => RunAs(As<RunAsRequest>()),
            Commands.AdminWslList or Commands.AdminWslShutdown => throw NotSupported("WSL"),
            _ => null
        };
    }

    private static Exception NotSupported(string feature) =>
        new NotSupportedException($"The {feature} feature has no Linux equivalent in this agent.");

    // ---------------------------------------------------------------- helpers

    private static (int ExitCode, string Output) Run(string file, params string[] arguments) =>
        Platform.Exec(file, arguments, timeoutMs: 60000);

    private static void RunChecked(string file, params string[] arguments)
    {
        var (exitCode, output) = Run(file, arguments);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(output.Trim().Length > 0 ? output.Trim() : $"{file} exited with {exitCode}");
        }
    }

    private static string Truncate(string text, int max = 200_000) =>
        text.Length <= max ? text : text[..max] + "\n… (truncated)";

    private static bool IsActive(string unit)
    {
        try
        {
            var (exitCode, output) = Run("systemctl", "is-active", unit);
            return exitCode == 0 && output.Trim() == "active";
        }
        catch
        {
            return false;
        }
    }

    private static string[] AdminGroups(string user)
    {
        try
        {
            var (_, output) = Run("id", "-nG", user);
            return output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    // ---------------------------------------------------------------- users and groups

    private static LocalUserListDto ListUsers()
    {
        var users = new List<LocalUserDto>();
        var (_, output) = Run("getent", "passwd");
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(':');
            if (parts.Length < 7)
            {
                continue;
            }

            var name = parts[0];
            if (int.TryParse(parts[2], out var uid) && uid < 1000 && uid != 0)
            {
                continue; // system accounts
            }

            var groups = AdminGroups(name);
            var enabled = true;
            try
            {
                var shadow = File.ReadLines("/etc/shadow")
                    .FirstOrDefault(candidate => candidate.StartsWith(name + ":", StringComparison.Ordinal));
                if (shadow is not null)
                {
                    var hash = shadow.Split(':')[1];
                    enabled = !hash.StartsWith("!", StringComparison.Ordinal) && hash.Length > 0;
                }
            }
            catch
            {
                // /etc/shadow is root-only: assume enabled.
            }

            users.Add(new LocalUserDto(
                name,
                parts[4],
                enabled,
                groups.Any(group => group is "sudo" or "wheel" or "admin"),
                $"uid {parts[2]} · shell {parts[6]}"));
        }

        return new LocalUserListDto(users.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static object CreateUser(UserCreateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("A user name is required.");
        }

        RunChecked("useradd", "-m", "-s", "/bin/bash", request.Name);
        if (!string.IsNullOrEmpty(request.Password))
        {
            Platform.Exec("chpasswd", Array.Empty<string>(), stdin: $"{request.Name}:{request.Password}\n", timeoutMs: 10000);
        }

        return new { };
    }

    private static object DeleteUser(string name)
    {
        RunChecked("userdel", "-r", name);
        return new { };
    }

    private static object SetUserActive(UserActiveRequest request)
    {
        RunChecked("usermod", request.Active ? "-U" : "-L", request.Name);
        return new { };
    }

    private static object SetUserPassword(UserPasswordRequest request)
    {
        var (exitCode, output) = Platform.Exec("chpasswd", Array.Empty<string>(), stdin: $"{request.Name}:{request.Password}\n", timeoutMs: 10000);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(output.Trim());
        }

        return new { };
    }

    private static object SetUserAdmin(UserAdminRequest request)
    {
        var group = Directory.Exists("/etc/sudoers.d") ? "sudo" : "wheel";
        RunChecked("gpasswd", request.IsAdmin ? "-a" : "-d", request.Name, group);
        return new { };
    }

    private static object RenameUser(UserRenameRequest request)
    {
        RunChecked("usermod", "-l", request.NewName, request.Name);
        Run("groupmod", "-n", request.NewName, request.Name);
        return new { };
    }

    private static LocalGroupListDto ListGroups()
    {
        var groups = new List<LocalGroupDto>();
        var (_, output) = Run("getent", "group");
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(':');
            if (parts.Length < 4 || (int.TryParse(parts[2], out var gid) && gid < 1000 && gid != 0))
            {
                continue;
            }

            groups.Add(new LocalGroupDto(
                parts[0],
                "gid " + parts[2],
                parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries)));
        }

        return new LocalGroupListDto(groups.OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static object ChangeGroupMember(GroupMemberRequest request)
    {
        RunChecked("gpasswd", request.Add ? "-a" : "-d", request.Account, request.Group);
        return new { };
    }

    // ---------------------------------------------------------------- tasks

    private static ScheduledTaskListDto ListTasks()
    {
        var tasks = new List<ScheduledTaskDto>();
        int exitCode = -1;
        var output = "";
        try
        {
            (exitCode, output) = Run("crontab", "-l");
        }
        catch
        {
            // No crontab on this system.
        }

        if (exitCode == 0)
        {
            foreach (var line in output.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                var parts = trimmed.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 6)
                {
                    tasks.Add(new ScheduledTaskDto(
                        $"cron:{parts[5]}",
                        "Ready",
                        Environment.UserName,
                        $"{string.Join(' ', parts[..5])} → {parts[5]}"));
                }
            }
        }

        foreach (var file in Directory.Exists("/etc/cron.d") ? Directory.EnumerateFiles("/etc/cron.d") : Array.Empty<string>())
        {
            tasks.Add(new ScheduledTaskDto($"file:{file}", "Ready", "root", File.ReadAllText(file).Trim()));
        }

        if (Platform.HasTool("systemctl"))
        {
            var (_, timers) = Run("systemctl", "list-timers", "--all", "--no-pager", "--no-legend");
            foreach (var line in timers.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 5)
                {
                    tasks.Add(new ScheduledTaskDto(parts.Last(), "Timer", "system", line.Trim()));
                }
            }
        }

        return new ScheduledTaskListDto(tasks.ToArray());
    }

    private static object CreateTask(ScheduledTaskCreateRequest request)
    {
        var schedule = request.Schedule?.ToLowerInvariant() switch
        {
            "hourly" => "0 * * * *",
            "weekly" => $"{Minute(request.Time)} {Hour(request.Time)} * * 1",
            "monthly" => $"{Minute(request.Time)} {Hour(request.Time)} 1 * *",
            "boot" => "@reboot",
            _ => $"{Minute(request.Time)} {Hour(request.Time)} * * *"
        };
        var marker = $"# argus:{request.Name}";
        var (_, current) = Run("crontab", "-l");
        var content = (current.TrimEnd() + "\n" + $"{schedule} {request.Command} {marker}" + "\n").TrimStart();
        Platform.Exec("crontab", new[] { "-" }, stdin: content, timeoutMs: 10000);
        return new { };
    }

    private static object DeleteTask(string name)
    {
        var (_, current) = Run("crontab", "-l");
        var kept = current.Split('\n')
            .Where(line => !line.Contains(name, StringComparison.Ordinal) && !line.Contains("# argus:" + name, StringComparison.Ordinal))
            .ToArray();
        Platform.Exec("crontab", new[] { "-" }, stdin: string.Join('\n', kept), timeoutMs: 10000);
        return new { };
    }

    private static object ChangeTask(TaskChangeRequest request)
    {
        var (_, current) = Run("crontab", "-l");
        var lines = current.Split('\n').Select(line =>
        {
            if (!line.Contains(request.Name, StringComparison.Ordinal))
            {
                return line;
            }

            var isCommented = line.TrimStart().StartsWith('#');
            if (request.Enabled && isCommented)
            {
                return line.TrimStart().TrimStart('#').TrimStart();
            }

            return request.Enabled ? line : "#" + line;
        });
        Platform.Exec("crontab", new[] { "-" }, stdin: string.Join('\n', lines), timeoutMs: 10000);
        return new { };
    }

    // ---------------------------------------------------------------- events / shell

    private static EventLogDto ListEvents(EventLogRequest request)
    {
        var count = Math.Clamp(request.Count, 1, 2000);
        var entries = new List<EventLogEntryDto>();
        if (Platform.HasTool("journalctl"))
        {
            var args = new List<string> { "-n", count.ToString(), "--no-pager", "-o", "short-iso" };
            if (request.RecentErrors)
            {
                args.Add("-p");
                args.Add("err");
            }

            if (!string.IsNullOrWhiteSpace(request.Log) && request.Log is not ("System" or "Application"))
            {
                args.Add("-u");
                args.Add(request.Log);
            }

            var (_, output) = Run("journalctl", args.ToArray());
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var firstSpace = line.IndexOf(' ');
                var time = firstSpace > 0 ? line[..firstSpace] : "";
                var rest = firstSpace > 0 ? line[(firstSpace + 1)..] : line;
                var secondSpace = rest.IndexOf(' ');
                var host = secondSpace > 0 ? rest[..secondSpace] : "";
                var message = secondSpace > 0 ? rest[(secondSpace + 1)..] : rest;
                var level = message.Contains("error", StringComparison.OrdinalIgnoreCase) ? "Error" : "Information";
                entries.Add(new EventLogEntryDto(time, level, host, message));
            }
        }
        else
        {
            var logFile = File.Exists("/var/log/syslog") ? "/var/log/syslog" : "/var/log/messages";
            if (File.Exists(logFile))
            {
                var lines = File.ReadLines(logFile).TakeLast(count);
                foreach (var line in lines)
                {
                    entries.Add(new EventLogEntryDto("", "Information", "", line));
                }
            }
        }

        return new EventLogDto(request.Log, entries.ToArray());
    }

    private static AdminShellResultDto AdminShell(AdminShellRequest request)
    {
        var (exitCode, output) = Platform.Bash(request.Command, timeoutMs: 120000);
        return new AdminShellResultDto(Truncate(output), exitCode);
    }

    // ---------------------------------------------------------------- drivers / devices

    private static DriverListDto ListDrivers()
    {
        var drivers = new List<DriverDto>();
        if (Platform.HasTool("lsmod"))
        {
            var (_, output) = Run("lsmod");
            foreach (var line in output.Split('\n').Skip(1))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    drivers.Add(new DriverDto(parts[0], parts[0], "Loaded", parts.Length > 3 ? parts[3] : ""));
                }
            }
        }

        return new DriverListDto(drivers.OrderBy(driver => driver.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static object SetDriver(DriverStartRequest request)
    {
        if (request.Enabled)
        {
            RunChecked("modprobe", request.Name);
        }
        else
        {
            RunChecked("modprobe", "-r", request.Name);
        }

        return new { };
    }

    private static PnPDeviceListDto ListDevices()
    {
        var devices = new List<PnPDeviceDto>();
        if (Platform.HasTool("lspci"))
        {
            var (_, output) = Run("lspci", "-mm");
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = ParseQuoted(line);
                if (fields.Count >= 4)
                {
                    devices.Add(new PnPDeviceDto(fields[2], fields[3], "OK", fields[1], fields[0]));
                }
            }
        }

        if (Platform.HasTool("lsusb"))
        {
            var (_, output) = Run("lsusb");
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                devices.Add(new PnPDeviceDto(line, "USB", "OK", "USB", ""));
            }
        }

        return new PnPDeviceListDto(devices.ToArray());
    }

    private static List<string> ParseQuoted(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        foreach (var character in line)
        {
            if (character == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (character == ' ' && !inQuotes)
            {
                if (current.Length > 0)
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(character);
            }
        }

        if (current.Length > 0)
        {
            fields.Add(current.ToString());
        }

        return fields;
    }

    // ---------------------------------------------------------------- firewall / rdp / printers

    private static FirewallStateDto FirewallState()
    {
        var active = false;
        try
        {
            var (_, output) = Run("ufw", "status");
            active = output.Contains("Status: active", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            active = Platform.HasTool("nft") && File.Exists("/etc/nftables.conf");
        }

        return new FirewallStateDto(active, active, active);
    }

    private static object SetFirewall(FirewallSetRequest request)
    {
        var enable = request.Domain || request.Private || request.Public;
        RunChecked("ufw", enable ? "enable" : "disable");
        return new { };
    }

    private static FirewallRuleListDto FirewallRules()
    {
        var rules = new List<FirewallRuleDto>();
        try
        {
            var (_, output) = Run("ufw", "status");
            foreach (var line in output.Split('\n').Skip(3))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal))
                {
                    continue;
                }

                var rule = trimmed;
                var firstClose = rule.IndexOf(']');
                if (rule.StartsWith('[') && firstClose > 0)
                {
                    rule = rule[(firstClose + 1)..].Trim();
                }

                var enabled = !rule.Contains("(DENY)", StringComparison.OrdinalIgnoreCase);
                var action = rule.Contains("DENY", StringComparison.OrdinalIgnoreCase)
                    ? "Deny"
                    : rule.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) ? "Limit" : "Allow";
                rules.Add(new FirewallRuleDto(rule, "In", action, enabled, "", "", ""));
            }
        }
        catch
        {
            // ufw not installed.
        }

        return new FirewallRuleListDto(rules.ToArray());
    }

    private static object SetFirewallRule(FirewallRuleSetRequest request)
    {
        if (request.Enabled)
        {
            RunChecked("ufw", "allow", request.Name);
        }
        else
        {
            Run("ufw", "delete", "allow", request.Name);
        }

        return new { };
    }

    private static object SetRdp(RdpStateDto state)
    {
        RunChecked("systemctl", state.Enabled ? "enable" : "disable", "--now", "xrdp");
        return new { };
    }

    private static PrinterListDto ListPrinters()
    {
        var printers = new List<PrinterDto>();
        var (exitCode, output) = Run("lpstat", "-p", "-d");
        if (exitCode == 0)
        {
            var defaultName = "";
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                if (line.StartsWith("system default destination:", StringComparison.OrdinalIgnoreCase))
                {
                    defaultName = line.Split(':').Last().Trim();
                }
                else if (line.StartsWith("printer ", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    printers.Add(new PrinterDto(parts[1], "", "", ""));
                }
            }

            printers = printers
                .Select(printer => printer.Name == defaultName ? printer with { ShareName = "(default)" } : printer)
                .ToList();
        }

        return new PrinterListDto(printers.ToArray());
    }

    private static object SetDefaultPrinter(PrinterDefaultRequest request)
    {
        RunChecked("lpadmin", "-d", request.Name);
        return new { };
    }

    private static PrintJobListDto PrintQueue()
    {
        var jobs = new List<PrintJobDto>();
        var (exitCode, output) = Run("lpstat", "-o");
        if (exitCode == 0)
        {
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                // "printer-123 user 512 Mon 01 Jan 2026 10:00:00 AM CET"
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var id = parts[0].Contains('-') ? int.TryParse(parts[0].Split('-').Last(), out var parsed) ? parsed : 0 : 0;
                jobs.Add(new PrintJobDto(id, parts[0], parts.Length > 1 ? parts[1] : "", 0, "Pending"));
            }
        }

        return new PrintJobListDto(jobs.ToArray());
    }

    private static object CancelPrintJob(PrintJobCancelRequest request)
    {
        RunChecked("cancel", request.Id.ToString());
        return new { };
    }

    // ---------------------------------------------------------------- disks

    private static DiskSpeedDto DiskSpeed()
    {
        var folder = Path.Combine(Path.GetTempPath(), "argus-disk-test");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "speed.bin");
        var buffer = new byte[1024 * 1024];
        Random.Shared.NextBytes(buffer);
        const int blocks = 64;
        try
        {
            var write = Stopwatch.StartNew();
            using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                for (var i = 0; i < blocks; i++)
                {
                    stream.Write(buffer);
                }

                stream.Flush(true);
            }

            write.Stop();

            var readWatch = Stopwatch.StartNew();
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None, 1 << 20))
            {
                while (stream.Read(buffer, 0, buffer.Length) > 0)
                {
                }
            }

            readWatch.Stop();
            var bytes = (long)blocks * buffer.Length;
            return new DiskSpeedDto(
                Math.Round(bytes / 1024.0 / 1024.0 / Math.Max(0.001, write.Elapsed.TotalSeconds), 1),
                Math.Round(bytes / 1024.0 / 1024.0 / Math.Max(0.001, readWatch.Elapsed.TotalSeconds), 1),
                bytes);
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // Test file cleanup is best effort.
            }
        }
    }

    private static DiskListDto ListDisks()
    {
        var disks = new List<DiskDto>();
        var (exitCode, output) = Run("lsblk", "-dn", "-o", "NAME,MODEL,TYPE,SIZE,TRAN,ROTA");
        if (exitCode == 0)
        {
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4 || parts[2] != "disk")
                {
                    continue;
                }

                var size = ParseSize(parts[3]);
                disks.Add(new DiskDto(
                    string.Join(' ', parts.Skip(1).Take(parts.Length - 1).Where(part => !part.All(char.IsDigit))).Trim(),
                    parts.Length > 4 ? parts[4] : "",
                    parts.Length > 5 && parts[5] == "1" ? "HDD" : "SSD",
                    size,
                    "/dev/" + parts[0],
                    0));
            }
        }

        return new DiskListDto(disks.ToArray());
    }

    private static long ParseSize(string text)
    {
        var units = new Dictionary<char, long> { ['K'] = 1024, ['M'] = 1024 * 1024, ['G'] = 1024L * 1024 * 1024, ['T'] = 1024L * 1024 * 1024 * 1024 };
        if (text.Length > 1 && units.TryGetValue(char.ToUpperInvariant(text[^1]), out var factor)
            && double.TryParse(text[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return (long)(value * factor);
        }

        return long.TryParse(text, out var plain) ? plain : 0;
    }

    private static PartitionListDto ListPartitions()
    {
        var partitions = new List<PartitionDto>();
        var (exitCode, output) = Run("lsblk", "-ln", "-o", "NAME,TYPE,SIZE,FSTYPE");
        if (exitCode == 0)
        {
            var index = 0;
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 || parts[1] is not ("part" or "lvm"))
                {
                    continue;
                }

                partitions.Add(new PartitionDto("/dev/" + parts[0], 0, index++, ParseSize(parts[2]), parts.Length > 3 ? parts[3] : ""));
            }
        }

        return new PartitionListDto(partitions.ToArray());
    }

    private static SmartListDto ListSmart()
    {
        var entries = new List<SmartDto>();
        if (!Platform.HasTool("smartctl"))
        {
            return new SmartListDto(entries.ToArray());
        }

        var (_, scan) = Run("smartctl", "--scan");
        foreach (var line in scan.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var device = line.Split(' ')[0];
            var (_, health) = Run("smartctl", "-H", device);
            var failing = health.Contains("FAILED", StringComparison.OrdinalIgnoreCase)
                          || health.Contains("FAILURE", StringComparison.OrdinalIgnoreCase);
            entries.Add(new SmartDto(device, failing, failing ? 1 : 0));
        }

        return new SmartListDto(entries.ToArray());
    }

    private static VolumeListDto ListVolumes()
    {
        var volumes = new List<VolumeDto>();
        var (exitCode, output) = Run("lsblk", "-ln", "-o", "NAME,MOUNTPOINT");
        if (exitCode == 0)
        {
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[1].StartsWith('/'))
                {
                    volumes.Add(new VolumeDto("/dev/" + parts[0], new[] { parts[1] }));
                }
            }
        }

        return new VolumeListDto(volumes.ToArray());
    }

    private static object AssignMountPoint(AssignLetterRequest request)
    {
        var mountPoint = request.Letter;
        if (!mountPoint.StartsWith('/'))
        {
            throw new ArgumentException("A mount point path (starting with /) is required on Linux.");
        }

        Directory.CreateDirectory(mountPoint);
        RunChecked("mount", request.VolumePath, mountPoint);
        return new { };
    }

    // ---------------------------------------------------------------- system maintenance

    private static CleanupResultDto Cleanup()
    {
        long before = 0;
        long after = 0;
        try
        {
            var journalSize = File.Exists("/var/log/journal") ? DirectorySize("/var/log/journal") : 0;
            before = journalSize;
            if (Platform.HasTool("journalctl"))
            {
                Run("journalctl", "--vacuum-size=200M");
            }

            var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            if (Directory.Exists(cache))
            {
                foreach (var file in Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories).Take(20000))
                {
                    try
                    {
                        if (File.GetLastAccessTimeUtc(file) < DateTime.UtcNow.AddDays(-30))
                        {
                            File.Delete(file);
                        }
                    }
                    catch
                    {
                        // In use.
                    }
                }
            }

            after = File.Exists("/var/log/journal") ? DirectorySize("/var/log/journal") : 0;
        }
        catch
        {
            // Cleanup is best effort.
        }

        return new CleanupResultDto(0, Math.Max(0, before - after));
    }

    private static long DirectorySize(string path)
    {
        try
        {
            return new DirectoryInfo(path)
                .EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true })
                .Sum(file => file.Length);
        }
        catch
        {
            return 0;
        }
    }

    private static object LogoffSession(SessionIdRequest request)
    {
        RunChecked("loginctl", "terminate-session", request.Id.ToString());
        return new { };
    }

    private static LicenseInfoDto LicenseInfo()
    {
        string Read(string key, string fallback)
        {
            try
            {
                return File.ReadLines("/etc/os-release")
                    .FirstOrDefault(line => line.StartsWith(key + "=", StringComparison.Ordinal))?
                    .Split('=', 2)[1].Trim('"') ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        var kernel = Platform.Exec("uname", new[] { "-r" }, timeoutMs: 5000).Output.Trim();
        return new LicenseInfoDto(
            Read("NAME", "Linux"),
            Read("PRETTY_NAME", "Linux"),
            Read("VERSION_ID", ""),
            kernel,
            Read("HOME_URL", ""));
    }

    // ---------------------------------------------------------------- power / battery

    private static BatteryListDto Battery()
    {
        var devices = new List<BatteryInfoDto>();
        bool? acOnline = null;
        const string root = "/sys/class/power_supply";
        if (Directory.Exists(root))
        {
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(directory);
                var type = ReadSys(directory, "type");
                if (type.Equals("Mains", StringComparison.OrdinalIgnoreCase)
                    || type.Equals("USB", StringComparison.OrdinalIgnoreCase))
                {
                    var online = ReadSys(directory, "online");
                    if (online.Length > 0)
                    {
                        acOnline ??= online == "1";
                    }

                    continue;
                }

                var status = ReadSys(directory, "status");
                var capacity = ParseInt(ReadSys(directory, "capacity"));
                if (capacity == 0)
                {
                    var energy = ParseLong(ReadSys(directory, "energy_now"));
                    var full = ParseLong(ReadSys(directory, "energy_full"));
                    if (full > 0)
                    {
                        capacity = (int)(energy * 100 / full);
                    }
                }

                // energy_now is in µWh and power_now in µW: the ratio gives hours left.
                var powerNow = ParseLong(ReadSys(directory, "power_now"));
                var energyNow = ParseLong(ReadSys(directory, "energy_now"));
                var minutes = powerNow > 0 && energyNow > 0
                    ? (int)(energyNow * 60 / powerNow)
                    : ParseInt(ReadSys(directory, "time_to_empty_now")) / 60;
                var voltageMv = ParseLong(ReadSys(directory, "voltage_min_design")) / 1000;
                devices.Add(new BatteryInfoDto(
                    name,
                    Math.Clamp(capacity, 0, 100),
                    status.Length > 0 ? status : "Unknown",
                    minutes,
                    ReadSys(directory, "technology"),
                    (int)voltageMv,
                    name,
                    type.ToLowerInvariant()));
            }
        }

        if (devices.Count == 0)
        {
            devices.Add(new BatteryInfoDto("No battery", 0, "AC power only", 0, "", 0));
        }

        return new BatteryListDto(
            devices.ToArray(),
            acOnline,
            "",
            devices.Where(device => device.Kind == "ups").Select(device => device.Name).ToArray(),
            "CMOS battery state is not exposed by the kernel");
    }

    private static string ReadSys(string directory, string file)
    {
        try
        {
            return File.ReadAllText(Path.Combine(directory, file)).Trim();
        }
        catch
        {
            return "";
        }
    }

    private static int ParseInt(string text) => int.TryParse(text, out var value) ? value : 0;

    private static long ParseLong(string text) => long.TryParse(text, out var value) ? value : 0;

    private static object InstallPackage(MsiInstallRequest request)
    {
        var path = request.Path;
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Package not found: {path}");
        }

        if (path.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
        {
            RunChecked("apt", "install", "-y", path);
        }
        else if (path.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase))
        {
            RunChecked("rpm", "-U", path);
        }
        else
        {
            throw new NotSupportedException("Supported packages on Linux: .deb (apt) and .rpm.");
        }

        return new { };
    }

    private static object UninstallSoftware(SoftwareUninstallRequest request)
    {
        var package = request.Command.Trim();
        if (Platform.HasTool("apt"))
        {
            RunChecked("apt", "remove", "-y", package);
        }
        else if (Platform.HasTool("rpm"))
        {
            RunChecked("rpm", "-e", package);
        }
        else if (Platform.HasTool("pacman"))
        {
            RunChecked("pacman", "-R", "--noconfirm", package);
        }
        else
        {
            throw new NotSupportedException("No supported package manager found.");
        }

        return new { };
    }

    // ---------------------------------------------------------------- environment / run as

    /// <summary>
    /// Persists an environment variable: systemd user environment for the current user
    /// (~/.config/environment.d), /etc/environment for the system scope (root).
    /// </summary>
    private static object SetEnvironment(EnvSetRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || !request.Name.All(c => char.IsLetterOrDigit(c) || c == '_'))
        {
            throw new ArgumentException("Invalid variable name.");
        }

        var value = request.Value ?? "";
        var scope = (request.Scope ?? "user").ToLowerInvariant();
        if (scope is "machine" or "system")
        {
            if (!Platform.IsElevated)
            {
                throw new UnauthorizedAccessException("Changing system environment variables requires root.");
            }

            var path = "/etc/environment";
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            var index = lines.FindIndex(line => line.StartsWith(request.Name + "=", StringComparison.Ordinal));
            if (index >= 0)
            {
                lines[index] = $"{request.Name}={value}";
            }
            else
            {
                lines.Add($"{request.Name}={value}");
            }

            File.WriteAllLines(path, lines);
        }
        else
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "environment.d");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, $"90-argus-{request.Name}.conf"), $"{request.Name}={value}\n");
        }

        // Also applies to processes started by this agent right away.
        Environment.SetEnvironmentVariable(request.Name, value);
        return new { };
    }

    private static object DeleteEnvironment(EnvDeleteRequest request)
    {
        var scope = (request.Scope ?? "user").ToLowerInvariant();
        if (scope is "machine" or "system")
        {
            if (!Platform.IsElevated)
            {
                throw new UnauthorizedAccessException("Changing system environment variables requires root.");
            }

            var path = "/etc/environment";
            if (File.Exists(path))
            {
                File.WriteAllLines(path, File.ReadAllLines(path)
                    .Where(line => !line.StartsWith(request.Name + "=", StringComparison.Ordinal)));
            }
        }
        else
        {
            var file = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config", "environment.d", $"90-argus-{request.Name}.conf");
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        Environment.SetEnvironmentVariable(request.Name, null);
        return new { };
    }

    /// <summary>Starts a process as another user (root only; the password is not needed by runuser).</summary>
    private static ProcessRunDto RunAs(RunAsRequest request)
    {
        if (!Platform.IsElevated)
        {
            throw new UnauthorizedAccessException("Running as another user requires root.");
        }

        var startInfo = new ProcessStartInfo("runuser")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-u");
        startInfo.ArgumentList.Add(request.UserName);
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(request.FileName);
        foreach (var argument in (request.Arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the process.");
        return new ProcessRunDto(process.Id, request.FileName);
    }

    private static PageFileListDto PageFileList()    {
        var entries = new List<PageFileDto>();
        try
        {
            foreach (var line in File.ReadLines("/proc/swaps").Skip(1))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    entries.Add(new PageFileDto(parts[0], long.Parse(parts[2]) / 1024, long.Parse(parts[2]) / 1024));
                }
            }
        }
        catch
        {
            // /proc/swaps unavailable.
        }

        return new PageFileListDto(entries.ToArray());
    }

    private static object CreateRestorePoint(RestorePointRequest request)
    {
        if (Platform.HasTool("timeshift"))
        {
            Run("timeshift", "--create", "--comments", request.Description);
            return new { };
        }

        throw new NotSupportedException("Install timeshift (or a similar snapshot tool) to create restore points.");
    }

    private static object StartProcess(StartProcessRequest request)
    {
        var startInfo = new ProcessStartInfo("/bin/bash")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add($"nohup {Platform.Escape(request.Path)} {request.Arguments} >/dev/null 2>&1 &");
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the process.");
        return new ProcessRunDto(process.Id, request.Path);
    }

    private static object RenewNetwork()
    {
        if (Platform.HasTool("nmcli"))
        {
            var (_, connections) = Run("nmcli", "-t", "-f", "NAME", "connection", "show", "--active");
            var name = connections.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                       ?? throw new InvalidOperationException("No active connection.");
            Run("nmcli", "connection", "up", name);
        }
        else
        {
            Run("dhclient", "-r");
            Run("dhclient");
        }

        return new { };
    }

    private static UpdateListDto ListUpdates()
    {
        var updates = new List<UpdateDto>();
        if (Platform.HasTool("apt"))
        {
            Platform.Exec("apt-get", new[] { "update" }, timeoutMs: 120000);
            var (_, output) = Platform.Exec("apt", new[] { "list", "--upgradable" }, timeoutMs: 60000);
            foreach (var line in output.Split('\n'))
            {
                if (!line.Contains('/') || line.StartsWith("Listing", StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = line.Split(' ');
                updates.Add(new UpdateDto(parts[0], 0, false));
            }
        }
        else if (Platform.HasTool("dnf"))
        {
            var (_, output) = Platform.Exec("dnf", new[] { "check-update" }, timeoutMs: 120000);
            foreach (var line in output.Split('\n'))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 2 && parts[0].Contains('.'))
                {
                    updates.Add(new UpdateDto(parts[0], 0, false));
                }
            }
        }
        else if (Platform.HasTool("pacman"))
        {
            var (_, output) = Platform.Exec("checkupdates", Array.Empty<string>(), timeoutMs: 120000);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ');
                updates.Add(new UpdateDto(parts[0], 0, false));
            }
        }

        return new UpdateListDto(updates.ToArray());
    }

    private static HotFixListDto UpdatesHistory()
    {
        var updates = new List<HotFixDto>();
        try
        {
            if (File.Exists("/var/log/dpkg.log"))
            {
                foreach (var line in File.ReadLines("/var/log/dpkg.log").TakeLast(400))
                {
                    if (line.Contains(" upgrade ", StringComparison.Ordinal))
                    {
                        var parts = line.Split(' ');
                        updates.Add(new HotFixDto(parts.Length > 3 ? parts[3] : "", line, parts[0]));
                    }
                }
            }
        }
        catch
        {
            // History is best effort.
        }

        return new HotFixListDto(updates.ToArray());
    }

    private static object ScheduleService(ServiceScheduleRequest request)
    {
        var marker = "# argus:restart:" + request.Name;
        var time = request.Time.Split(':');
        var hour = time.Length > 0 && int.TryParse(time[0], out var parsedHour) ? parsedHour : 4;
        var minute = time.Length > 1 && int.TryParse(time[1], out var parsedMinute) ? parsedMinute : 0;
        var (_, current) = Run("crontab", "-l");
        var content = (current.TrimEnd() + "\n" + $"{minute} {hour} * * * systemctl restart {request.Name} {marker}" + "\n").TrimStart();
        Platform.Exec("crontab", new[] { "-" }, stdin: content, timeoutMs: 10000);
        return new { };
    }

    // ---------------------------------------------------------------- background jobs

    private static ProcessRunDto RunInJob(JobRunRequest request)
    {
        var startInfo = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in request.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the process.");
        if (request.MemoryLimitMb > 0 && Platform.HasTool("prlimit"))
        {
            Platform.Exec("prlimit", new[] { "--pid", process.Id.ToString(), $"--as={request.MemoryLimitMb}M" }, timeoutMs: 5000);
        }

        return new ProcessRunDto(process.Id, request.FileName);
    }

    private static JobInfoDto StartJob(JobStartRequest request)
    {
        var startInfo = new ProcessStartInfo("/bin/bash")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(request.Command);
        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var id = Interlocked.Increment(ref _nextJobId);
        var job = new Job { Id = id, Process = process, Command = request.Command };
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                lock (job.Output)
                {
                    job.Output.AppendLine(eventArgs.Data);
                }
            }
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                lock (job.Output)
                {
                    job.Output.AppendLine(eventArgs.Data);
                }
            }
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        lock (Jobs)
        {
            Jobs[id] = job;
        }

        return new JobInfoDto(id, process.Id, request.Command, true);
    }

    private static JobListDto ListJobs()
    {
        lock (Jobs)
        {
            return new JobListDto(Jobs.Values
                .Select(job => new JobInfoDto(job.Id, TryGetPid(job), job.Command, !HasExited(job)))
                .ToArray());
        }
    }

    private static JobOutputDto JobOutput(JobIdRequest request)
    {
        lock (Jobs)
        {
            if (!Jobs.TryGetValue(request.Id, out var job))
            {
                throw new InvalidOperationException("Job not found.");
            }

            string output;
            lock (job.Output)
            {
                output = job.Output.ToString();
            }

            return new JobOutputDto(job.Id, Truncate(output), !HasExited(job));
        }
    }

    private static object StopJob(JobIdRequest request)
    {
        lock (Jobs)
        {
            if (Jobs.TryGetValue(request.Id, out var job))
            {
                try
                {
                    job.Process.Kill(true);
                }
                catch
                {
                    // Already exited.
                }
            }
        }

        return new { };
    }

    private static bool HasExited(Job job)
    {
        try
        {
            return job.Process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static int TryGetPid(Job job)
    {
        try
        {
            return job.Process.Id;
        }
        catch
        {
            return 0;
        }
    }

    // ---------------------------------------------------------------- time helpers

    private static int Hour(string time) =>
        time.Contains(':') && int.TryParse(time.Split(':')[0], out var hour) ? Math.Clamp(hour, 0, 23) : 4;

    private static int Minute(string time) =>
        time.Contains(':') && int.TryParse(time.Split(':')[1], out var minute) ? Math.Clamp(minute, 0, 59) : 0;
}
