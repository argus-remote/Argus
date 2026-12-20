using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.DirectoryServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Administration helpers that go beyond the basic tab: local users, scheduled tasks
/// and event log. Destructive actions require the agent to run elevated.
/// </summary>
internal static class AdminTools
{
    private const int AccountDisabledFlag = 0x2;

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    private static void RequireElevated()
    {
        if (!IsElevated)
        {
            throw new UnauthorizedAccessException("The agent is not running elevated: restart it as administrator.");
        }
    }

    /// <summary>
    /// Keeps administrator rights after restarts: when the agent runs elevated it
    /// (re)creates the logon task with highest privileges, so the next logon starts it
    /// as administrator without any UAC prompt. Removed by uninstall-client.vbs.
    /// </summary>
    public static void EnsureElevatedAutostart()
    {
        if (!IsElevated)
        {
            return;
        }

        try
        {
            var launcher = Path.Combine(AppContext.BaseDirectory, "keepalive.vbs");
            var action = File.Exists(launcher)
                ? $"wscript.exe \"{launcher}\""
                : $"\"{Environment.ProcessPath}\"";
            var startInfo = new ProcessStartInfo("schtasks.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            foreach (var argument in new[] { "/create", "/f", "/tn", "Argus Client", "/tr", action, "/rl", "highest", "/sc", "onlogon" })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            process?.WaitForExit(15000);
        }
        catch
        {
            // Persistence is best effort.
        }
    }

    /// <summary>
    /// Restarts the agent elevated through the standard Windows UAC consent ("Run as
    /// administrator"). The elevated instance waits for the single-instance mutex
    /// (--takeover); this instance exits shortly after so the takeover can complete.
    /// Throws a Win32Exception (1223) when the user refuses the prompt.
    /// </summary>
    public static ElevateResultDto RequestElevation()
    {
        if (IsElevated)
        {
            return new ElevateResultDto(true, false, "The agent already runs with administrator rights.");
        }

        var executable = Environment.ProcessPath
                         ?? throw new InvalidOperationException("Cannot determine the executable path.");
        Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "--takeover",
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        });

        // Release the mutex once the elevated instance had time to start.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            Environment.Exit(0);
        });

        return new ElevateResultDto(false, true, "UAC accepted - the elevated agent is taking over and will reconnect. Administrator rights are then kept for the next logons.");
    }

    // ---------------------------------------------------------------- local users

    private static DirectoryEntry OpenMachine() =>
        new("WinNT://" + Environment.MachineName + ",computer");

    private static DirectoryEntry OpenUser(string name) =>
        new("WinNT://" + Environment.MachineName + "/" + name + ",user");

    public static LocalUserListDto ListUsers()
    {
        using var machine = OpenMachine();
        var administrators = GetAdministrators(machine);
        var users = new List<LocalUserDto>();
        foreach (DirectoryEntry child in machine.Children)
        {
            if (child.SchemaClassName != "User")
            {
                child.Dispose();
                continue;
            }

            using (child)
            {
                var flags = Convert.ToInt32(child.Properties["UserFlags"].Value ?? 0);
                users.Add(new LocalUserDto(
                    child.Name,
                    child.Properties["FullName"].Value?.ToString() ?? "",
                    (flags & AccountDisabledFlag) == 0,
                    administrators.Contains(child.Name),
                    child.Properties["Description"].Value?.ToString() ?? ""));
            }
        }

        return new LocalUserListDto(users.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static HashSet<string> GetAdministrators(DirectoryEntry machine)
    {
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DirectoryEntry child in machine.Children)
        {
            if (child.SchemaClassName != "Group" || !child.Name.Equals("Administrators", StringComparison.OrdinalIgnoreCase))
            {
                child.Dispose();
                continue;
            }

            using (child)
            {
                if (child.Invoke("Members", null) is System.Collections.IEnumerable memberList)
                {
                    foreach (var member in memberList)
                    {
                        using var entry = new DirectoryEntry(member);
                        members.Add(entry.Name);
                    }
                }
            }
        }

        return members;
    }

    public static object CreateUser(UserCreateRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Password.Length == 0)
        {
            throw new ArgumentException("A user name and a password are required.");
        }

        using var machine = OpenMachine();
        using var user = machine.Children.Add(request.Name.Trim(), "User");
        user.Invoke("SetPassword", request.Password);
        user.CommitChanges();
        return new { };
    }

    public static object DeleteUser(UserNameRequest request)
    {
        RequireElevated();
        using var machine = OpenMachine();
        using var user = OpenUser(request.Name);
        machine.Children.Remove(user);
        return new { };
    }

    public static object RenameUser(UserRenameRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.NewName))
        {
            throw new ArgumentException("A new name is required.");
        }

        using var user = OpenUser(request.Name);
        user.Rename(request.NewName.Trim());
        user.CommitChanges();
        return new { };
    }

    public static object SetUserActive(UserActiveRequest request)
    {
        RequireElevated();
        using var user = OpenUser(request.Name);
        var flags = Convert.ToInt32(user.Properties["UserFlags"].Value ?? 0);
        user.Properties["UserFlags"].Value = request.Active
            ? flags & ~AccountDisabledFlag
            : flags | AccountDisabledFlag;
        user.CommitChanges();
        return new { };
    }

    public static object SetUserPassword(UserPasswordRequest request)
    {
        RequireElevated();
        using var user = OpenUser(request.Name);
        user.Invoke("SetPassword", request.Password);
        user.CommitChanges();
        return new { };
    }

    public static object SetUserAdmin(UserAdminRequest request)
    {
        RequireElevated();
        using var user = OpenUser(request.Name);
        using var group = new DirectoryEntry("WinNT://" + Environment.MachineName + "/Administrators,group");
        if (request.IsAdmin)
        {
            group.Invoke("Add", user.Path);
        }
        else
        {
            group.Invoke("Remove", user.Path);
        }

        return new { };
    }

    // ---------------------------------------------------------------- scheduled tasks

    public static ScheduledTaskListDto ListTasks()
    {
        // Verbose CSV: HostName, TaskName, Next Run, Status, Logon Mode, …, Task To Run(8), …, Run As User(14).
        var output = Run("schtasks.exe", "/query /fo CSV /v /nh");
        var tasks = new List<ScheduledTaskDto>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var columns = SplitCsv(line.Trim());
            if (columns.Count < 15)
            {
                continue;
            }

            var name = columns[1];
            if (name.Equals("TaskName", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("\\MicrosoftEdge", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var runAs = columns[14].Trim();
            // Tasks registered for the signed-in user are "user" tasks, the rest belong to the machine.
            var scope = runAs.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase) ? "user" : "machine";
            var action = columns[8].Trim();
            if (action.Length > 120)
            {
                action = action[..120] + "…";
            }

            tasks.Add(new ScheduledTaskDto(name, columns[3], runAs, action, scope));
        }

        return new ScheduledTaskListDto(tasks.OrderBy(task => task.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static object DeleteTask(UserNameRequest request)
    {
        RequireElevated();
        Run("schtasks.exe", $"/delete /tn \"{request.Name}\" /f");
        return new { };
    }

    public static object CreateTask(ScheduledTaskCreateRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Command))
        {
            throw new ArgumentException("A task name and a command are required.");
        }

        var schedule = (request.Schedule ?? "").Trim().ToUpperInvariant();
        var arguments = $"/create /tn \"{request.Name.Trim()}\" /tr \"{request.Command.Trim()}\" /f /sc ";
        arguments += schedule switch
        {
            "ONLOGON" => "ONLOGON",
            "ONSTART" => "ONSTART",
            "WEEKLY" => $"WEEKLY /d {WeekDayOr(request.Time)} /st {TimeOf(request.Time)}",
            "DAILY" => $"DAILY /st {NormalizeTime(request.Time)}",
            _ => $"ONCE /st {NormalizeTime(request.Time)}"
        };
        if (request.RunAsSystem)
        {
            arguments += " /ru SYSTEM";
        }

        Run("schtasks.exe", arguments);
        return new { };
    }

    private static string WeekDayOr(string value)
    {
        var first = (value ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "MON";
        return first.Length >= 3 ? first[..3].ToUpperInvariant() : "MON";
    }

    private static string TimeOf(string value)
    {
        var parts = (value ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && TimeOnly.TryParse(parts[1], out var time) ? time.ToString("HH:mm") : "09:00";
    }

    private static string NormalizeTime(string time) =>
        TimeOnly.TryParse(string.IsNullOrWhiteSpace(time) ? "09:00" : time, out var parsed)
            ? parsed.ToString("HH:mm")
            : "09:00";

    // ---------------------------------------------------------------- event log

    public static EventLogDto ListEvents(EventLogRequest request)
    {
        var logName = string.IsNullOrWhiteSpace(request.Log) ? "System" : request.Log.Trim();
        var count = Math.Clamp(request.Count <= 0 ? 100 : request.Count, 1, 500);
        if (logName.Equals("Security", StringComparison.OrdinalIgnoreCase))
        {
            RequireElevated();
        }

        using var log = new EventLog(logName);
        var entries = new List<EventLogEntryDto>();
        var cutoff = DateTime.Now.AddHours(-24);
        for (var index = log.Entries.Count - 1; index >= 0 && entries.Count < count; index--)
        {
            var entry = log.Entries[index];
            if (request.RecentErrors)
            {
                if (entry.TimeGenerated < cutoff)
                {
                    break;
                }

                if (entry.EntryType is not (EventLogEntryType.Error or EventLogEntryType.Warning or EventLogEntryType.FailureAudit))
                {
                    continue;
                }
            }

            entries.Add(new EventLogEntryDto(
                entry.TimeGenerated.ToString("yyyy-MM-dd HH:mm:ss"),
                entry.EntryType.ToString(),
                entry.Source,
                (entry.Message ?? "").Trim()));
        }

        return new EventLogDto(logName, entries.ToArray());
    }

    // ---------------------------------------------------------------- local groups

    /// <summary>Adds or removes a local account from a local group.</summary>
    public static object ChangeGroupMember(GroupMemberRequest request)
    {
        RequireElevated();
        using var group = new DirectoryEntry("WinNT://" + Environment.MachineName + "/" + request.Group + ",group");
        using var account = OpenUser(request.Account);
        if (request.Add)
        {
            group.Invoke("Add", account.Path);
        }
        else
        {
            group.Invoke("Remove", account.Path);
        }

        return new { };
    }

    public static LocalGroupListDto ListGroups()
    {
        using var machine = OpenMachine();
        var groups = new List<LocalGroupDto>();
        foreach (DirectoryEntry child in machine.Children)
        {
            if (child.SchemaClassName != "Group")
            {
                child.Dispose();
                continue;
            }

            using (child)
            {
                var members = new List<string>();
                try
                {
                    if (child.Invoke("Members", null) is System.Collections.IEnumerable memberList)
                    {
                        foreach (var member in memberList)
                        {
                            using var entry = new DirectoryEntry(member);
                            members.Add(entry.Name);
                        }
                    }
                }
                catch
                {
                    // Some groups refuse enumeration without more rights.
                }

                groups.Add(new LocalGroupDto(
                    child.Name,
                    child.Properties["Description"].Value?.ToString() ?? "",
                    members.OrderBy(member => member, StringComparer.OrdinalIgnoreCase).ToArray()));
            }
        }

        return new LocalGroupListDto(groups.OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    // ---------------------------------------------------------------- drivers

    public static DriverListDto ListDrivers()
    {
        using var services = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")
                             ?? throw new InvalidOperationException("Services registry key not found");
        var drivers = new List<DriverDto>();
        foreach (var name in services.GetSubKeyNames())
        {
            using var key = services.OpenSubKey(name);
            if (key is null)
            {
                continue;
            }

            var type = key.GetValue("Type") as int? ?? 0;
            if (type != 1 && type != 2)
            {
                continue; // only kernel and file-system drivers
            }

            drivers.Add(new DriverDto(
                name,
                key.GetValue("DisplayName")?.ToString() ?? name,
                StartMode(key.GetValue("Start") as int? ?? 3),
                key.GetValue("ImagePath")?.ToString() ?? ""));
        }

        return new DriverListDto(drivers.OrderBy(driver => driver.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static string StartMode(int start) => start switch
    {
        0 => "Boot",
        1 => "System",
        2 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        _ => start.ToString()
    };

    // ---------------------------------------------------------------- firewall / RDP

    private static dynamic FirewallPolicy()
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2")
                   ?? throw new InvalidOperationException("Windows Firewall is not available");
        return Activator.CreateInstance(type)!;
    }

    public static FirewallStateDto FirewallState()
    {
        dynamic policy = FirewallPolicy();
        return new FirewallStateDto(policy.FirewallEnabled[1], policy.FirewallEnabled[2], policy.FirewallEnabled[4]);
    }

    public static object SetFirewallState(FirewallSetRequest request)
    {
        RequireElevated();
        dynamic policy = FirewallPolicy();
        policy.FirewallEnabled[1] = request.Domain;
        policy.FirewallEnabled[2] = request.Private;
        policy.FirewallEnabled[4] = request.Public;
        return new { };
    }

    /// <summary>Enables or disables every firewall rule with the given name.</summary>
    public static object SetFirewallRule(FirewallRuleSetRequest request)
    {
        RequireElevated();
        dynamic policy = FirewallPolicy();
        var updated = 0;
        foreach (dynamic rule in (System.Collections.IEnumerable)policy.Rules)
        {
            try
            {
                string name = rule.Name;
                if (string.Equals(name, request.Name, StringComparison.OrdinalIgnoreCase))
                {
                    rule.Enabled = request.Enabled;
                    updated++;
                }
            }
            catch
            {
                // Not every rule is writable.
            }
        }

        if (updated == 0)
        {
            throw new InvalidOperationException($"No firewall rule named '{request.Name}'.");
        }

        return new { };
    }

    /// <summary>Creates a firewall rule (netsh) - works when the agent is elevated.</summary>
    public static object CreateFirewallRule(FirewallRuleCreateRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("A rule name is required.");
        }

        var direction = request.Direction.Trim().Equals("out", StringComparison.OrdinalIgnoreCase) ? "out" : "in";
        var action = request.Action.Trim().Equals("block", StringComparison.OrdinalIgnoreCase) ? "block" : "allow";
        var protocol = request.Protocol.Trim().ToUpperInvariant() switch
        {
            "TCP" => "TCP",
            "UDP" => "UDP",
            "ICMPV4" => "icmpv4",
            "ICMPV6" => "icmpv6",
            _ => "any"
        };
        var arguments = $"advfirewall firewall add rule name=\"{request.Name.Trim().Replace("\"", "")}\" dir={direction} action={action} protocol={protocol}";
        if (protocol is "TCP" or "UDP" && request.LocalPorts.Trim().Length > 0)
        {
            arguments += $" localport={request.LocalPorts.Trim()}";
        }

        if (request.Program.Trim().Length > 0)
        {
            arguments += $" program=\"{request.Program.Trim()}\"";
        }

        Run("netsh.exe", arguments);
        return new { };
    }

    public static PrintJobListDto ListPrintJobs()
    {
        var jobs = new List<PrintJobDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT JobId, Document, Owner, TotalPages, JobStatus FROM Win32_PrintJob");
        foreach (System.Management.ManagementObject job in searcher.Get())
        {
            using (job)
            {
                jobs.Add(new PrintJobDto(
                    Convert.ToInt32(job["JobId"] ?? 0),
                    job["Document"]?.ToString() ?? "",
                    job["Owner"]?.ToString() ?? "",
                    Convert.ToInt32(job["TotalPages"] ?? 0),
                    job["JobStatus"]?.ToString() ?? ""));
            }
        }

        return new PrintJobListDto(jobs.ToArray());
    }

    public static object CancelPrintJob(PrintJobCancelRequest request)
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            $"SELECT * FROM Win32_PrintJob WHERE JobId = {request.Id}");
        foreach (System.Management.ManagementObject job in searcher.Get())
        {
            using (job)
            {
                job.Delete();
                return new { };
            }
        }

        throw new InvalidOperationException($"Print job {request.Id} not found.");
    }

    /// <summary>Quick disk throughput test: writes then reads a 64 MB temp file.</summary>
    public static DiskSpeedDto DiskSpeed()
    {
        const int size = 64 * 1024 * 1024;
        var path = Path.Combine(Path.GetTempPath(), $"argus-speed-{Guid.NewGuid():N}.bin");
        try
        {
            var buffer = new byte[1024 * 1024];
            Random.Shared.NextBytes(buffer);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length))
            {
                for (var i = 0; i < size / buffer.Length; i++)
                {
                    stream.Write(buffer, 0, buffer.Length);
                }
            }

            watch.Stop();
            var write = size / 1024.0 / 1024.0 / Math.Max(0.001, watch.Elapsed.TotalSeconds);

            watch.Restart();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, buffer.Length))
            {
                while (stream.Read(buffer, 0, buffer.Length) > 0)
                {
                }
            }

            watch.Stop();
            var read = size / 1024.0 / 1024.0 / Math.Max(0.001, watch.Elapsed.TotalSeconds);
            return new DiskSpeedDto(Math.Round(write, 1), Math.Round(read, 1), size);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }
    }

    public static object SetDefaultPrinter(PrinterDefaultRequest request)    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT * FROM Win32_Printer WHERE Name = '" + request.Name.Replace("\\", "\\\\").Replace("'", "\\'") + "'");
        foreach (System.Management.ManagementObject printer in searcher.Get())
        {
            using (printer)
            {
                printer.InvokeMethod("SetDefaultPrinter", null, null);
                return new { };
            }
        }

        throw new InvalidOperationException($"Printer not found: {request.Name}");
    }

    public static FirewallRuleListDto FirewallRules()    {
        dynamic policy = FirewallPolicy();
        var rules = new List<FirewallRuleDto>();
        foreach (dynamic rule in (System.Collections.IEnumerable)policy.Rules)
        {
            try
            {
                string name = rule.Name;
                string application = rule.ApplicationName;
                string ports = rule.LocalPorts;
                rules.Add(new FirewallRuleDto(
                    name ?? "",
                    rule.Direction == 1 ? "In" : "Out",
                    rule.Action == 1 ? "Allow" : "Block",
                    rule.Enabled,
                    application ?? "",
                    ports ?? "",
                    rule.Protocol.ToString()));
            }
            catch
            {
                // A rule that cannot be read is skipped.
            }

            if (rules.Count >= 2000)
            {
                break;
            }
        }

        return new FirewallRuleListDto(rules.ToArray());
    }

    private const string RdpKeyPath = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
    private const string RdpValueName = "fDenyTSConnections";

    public static RdpStateDto RdpState()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(RdpKeyPath);
        var denied = Convert.ToInt32(key?.GetValue(RdpValueName) ?? 1);
        return new RdpStateDto(denied == 0);
    }

    public static object SetRdpState(RdpStateDto request)
    {
        RequireElevated();
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(RdpKeyPath, true)
                         ?? throw new InvalidOperationException("RDP registry key not found"))
        {
            key.SetValue(RdpValueName, request.Enabled ? 0 : 1, Microsoft.Win32.RegistryValueKind.DWord);
        }

        // Enable/disable the built-in RDP firewall rules (port 3389, TCP, inbound).
        try
        {
            dynamic policy = FirewallPolicy();
            foreach (dynamic rule in (System.Collections.IEnumerable)policy.Rules)
            {
                try
                {
                    string ports = rule.LocalPorts;
                    if (rule.Direction == 1 && (ports == "3389" || ports == "*"))
                    {
                        string name = rule.Name ?? "";
                        if (ports == "3389" || name.IndexOf("remote desktop", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("bureau", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            rule.Enabled = request.Enabled;
                        }
                    }
                }
                catch
                {
                    // Rule not writable.
                }
            }
        }
        catch
        {
            // Firewall unavailable: the registry change is still applied.
        }

        return new { };
    }

    // ---------------------------------------------------------------- printers

    public static PrinterListDto ListPrinters()
    {
        var statuses = new Dictionary<string, (string Status, bool Offline, int Jobs)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT Name, PrinterStatus, WorkOffline, Jobs FROM Win32_Printer");
            foreach (System.Management.ManagementObject printer in searcher.Get())
            {
                using (printer)
                {
                    var name = printer["Name"]?.ToString() ?? "";
                    statuses[name] = (
                        Convert.ToInt32(printer["PrinterStatus"] ?? 0) switch
                        {
                            1 => "other", 2 => "unknown", 3 => "idle", 4 => "printing", 5 => "warming up",
                            6 => "stopped printing", 7 => "offline", _ => "unknown"
                        },
                        Convert.ToBoolean(printer["WorkOffline"] ?? false),
                        Convert.ToInt32(printer["Jobs"] ?? 0));
                }
            }
        }
        catch
        {
            // Spooler unavailable: list the registry entries without live status.
        }

        var printers = new List<PrinterDto>();
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Print\Printers"))
        {
            if (key is not null)
            {
                foreach (var name in key.GetSubKeyNames())
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub is null)
                    {
                        continue;
                    }

                    statuses.TryGetValue(name, out var status);
                    printers.Add(new PrinterDto(
                        name,
                        sub.GetValue("DriverName")?.ToString() ?? "",
                        sub.GetValue("Port")?.ToString() ?? "",
                        sub.GetValue("Share Name")?.ToString() ?? "",
                        status.Status ?? "",
                        status.Offline,
                        status.Jobs));
                }
            }
        }

        return new PrinterListDto(printers.OrderBy(printer => printer.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    // ---------------------------------------------------------------- run as

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessWithLogonW(
        string userName,
        string? domain,
        string password,
        uint logonFlags,
        string? applicationName,
        string commandLine,
        uint creationFlags,
        IntPtr environment,
        string? currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Starts a program with another user's credentials (no UAC prompt).</summary>
    public static ProcessRunDto RunAs(RunAsRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FileName) || string.IsNullOrWhiteSpace(request.UserName))
        {
            throw new ArgumentException("A program and a user name are required.");
        }

        var startupInfo = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
        var commandLine = string.IsNullOrWhiteSpace(request.Arguments)
            ? $"\"{request.FileName}\""
            : $"\"{request.FileName}\" {request.Arguments}";
        var started = CreateProcessWithLogonW(
            request.UserName,
            string.IsNullOrWhiteSpace(request.Domain) ? null : request.Domain,
            request.Password,
            1, // LOGON_WITH_PROFILE
            request.FileName,
            commandLine,
            0x00000400, // CREATE_UNICODE_ENVIRONMENT
            IntPtr.Zero,
            Path.GetDirectoryName(request.FileName),
            ref startupInfo,
            out var processInformation);
        if (!started)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            return new ProcessRunDto(processInformation.dwProcessId, request.FileName);
        }
        finally
        {
            CloseHandle(processInformation.hProcess);
            CloseHandle(processInformation.hThread);
        }
    }

    // ---------------------------------------------------------------- WSL

    public static AdminShellResultDto WslList() => RunCapture("wsl.exe", "--list --verbose");

    public static AdminShellResultDto WslShutdown() => RunCapture("wsl.exe", "--shutdown");

    /// <summary>Runs a console tool and returns its output; wsl.exe emits UTF-16, most tools UTF-8.</summary>
    private static AdminShellResultDto RunCapture(string fileName, string arguments)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {fileName}");
        using var outputBuffer = new MemoryStream();
        using var errorBuffer = new MemoryStream();
        var outputCopy = process.StandardOutput.BaseStream.CopyToAsync(outputBuffer);
        var errorCopy = process.StandardError.BaseStream.CopyToAsync(errorBuffer);
        process.WaitForExit(60000);
        Task.WaitAll(outputCopy, errorCopy);
        var text = (DecodeConsole(outputBuffer.ToArray()) + DecodeConsole(errorBuffer.ToArray())).Trim();
        return new AdminShellResultDto(text, process.ExitCode);
    }

    private static string DecodeConsole(byte[] bytes)
    {
        if (bytes.Length >= 2)
        {
            var zeroBytes = 0;
            for (var i = 1; i < bytes.Length; i += 2)
            {
                if (bytes[i] == 0)
                {
                    zeroBytes++;
                }
            }

            if (zeroBytes > bytes.Length / 6)
            {
                return System.Text.Encoding.Unicode.GetString(bytes);
            }
        }

        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    // ---------------------------------------------------------------- updates / scheduling

    public static UpdateListDto ListUpdates()
    {
        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session")
                          ?? throw new InvalidOperationException("Windows Update is not available");
        dynamic session = Activator.CreateInstance(sessionType)!;
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0");
        var updates = new List<UpdateDto>();
        foreach (dynamic update in (System.Collections.IEnumerable)result.Updates)
        {
            string title = update.Title;
            long size = 0;
            bool downloaded = false;
            try
            {
                size = (long)update.MaxDownloadSize;
            }
            catch
            {
                // Optional property.
            }

            try
            {
                downloaded = update.IsDownloaded;
            }
            catch
            {
                // Optional property.
            }

            updates.Add(new UpdateDto(title ?? "", size, downloaded));
        }

        return new UpdateListDto(updates.ToArray());
    }

    /// <summary>Schedules a one-shot task that restarts the service at the given time.</summary>
    public static object ScheduleServiceRestart(ServiceScheduleRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("A service name is required.");
        }

        var time = TimeOnly.TryParse(string.IsNullOrWhiteSpace(request.Time) ? "03:00" : request.Time, out var parsed)
            ? parsed.ToString("HH:mm")
            : throw new ArgumentException("Invalid time (expected HH:mm).");
        var taskName = $"Argus-Restart-{request.Name}";
        Run("schtasks.exe", $"/create /tn \"{taskName}\" /tr \"cmd /c net stop {request.Name} & net start {request.Name}\" /sc ONCE /st {time} /f");
        return new { };
    }

    // ---------------------------------------------------------------- job objects

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitProcessMemory = 0x100;
    private const uint JobObjectLimitJobMemory = 0x200;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    private static readonly List<IntPtr> JobHandles = new();

    /// <summary>Limits the agent process itself through a job object (0 = no limit).</summary>
    public static void LimitSelf(int memoryLimitMb)
    {
        if (memoryLimitMb <= 0)
        {
            return;
        }

        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return;
        }

        var limit = new JobObjectExtendedLimitInformation();
        limit.BasicLimitInformation.LimitFlags = JobObjectLimitProcessMemory;
        limit.ProcessMemoryLimit = (UIntPtr)((long)memoryLimitMb * 1024 * 1024);
        var length = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(limit, buffer, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, buffer, (uint)length))
            {
                return;
            }

            using var self = Process.GetCurrentProcess();
            AssignProcessToJobObject(job, self.Handle);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Starts a program inside a job object with a memory limit.</summary>
    public static ProcessRunDto RunInJob(JobRunRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            throw new ArgumentException("A program is required.");
        }

        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            if (request.MemoryLimitMb > 0)
            {
                var limit = new JobObjectExtendedLimitInformation();
                limit.BasicLimitInformation.LimitFlags = JobObjectLimitProcessMemory | JobObjectLimitJobMemory;
                limit.ProcessMemoryLimit = (UIntPtr)(request.MemoryLimitMb * 1024L * 1024L);
                limit.JobMemoryLimit = (UIntPtr)(request.MemoryLimitMb * 1024L * 1024L);
                var length = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
                var buffer = Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.StructureToPtr(limit, buffer, false);
                    if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, buffer, (uint)length))
                    {
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            using var process = Process.Start(new ProcessStartInfo(request.FileName, request.Arguments ?? "")
            {
                UseShellExecute = false
            }) ?? throw new InvalidOperationException("Could not start the process");
            if (!AssignProcessToJobObject(job, process.Handle))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            // The job handle must stay open for the limits to live as long as the agent.
            lock (JobHandles)
            {
                JobHandles.Add(job);
            }

            return new ProcessRunDto(process.Id, request.FileName);
        }
        catch
        {
            CloseHandle(job);
            throw;
        }
    }

    // ---------------------------------------------------------------- background jobs

    private sealed class BackgroundJob
    {
        public required int Id { get; init; }
        public required string Command { get; init; }
        public required string OutputPath { get; init; }
        public required Process Process { get; init; }
        public required object WriteLock { get; init; }
    }

    private static readonly Dictionary<int, BackgroundJob> BackgroundJobs = new();
    private static int NextJobId;

    public static JobInfoDto StartBackgroundJob(JobStartRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            throw new ArgumentException("A command is required.");
        }

        var id = Interlocked.Increment(ref NextJobId);
        var outputPath = Path.Combine(Path.GetTempPath(), $"argus-job-{id}.log");
        var startInfo = string.Equals(request.ShellType, "powershell", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("powershell.exe") { Arguments = "-NoProfile -Command " + request.Command }
            : new ProcessStartInfo("cmd.exe") { Arguments = "/c " + request.Command };
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the process");
        var job = new BackgroundJob
        {
            Id = id,
            Command = request.Command,
            OutputPath = outputPath,
            Process = process,
            WriteLock = new object()
        };

        void Append(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (job.WriteLock)
            {
                try
                {
                    File.AppendAllText(outputPath, line + Environment.NewLine);
                }
                catch
                {
                    // Output capture is best effort.
                }
            }
        }

        process.OutputDataReceived += (_, eventArgs) => Append(eventArgs.Data);
        process.ErrorDataReceived += (_, eventArgs) => Append(eventArgs.Data);
        process.EnableRaisingEvents = true;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (BackgroundJobs)
        {
            BackgroundJobs[id] = job;
        }

        return new JobInfoDto(id, process.Id, request.Command, true);
    }

    public static JobListDto ListBackgroundJobs()
    {
        lock (BackgroundJobs)
        {
            return new JobListDto(BackgroundJobs.Values
                .Select(job => new JobInfoDto(job.Id, job.Process.Id, job.Command, !HasExited(job.Process)))
                .OrderBy(job => job.Id)
                .ToArray());
        }
    }

    public static JobOutputDto ReadJobOutput(JobIdRequest request)
    {
        BackgroundJob? job;
        lock (BackgroundJobs)
        {
            BackgroundJobs.TryGetValue(request.Id, out job);
        }

        if (job is null)
        {
            throw new ArgumentException($"Unknown job {request.Id}");
        }

        string output;
        lock (job.WriteLock)
        {
            output = File.Exists(job.OutputPath) ? File.ReadAllText(job.OutputPath) : "";
        }

        return new JobOutputDto(job.Id, output, !HasExited(job.Process));
    }

    public static object StopBackgroundJob(JobIdRequest request)
    {
        BackgroundJob? job;
        lock (BackgroundJobs)
        {
            BackgroundJobs.TryGetValue(request.Id, out job);
        }

        if (job is null)
        {
            throw new ArgumentException($"Unknown job {request.Id}");
        }

        try
        {
            if (!HasExited(job.Process))
            {
                job.Process.Kill(true);
            }
        }
        catch
        {
            // Already gone.
        }

        return new { };
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    // ---------------------------------------------------------------- disks

    public static DiskListDto ListDisks()
    {
        var disks = new List<DiskDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Model, InterfaceType, MediaType, Size, Status, Partitions FROM Win32_DiskDrive");
        foreach (System.Management.ManagementObject disk in searcher.Get())
        {
            using (disk)
            {
                disks.Add(new DiskDto(
                    disk["Model"]?.ToString() ?? "",
                    disk["InterfaceType"]?.ToString() ?? "",
                    disk["MediaType"]?.ToString() ?? "",
                    Convert.ToInt64(disk["Size"] ?? 0L),
                    disk["Status"]?.ToString() ?? "",
                    Convert.ToInt32(disk["Partitions"] ?? 0)));
            }
        }

        return new DiskListDto(disks.ToArray());
    }

    // ---------------------------------------------------------------- devices

    public static PnPDeviceListDto ListDevices()
    {
        var devices = new List<PnPDeviceDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Name, Manufacturer, Status, PNPClass, DeviceID FROM Win32_PnPEntity");
        foreach (System.Management.ManagementObject device in searcher.Get())
        {
            using (device)
            {
                devices.Add(new PnPDeviceDto(
                    device["Name"]?.ToString() ?? "",
                    device["Manufacturer"]?.ToString() ?? "",
                    device["Status"]?.ToString() ?? "",
                    device["PNPClass"]?.ToString() ?? "",
                    device["DeviceID"]?.ToString() ?? ""));
            }
        }

        return new PnPDeviceListDto(devices.OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>Enables (demand start) or disables a driver through its service Start value.</summary>
    public static object SetDriverStart(DriverStartRequest request)
    {
        RequireElevated();
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + request.Name, true)
                        ?? throw new InvalidOperationException($"Driver key not found: {request.Name}");
        key.SetValue("Start", request.Enabled ? 3 : 4, Microsoft.Win32.RegistryValueKind.DWord);
        return new { };
    }

    /// <summary>Runs a software uninstall command on the target (the uninstaller UI shows there).</summary>
    public static object UninstallSoftware(SoftwareUninstallRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            throw new ArgumentException("No uninstall command.");
        }

        Process.Start(new ProcessStartInfo("cmd.exe", "/c " + request.Command)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        return new { };
    }

    // ---------------------------------------------------------------- cleanup

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    /// <summary>Deletes the temp folders' files and empties the recycle bin.</summary>
    public static CleanupResultDto Cleanup()
    {
        long files = 0;
        long bytes = 0;
        foreach (var directory in new[]
                 {
                     Path.GetTempPath(),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
                 })
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    try
                    {
                        var size = new FileInfo(file).Length;
                        File.Delete(file);
                        files++;
                        bytes += size;
                    }
                    catch
                    {
                        // File in use: skip.
                    }
                }
            }
            catch
            {
                // Folder not accessible.
            }
        }

        try
        {
            SHEmptyRecycleBin(IntPtr.Zero, null, 7); // no confirmation, no progress, no sound
        }
        catch
        {
            // Recycle bin not available.
        }

        return new CleanupResultDto(files, bytes);
    }

    // ---------------------------------------------------------------- environment

    /// <summary>Writes a persistent environment variable (Machine or User scope).</summary>
    public static object SetEnvironment(EnvSetRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("A variable name is required.");
        }

        using var key = string.Equals(request.Scope, "Machine", StringComparison.OrdinalIgnoreCase)
            ? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", true)
            : Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Environment", true)
              ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Environment");
        if (key is null)
        {
            throw new InvalidOperationException("Environment key not found.");
        }

        key.SetValue(request.Name.Trim(), request.Value ?? "", Microsoft.Win32.RegistryValueKind.String);
        return new { };
    }

    /// <summary>Deletes a persistent environment variable (Machine or User scope).</summary>
    public static object DeleteEnvironment(EnvDeleteRequest request)
    {
        RequireElevated();
        using var key = string.Equals(request.Scope, "Machine", StringComparison.OrdinalIgnoreCase)
            ? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", true)
            : Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Environment", true);
        key?.DeleteValue(request.Name.Trim(), false);
        return new { };
    }

    /// <summary>
    /// Decodes the Windows product key from the registry. The result is checked against
    /// the partial key reported by licensing WMI and refused if it does not match.
    /// </summary>
    public static ProductKeyDto ProductKey()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")
                        ?? throw new InvalidOperationException("Windows version key not found");
        if (key.GetValue("DigitalProductId") is not byte[] digitalProductId)
        {
            throw new InvalidOperationException("No DigitalProductId in the registry.");
        }

        var data = (byte[])digitalProductId.Clone();
        const string alphabet = "BCDFGHJKMPQRTVWXY2346789";
        var last = 0;
        var chars = new char[25];
        for (var i = 24; i >= 0; i--)
        {
            var current = 0;
            for (var j = 14; j >= 0; j--)
            {
                current = (current << 8) + data[j + 52];
                data[j + 52] = (byte)(current / 24);
                current %= 24;
            }

            chars[i] = alphabet[current];
            last = current;
        }

        var decoded = new string(chars);
        var partial = LicenseInfo().PartialKey;
        if (partial.Length > 0 && !decoded.EndsWith(partial, StringComparison.OrdinalIgnoreCase))
        {
            // Windows 8+ keys carry the first group at the end: rotate it.
            var rotated = decoded[last] + decoded.Remove(last, 1);
            if (partial.Length > 0 && !rotated.EndsWith(partial, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The product key could not be decoded reliably.");
            }

            decoded = rotated;
        }

        var formatted = string.Join("-", Enumerable.Range(0, 5).Select(i => decoded.Substring(i * 5, 5)));
        return new ProductKeyDto(formatted);
    }

    public static AdminShellResultDto ProductKeySet(ProductKeyRequest request)
    {
        var raw = new string((request.Key ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (raw.Length != 25)
        {
            throw new InvalidOperationException("A product key has exactly 25 characters (5 groups of 5).");
        }

        var key = string.Join("-", Enumerable.Range(0, 5).Select(index => raw.Substring(index * 5, 5)));
        return RunShell("cscript.exe", $"//nologo \"{Path.Combine(Environment.SystemDirectory, "slmgr.vbs")}\" /ipk {key}");
    }

    public static AdminShellResultDto ProductKeyClear()
    {
        return RunShell("cscript.exe", $"//nologo \"{Path.Combine(Environment.SystemDirectory, "slmgr.vbs")}\" /upk");
    }

    // ---------------------------------------------------------------- sessions / license / msi

    public static object LogoffSession(SessionIdRequest request)
    {
        Run("logoff.exe", request.Id.ToString());
        return new { };
    }

    /// <summary>Disconnects a session (the user can reconnect later, unlike a logoff).</summary>
    public static object DisconnectSession(SessionIdRequest request)
    {
        Run("tsdiscon.exe", request.Id.ToString());
        return new { };
    }

    public static LicenseInfoDto LicenseInfo()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")
                        ?? throw new InvalidOperationException("Windows version key not found");
        var status = 0;
        var partialKey = "";
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\cimv2",
                "SELECT LicenseStatus, PartialProductKey FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL");
            foreach (System.Management.ManagementObject product in searcher.Get())
            {
                using (product)
                {
                    status = Convert.ToInt32(product["LicenseStatus"] ?? 0);
                    partialKey = product["PartialProductKey"]?.ToString() ?? "";
                    break;
                }
            }
        }
        catch
        {
            // Licensing WMI is best effort.
        }

        return new LicenseInfoDto(
            key.GetValue("ProductName")?.ToString() ?? "",
            key.GetValue("EditionID")?.ToString() ?? "",
            key.GetValue("DisplayVersion")?.ToString() ?? "",
            key.GetValue("CurrentBuildNumber")?.ToString() ?? "",
            key.GetValue("RegisteredOwner")?.ToString() ?? "",
            status,
            partialKey,
            RebootPending());
    }

    /// <summary>True when Windows has pending updates that need a restart.</summary>
    private static bool RebootPending()
    {
        try
        {
            using var cbs = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (cbs is not null)
            {
                return true;
            }

            using var wu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (wu is not null)
            {
                return true;
            }

            using var sm = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            return sm?.GetValue("PendingFileRenameOperations") is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Runs an MSI package that is already on the target, silently.</summary>
    public static object InstallMsi(MsiInstallRequest request)
    {
        var file = new FileInfo(request.Path);
        if (!file.Exists || !file.Extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException($"MSI not found: {request.Path}");
        }

        Process.Start(new ProcessStartInfo("msiexec.exe", $"/i \"{file.FullName}\" /qn /norestart")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        return new { };
    }

    // ---------------------------------------------------------------- pagefile / restore point

    public static PageFileListDto ListPageFiles()
    {
        var entries = new List<PageFileDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Name, InitialSize, MaximumSize FROM Win32_PageFileSetting");
        foreach (System.Management.ManagementObject setting in searcher.Get())
        {
            using (setting)
            {
                entries.Add(new PageFileDto(
                    setting["Name"]?.ToString() ?? "",
                    Convert.ToInt64(setting["InitialSize"] ?? 0L),
                    Convert.ToInt64(setting["MaximumSize"] ?? 0L)));
            }
        }

        return new PageFileListDto(entries.ToArray());
    }

    public static object SetPageFile(PageFileSetRequest request)
    {
        RequireElevated();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT * FROM Win32_PageFileSetting WHERE Name = '" + request.Path.Replace("\\", "\\\\") + "'");
        var updated = false;
        foreach (System.Management.ManagementObject setting in searcher.Get())
        {
            using (setting)
            {
                setting["InitialSize"] = (uint)Math.Max(16, request.InitialMb);
                setting["MaximumSize"] = (uint)Math.Max(request.InitialMb, request.MaxMb);
                setting.Put();
                updated = true;
            }
        }

        if (!updated)
        {
            throw new InvalidOperationException($"No pagefile setting for {request.Path} (create it in the system settings first).");
        }

        return new { };
    }

    /// <summary>Creates a Windows restore point (needs elevation and System Restore enabled).</summary>
    public static object CreateRestorePoint(RestorePointRequest request)
    {
        RequireElevated();
        var scope = new System.Management.ManagementScope(@"\\\\.\\root\\default");
        using var restoreClass = new System.Management.ManagementClass(scope, new System.Management.ManagementPath("SystemRestore"), null);
        using var parameters = restoreClass.GetMethodParameters("CreateRestorePoint");
        parameters["Description"] = string.IsNullOrWhiteSpace(request.Description) ? "Argus" : request.Description;
        parameters["RestorePointType"] = 0;   // APPLICATION_INSTALL
        parameters["EventType"] = 100;        // BEGIN_SYSTEM_CHANGE
        using var result = restoreClass.InvokeMethod("CreateRestorePoint", parameters, null);
        var code = Convert.ToInt32(result?["ReturnValue"] ?? -1);
        return new AdminShellResultDto(
            code == 0 ? "Restore point created." : $"Restore point failed (code {code}). Enable System Restore if it is off.",
            code);
    }

    // ---------------------------------------------------------------- network / tasks / updates

    /// <summary>
    /// Starts one PowerShell command through a UAC prompt on the target's interactive
    /// desktop. Works even when the agent itself is not elevated (the user must accept).
    /// </summary>
    public static ProcessRunDto StartElevated(AdminShellRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            throw new ArgumentException("A command is required.");
        }

        var startInfo = new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command " + request.Command)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the elevated process");
            return new ProcessRunDto(process.Id, "powershell.exe");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new UnauthorizedAccessException("Elevation was refused on the target (or no user could accept the UAC prompt).");
        }
    }


    public static AdminShellResultDto RenewNetwork()    {
        var renew = RunCapture("ipconfig.exe", "/renew");
        var flush = RunCapture("ipconfig.exe", "/flushdns");
        return new AdminShellResultDto((renew.Output + Environment.NewLine + flush.Output).Trim(), renew.ExitCode);
    }

    public static object ChangeTask(TaskChangeRequest request)
    {
        RequireElevated();
        Run("schtasks.exe", $"/change /tn \"{request.Name}\" {(request.Enabled ? "/enable" : "/disable")}");
        return new { };
    }

    public static HotFixListDto UpdatesHistory()
    {
        var updates = new List<HotFixDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT HotFixID, Description, InstalledOn FROM Win32_QuickFixEngineering");
        foreach (System.Management.ManagementObject update in searcher.Get())
        {
            using (update)
            {
                updates.Add(new HotFixDto(
                    update["HotFixID"]?.ToString() ?? "",
                    update["Description"]?.ToString() ?? "",
                    update["InstalledOn"]?.ToString() ?? ""));
            }
        }

        return new HotFixListDto(updates.OrderByDescending(update => update.Id, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    // ---------------------------------------------------------------- start process

    /// <summary>Runs a program as SYSTEM through a temporary service (like PsExec -s). Requires elevation.</summary>
    public static object RunAsSystem(StartProcessRequest request)
    {
        RequireElevated();
        if (string.IsNullOrWhiteSpace(request.Path) || !File.Exists(request.Path))
        {
            throw new FileNotFoundException($"Program not found: {request.Path}");
        }

        var serviceName = "ArgusExec" + Guid.NewGuid().ToString("N")[..8];
        var commandLine = $"cmd.exe /c start \"\" \"{request.Path}\" {request.Arguments}";
        try
        {
            Run("sc.exe", $"create {serviceName} binPath= \"{commandLine}\" type= own start= demand");
            Run("sc.exe", $"start {serviceName}");
        }
        finally
        {
            try
            {
                Run("sc.exe", $"delete {serviceName}");
            }
            catch
            {
                // The service may already be gone.
            }
        }

        return new { };
    }

    public static ProcessRunDto StartProcess(StartProcessRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Path))
        {
            throw new ArgumentException("A program path is required.");
        }

        var startInfo = new ProcessStartInfo(request.Path, request.Arguments ?? "")
        {
            UseShellExecute = false
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the process");
        return new ProcessRunDto(process.Id, request.Path);
    }

    // ---------------------------------------------------------------- partitions

    public static PartitionListDto ListPartitions()
    {
        var partitions = new List<PartitionDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT DeviceID, DiskIndex, Index, Size, Type FROM Win32_DiskPartition");
        foreach (System.Management.ManagementObject partition in searcher.Get())
        {
            using (partition)
            {
                partitions.Add(new PartitionDto(
                    partition["DeviceID"]?.ToString() ?? "",
                    Convert.ToInt32(partition["DiskIndex"] ?? 0),
                    Convert.ToInt32(partition["Index"] ?? 0),
                    Convert.ToInt64(partition["Size"] ?? 0L),
                    partition["Type"]?.ToString() ?? ""));
            }
        }

        return new PartitionListDto(partitions
            .OrderBy(partition => partition.DiskIndex)
            .ThenBy(partition => partition.Index)
            .ToArray());
    }

    // ---------------------------------------------------------------- SMART

    /// <summary>SMART failure prediction per disk (needs elevation).</summary>
    public static SmartListDto ListSmart()
    {
        var entries = new List<SmartDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            @"root\wmi",
            "SELECT InstanceName, PredictFailure, Reason FROM MSStorageDriver_FailurePredictStatus");
        foreach (System.Management.ManagementObject status in searcher.Get())
        {
            using (status)
            {
                entries.Add(new SmartDto(
                    status["InstanceName"]?.ToString() ?? "",
                    Convert.ToBoolean(status["PredictFailure"] ?? false),
                    Convert.ToInt32(status["Reason"] ?? 0)));
            }
        }

        return new SmartListDto(entries.ToArray());
    }

    /// <summary>Raw ATA SMART attributes (temperature, reallocated sectors…) decoded from WMI.</summary>
    public static SmartAttributeListDto SmartAttributes()
    {
        var attributes = new List<SmartAttributeDto>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\wmi",
                "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData");
            foreach (System.Management.ManagementObject data in searcher.Get())
            {
                using (data)
                {
                    var instance = data["InstanceName"]?.ToString() ?? "";
                    if (data["VendorSpecific"] is not byte[] raw || raw.Length < 2)
                    {
                        continue;
                    }

                    // 2-byte header, then 30 entries of 12 bytes: id, flags, value, worst, 6 raw bytes.
                    for (var index = 0; index < 30; index++)
                    {
                        var offset = 2 + index * 12;
                        if (offset + 12 > raw.Length)
                        {
                            break;
                        }

                        var id = raw[offset];
                        if (id == 0)
                        {
                            continue;
                        }

                        var value = raw[offset + 3];
                        var rawValue = (uint)(raw[offset + 5]
                                              | raw[offset + 6] << 8
                                              | raw[offset + 7] << 16
                                              | raw[offset + 8] << 24);
                        attributes.Add(new SmartAttributeDto(instance, id, SmartAttributeName(id), value, rawValue));
                    }
                }
            }
        }
        catch
        {
            // Some machines do not expose SMART through WMI.
        }

        return new SmartAttributeListDto(attributes.ToArray());
    }

    private static string SmartAttributeName(int id) => id switch
    {
        0x01 => "Read error rate",
        0x03 => "Spin-up time",
        0x05 => "Reallocated sectors",
        0x09 => "Power-on hours",
        0x0C => "Power cycle count",
        0xBB => "Uncorrectable errors",
        0xC2 => "Temperature",
        0xC5 => "Pending sectors",
        0xC6 => "Offline uncorrectable",
        0xC7 => "CRC errors",
        0xE9 => "Media wearout",
        0xF1 => "Total host writes",
        _ => $"Attribute 0x{id:X2}"
    };

    // ---------------------------------------------------------------- volumes

    /// <summary>Volumes (GUID paths) with their current mount points, from mountvol.</summary>
    public static VolumeListDto ListVolumes()
    {
        var volumes = new List<VolumeDto>();
        var output = RunCapture("mountvol.exe", "").Output;
        string? current = null;
        var mountPoints = new List<string>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith(@"\\?\Volume{", StringComparison.Ordinal))
            {
                if (current is not null)
                {
                    volumes.Add(new VolumeDto(current, mountPoints.ToArray()));
                }

                current = line;
                mountPoints = new List<string>();
            }
            else if (current is not null
                     && line.Length >= 3
                     && char.IsLetter(line[0])
                     && line[1] == ':')
            {
                mountPoints.Add(line);
            }
        }

        if (current is not null)
        {
            volumes.Add(new VolumeDto(current, mountPoints.ToArray()));
        }

        return new VolumeListDto(volumes.ToArray());
    }

    /// <summary>Assigns a drive letter to a volume that has none (mountvol).</summary>
    public static object AssignDriveLetter(AssignLetterRequest request)
    {
        RequireElevated();
        if (request.Letter.Length != 1 || !char.IsLetter(request.Letter[0]))
        {
            throw new ArgumentException("The letter must be a single letter A-Z.");
        }

        if (!request.VolumePath.StartsWith(@"\\?\Volume{", StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid volume path.");
        }

        Run("mountvol.exe", $"{char.ToUpperInvariant(request.Letter[0])}: {request.VolumePath}");
        return new { };
    }

    // ---------------------------------------------------------------- admin shell

    /// <summary>Runs one PowerShell command with the agent's rights (elevated when the agent is).</summary>
    public static AdminShellResultDto RunPowerShell(AdminShellRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            throw new ArgumentException("A command is required.");
        }

        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", request.Command })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start powershell.exe");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit(120_000);
        var text = (output + error).Trim();
        return new AdminShellResultDto(text, process.HasExited ? process.ExitCode : -1);
    }

    /// <summary>Runs one cmd.exe command with the agent's rights (elevated when the agent is).</summary>
    public static AdminShellResultDto RunCmd(AdminShellRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            throw new ArgumentException("A command is required.");
        }

        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "/d", "/s", "/c", request.Command })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start cmd.exe");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit(120_000);
        var text = (output + error).Trim();
        return new AdminShellResultDto(text, process.HasExited ? process.ExitCode : -1);
    }

    // ---------------------------------------------------------------- diagnostics

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static BatteryListDto Battery()
    {
        var devices = new List<BatteryInfoDto>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT Name, EstimatedChargeRemaining, BatteryStatus, EstimatedRunTime, Chemistry, DesignVoltage, DeviceID FROM Win32_Battery");
            foreach (System.Management.ManagementObject battery in searcher.Get())
            {
                using (battery)
                {
                    var status = Convert.ToInt32(battery["BatteryStatus"] ?? 0) switch
                    {
                        1 => "Discharging",
                        2 => "AC power",
                        3 => "Fully charged",
                        4 => "Low",
                        5 => "Critical",
                        6 => "Charging",
                        7 => "Charging (high)",
                        8 => "Charging (low)",
                        9 => "Charging (critical)",
                        _ => "Unknown"
                    };
                    var name = battery["Name"]?.ToString() ?? "";
                    var deviceId = battery["DeviceID"]?.ToString() ?? "";
                    var kind = (name + " " + deviceId).Contains("UPS", StringComparison.OrdinalIgnoreCase) ? "ups"
                        : (name + " " + deviceId).Contains("CMOS", StringComparison.OrdinalIgnoreCase) ? "cmos"
                        : "battery";
                    devices.Add(new BatteryInfoDto(
                        name,
                        Convert.ToInt32(battery["EstimatedChargeRemaining"] ?? 0),
                        status,
                        Convert.ToInt32(battery["EstimatedRunTime"] ?? 0),
                        battery["Chemistry"]?.ToString() ?? "",
                        Convert.ToInt32(battery["DesignVoltage"] ?? 0),
                        deviceId,
                        kind));
                }
            }
        }
        catch
        {
            // WMI unavailable.
        }

        // AC line + battery flags from the kernel (also covers UPS-backed desktops).
        bool? acOnline = null;
        if (GetSystemPowerStatus(out var power))
        {
            acOnline = power.ACLineStatus switch { 0 => false, 1 => true, _ => null };
            if (power.BatteryFlag is not (128 or 255) && power.BatteryLifePercent != 255 && devices.Count == 0)
            {
                devices.Add(new BatteryInfoDto(
                    "System battery",
                    power.BatteryLifePercent,
                    power.ACLineStatus == 1 ? "AC power" : "Discharging",
                    power.BatteryLifeTime > 0 ? power.BatteryLifeTime / 60 : 0,
                    "",
                    0,
                    "",
                    "battery"));
            }
        }

        // UPS units show up as PnP devices even when Win32_Battery does not list them.
        var ups = new List<string>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT Name, Status FROM Win32_PnPEntity WHERE Name LIKE '%UPS%'");
            foreach (System.Management.ManagementObject entity in searcher.Get())
            {
                using (entity)
                {
                    var name = entity["Name"]?.ToString() ?? "";
                    if (name.Length > 0)
                    {
                        ups.Add($"{name} ({entity["Status"]})");
                    }
                }
            }
        }
        catch
        {
            // PnP query unavailable.
        }

        // Power supply state reported by the firmware: the closest thing to a CMOS/UPS health flag.
        var supplyState = "";
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT PowerSupplyState FROM Win32_ComputerSystem");
            foreach (System.Management.ManagementObject system in searcher.Get())
            {
                using (system)
                {
                    supplyState = Convert.ToInt32(system["PowerSupplyState"] ?? 0) switch
                    {
                        2 => "unknown",
                        3 => "safe",
                        4 => "warning",
                        5 => "critical",
                        _ => "other"
                    };
                }
            }
        }
        catch
        {
            // No firmware state.
        }

        var cmos = devices.FirstOrDefault(device => device.Kind == "cmos") is { } cmosDevice
            ? $"CMOS battery reported by firmware: {cmosDevice.ChargePercent} % ({cmosDevice.Status})"
            : "CMOS battery state is not exposed by the firmware or the Windows API";

        if (devices.Count == 0)
        {
            devices.Add(new BatteryInfoDto("No battery", 0, "AC power only", 0, "", 0));
        }

        return new BatteryListDto(devices.ToArray(), acOnline, supplyState, ups.ToArray(), cmos);
    }

    public static PendingRebootDto PendingReboot()
    {
        var checks = new List<PendingCheckDto>
        {
            new("Windows Update", KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")),
            new("Component Based Servicing", KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")),
            new("Pending file rename", HasPendingFileRename()),
            new("Computer rename", HasPendingComputerRename())
        };
        return new PendingRebootDto(checks.Exists(check => check.Pending), checks.ToArray());
    }

    private static RegistryKey? OpenMachineKey(string path) =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(path);

    private static bool KeyExists(string path)
    {
        using var key = OpenMachineKey(path);
        return key is not null;
    }

    private static bool HasPendingFileRename()
    {
        using var key = OpenMachineKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
        return key?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 };
    }

    private static bool HasPendingComputerRename()
    {
        using var active = OpenMachineKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName");
        using var pending = OpenMachineKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName");
        return !string.Equals(
            active?.GetValue("ComputerName")?.ToString(),
            pending?.GetValue("ComputerName")?.ToString(),
            StringComparison.OrdinalIgnoreCase);
    }

    public static CrashListDto Crashes()
    {
        var crashes = new List<CrashEntryDto>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(
                "System",
                PathType.LogName,
                "*[System[(EventID=41 or EventID=1001 or EventID=6008)]]"));
            while (crashes.Count < 200)
            {
                using var record = reader.ReadEvent();
                if (record is null)
                {
                    break;
                }

                var details = "";
                try
                {
                    details = (record.FormatDescription() ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                }
                catch
                {
                    // The provider's message DLL may be missing.
                }

                if (details.Length > 300)
                {
                    details = details[..300] + "…";
                }

                crashes.Add(new CrashEntryDto(
                    record.TimeCreated?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    record.Id,
                    record.ProviderName ?? "",
                    details));
            }
        }
        catch
        {
            // Event log unavailable: return what we have.
        }

        var minidumps = 0;
        try
        {
            const string folder = @"C:\Windows\Minidump";
            if (Directory.Exists(folder))
            {
                minidumps = Directory.GetFiles(folder, "*.dmp").Length;
            }
        }
        catch
        {
            // Minidump folder unreadable.
        }

        return new CrashListDto(
            crashes.OrderByDescending(crash => crash.Time, StringComparer.Ordinal).ToArray(),
            minidumps);
    }

    public static FontListDto Fonts()
    {
        var fonts = new List<FontEntryDto>();
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
        foreach (var name in key?.GetValueNames() ?? Array.Empty<string>())
        {
            fonts.Add(new FontEntryDto(name, key!.GetValue(name)?.ToString() ?? ""));
        }

        return new FontListDto(fonts.OrderBy(font => font.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static AssociationListDto Associations()
    {
        var associations = new List<FileAssociationDto>();
        using var classes = Registry.ClassesRoot;
        foreach (var extension in classes.GetSubKeyNames()
                     .Where(name => name.StartsWith('.'))
                     .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            using var extensionKey = classes.OpenSubKey(extension);
            var progId = extensionKey?.GetValue("")?.ToString() ?? "";
            var command = "";
            if (progId.Length > 0)
            {
                using var commandKey = classes.OpenSubKey($@"{progId}\shell\open\command");
                command = commandKey?.GetValue("")?.ToString() ?? "";
            }

            associations.Add(new FileAssociationDto(extension, progId, command));
        }

        return new AssociationListDto(associations.ToArray());
    }

    public static CertificateListDto Certificates()
    {
        var entries = new List<CertificateEntryDto>();
        foreach (var storeName in new[]
                 {
                     System.Security.Cryptography.X509Certificates.StoreName.My,
                     System.Security.Cryptography.X509Certificates.StoreName.Root,
                     System.Security.Cryptography.X509Certificates.StoreName.CertificateAuthority,
                     System.Security.Cryptography.X509Certificates.StoreName.TrustedPublisher
                 })
        {
            try
            {
                using var store = new System.Security.Cryptography.X509Certificates.X509Store(
                    storeName,
                    System.Security.Cryptography.X509Certificates.StoreLocation.LocalMachine);
                store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadOnly
                           | System.Security.Cryptography.X509Certificates.OpenFlags.OpenExistingOnly);
                foreach (var certificate in store.Certificates)
                {
                    using (certificate)
                    {
                        entries.Add(new CertificateEntryDto(
                            storeName.ToString(),
                            certificate.Subject,
                            certificate.Issuer,
                            certificate.Thumbprint,
                            certificate.NotAfter.ToString("yyyy-MM-dd"),
                            certificate.HasPrivateKey));
                    }
                }
            }
            catch
            {
                // A store that cannot be opened is skipped.
            }
        }

        return new CertificateListDto(entries.OrderBy(entry => entry.Expires, StringComparer.Ordinal).ToArray());
    }

    public static SmbInfoDto Smb()
    {
        var shares = new List<SmbShareDto>();
        var sessions = new List<SmbSessionDto>();
        var openFiles = new List<string>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT Name, Path, Description FROM Win32_Share");
            foreach (System.Management.ManagementObject share in searcher.Get())
            {
                using (share)
                {
                    shares.Add(new SmbShareDto(
                        share["Name"]?.ToString() ?? "",
                        share["Path"]?.ToString() ?? "",
                        share["Description"]?.ToString() ?? ""));
                }
            }
        }
        catch
        {
            // Sharing service unavailable.
        }

        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT UserName, ComputerName, NumOpens FROM Win32_ServerSession");
            foreach (System.Management.ManagementObject session in searcher.Get())
            {
                using (session)
                {
                    sessions.Add(new SmbSessionDto(
                        session["UserName"]?.ToString() ?? "",
                        session["ComputerName"]?.ToString() ?? "",
                        Convert.ToInt32(session["NumOpens"] ?? 0)));
                }
            }
        }
        catch
        {
            // Listing sessions needs elevation on some systems.
        }

        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT PathName FROM Win32_ServerConnection");
            foreach (System.Management.ManagementObject file in searcher.Get())
            {
                using (file)
                {
                    openFiles.Add(file["PathName"]?.ToString() ?? "");
                }
            }
        }
        catch
        {
            // Same: best effort.
        }

        return new SmbInfoDto(shares.ToArray(), sessions.ToArray(), openFiles.ToArray());
    }

    /// <summary>NFS exports published by the Windows NFS server (empty with a note when the role is absent).</summary>
    public static NfsShareListDto NfsShares()
    {
        var shares = new List<NfsShareDto>();
        try
        {
            var output = Run(
                "powershell.exe",
                "-NoProfile -NonInteractive -Command \"Get-NfsShare | Select-Object Name,Path,Permission | ConvertTo-Csv -NoTypeInformation\"");
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                var columns = SplitCsv(line.Trim());
                if (columns.Count >= 3)
                {
                    shares.Add(new NfsShareDto(columns[0], columns[1], columns[2]));
                }
            }

            return new NfsShareListDto(
                shares.ToArray(),
                shares.Count == 0 ? "No NFS share published (the NFS server role may not be installed)." : "");
        }
        catch (Exception exception)
        {
            return new NfsShareListDto(shares.ToArray(), "NFS is not available: " + exception.Message);
        }
    }

    public static AntivirusListDto Antivirus()
    {
        var products = new List<AntivirusProductDto>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\SecurityCenter2",
                "SELECT displayName, productState, pathToSignedProductExe FROM AntiVirusProduct");
            foreach (System.Management.ManagementObject product in searcher.Get())
            {
                using (product)
                {
                    var state = Convert.ToInt32(product["productState"] ?? 0);
                    var middle = (state >> 8) & 0xFF;
                    var enabled = middle is 0x10 or 0x11;
                    var upToDate = middle is 0x10 or 0x00;
                    products.Add(new AntivirusProductDto(
                        product["displayName"]?.ToString() ?? "",
                        $"{(enabled ? "enabled" : "disabled")}, signatures {(upToDate ? "up to date" : "outdated")} (0x{state:X6})",
                        product["pathToSignedProductExe"]?.ToString() ?? ""));
                }
            }
        }
        catch
        {
            // SecurityCenter2 is absent on Windows Server.
        }

        return new AntivirusListDto(products.ToArray());
    }

    public static MemoryModuleListDto MemoryModules()
    {
        var modules = new List<MemoryModuleDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Capacity, Speed, Manufacturer, PartNumber, DeviceLocator, BankLabel FROM Win32_PhysicalMemory");
        foreach (System.Management.ManagementObject memory in searcher.Get())
        {
            using (memory)
            {
                modules.Add(new MemoryModuleDto(
                    memory["DeviceLocator"]?.ToString() is { Length: > 0 } slot ? slot : memory["BankLabel"]?.ToString() ?? "",
                    Convert.ToInt64(memory["Capacity"] ?? 0L),
                    Convert.ToInt32(memory["Speed"] ?? 0),
                    memory["Manufacturer"]?.ToString() ?? "",
                    (memory["PartNumber"]?.ToString() ?? "").Trim()));
            }
        }

        return new MemoryModuleListDto(modules.ToArray(), modules.Sum(module => module.CapacityBytes));
    }

    public static ProcessIoListDto ProcessIo()
    {
        var processes = new List<ProcessIoDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT IDProcess, Name, IOReadBytesPersec, IOWriteBytesPersec, IOReadOperationsPersec, IOWriteOperationsPersec"
            + " FROM Win32_PerfRawData_PerfProc_Process");
        foreach (System.Management.ManagementObject process in searcher.Get())
        {
            using (process)
            {
                var name = process["Name"]?.ToString() ?? "";
                if (name is "_Total" or "Idle")
                {
                    continue;
                }

                processes.Add(new ProcessIoDto(
                    Convert.ToInt32(process["IDProcess"] ?? 0),
                    name,
                    Convert.ToInt64(process["IOReadBytesPersec"] ?? 0L),
                    Convert.ToInt64(process["IOWriteBytesPersec"] ?? 0L),
                    Convert.ToInt64(process["IOReadOperationsPersec"] ?? 0L),
                    Convert.ToInt64(process["IOWriteOperationsPersec"] ?? 0L)));
            }
        }

        return new ProcessIoListDto(processes
            .OrderByDescending(process => process.ReadBytes + process.WriteBytes)
            .Take(200)
            .ToArray());
    }

    public static EolReportDto Eol()
    {
        var items = new List<EolItemDto>();
        var build = Environment.OSVersion.Version.Build;
        var (name, endOfSupport) = build switch
        {
            >= 26200 => ("Windows 11 25H2 or newer", (DateOnly?)null),
            >= 26100 => ("Windows 11 24H2", new DateOnly(2026, 10, 13)),
            >= 22631 => ("Windows 11 23H2", new DateOnly(2026, 11, 10)),
            >= 22621 => ("Windows 11 22H2", new DateOnly(2025, 10, 14)),
            >= 22000 => ("Windows 11 21H2", new DateOnly(2023, 10, 10)),
            >= 20348 => ("Windows Server 2022", new DateOnly(2031, 10, 14)),
            >= 19045 => ("Windows 10 22H2", new DateOnly(2025, 10, 14)),
            >= 19044 => ("Windows 10 21H2", new DateOnly(2023, 6, 13)),
            >= 17763 => ("Windows Server 2019", new DateOnly(2029, 1, 9)),
            _ => ("Windows (unknown version)", (DateOnly?)null)
        };
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var osStatus = endOfSupport is not { } end
            ? "unknown build: verify the vendor lifecycle"
            : end < today
                ? $"END OF SUPPORT since {end:yyyy-MM-dd}"
                : $"supported until {end:yyyy-MM-dd}";
        items.Add(new EolItemDto("Windows", $"{RuntimeInformation.OSDescription} - {name} (build {build})", osStatus));

        var dotnet = Environment.Version;
        var dotnetEnd = new DateOnly(2026, 11, 10); // .NET 8 LTS
        items.Add(new EolItemDto(
            ".NET runtime",
            dotnet.ToString(),
            dotnet.Major >= 8 && dotnetEnd >= today
                ? $"supported until {dotnetEnd:yyyy-MM-dd} (LTS)"
                : "check the Microsoft support policy"));

        items.Add(new EolItemDto("Argus agent", RemoteAdmin.Shared.Versions.Agent, "current build"));
        return new EolReportDto(items.ToArray());
    }

    public static StorageInfoDto StorageSpaces()
    {
        var pools = new List<StoragePoolDto>();
        var disks = new List<StorageDiskDto>();
        var note = "";
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\Microsoft\Windows\Storage",
                "SELECT FriendlyName, HealthStatus, Size, AllocatedSize FROM MSFT_StoragePool");
            foreach (System.Management.ManagementObject pool in searcher.Get())
            {
                using (pool)
                {
                    pools.Add(new StoragePoolDto(
                        pool["FriendlyName"]?.ToString() ?? "",
                        pool["HealthStatus"]?.ToString() ?? "",
                        Convert.ToInt64(pool["Size"] ?? 0L),
                        Convert.ToInt64(pool["AllocatedSize"] ?? 0L)));
                }
            }
        }
        catch (Exception exception)
        {
            note = "Storage pool namespace unavailable (elevation needed?): " + exception.Message;
        }

        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\Microsoft\Windows\Storage",
                "SELECT FriendlyName, MediaType, HealthStatus, Size, BusType FROM MSFT_PhysicalDisk");
            foreach (System.Management.ManagementObject disk in searcher.Get())
            {
                using (disk)
                {
                    disks.Add(new StorageDiskDto(
                        disk["FriendlyName"]?.ToString() ?? "",
                        Convert.ToInt32(disk["MediaType"] ?? 0) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "unspecified" },
                        disk["HealthStatus"]?.ToString() ?? "",
                        Convert.ToInt64(disk["Size"] ?? 0L),
                        Convert.ToInt32(disk["BusType"] ?? 0) switch
                        {
                            3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 17 => "NVMe", _ => "other"
                        }));
                }
            }
        }
        catch (Exception exception)
        {
            if (note.Length == 0)
            {
                note = "Physical disk namespace unavailable (elevation needed?): " + exception.Message;
            }
        }

        return new StorageInfoDto(pools.ToArray(), disks.ToArray(), note);
    }

    public static CleanupEstimateDto CleanupEstimate()
    {
        var targets = new List<CleanupTargetDto>();
        foreach (var path in new[]
                 {
                     Path.GetTempPath(),
                     @"C:\Windows\Temp",
                     @"C:\Windows\SoftwareDistribution\Download",
                     @"C:\Windows\Prefetch",
                     @"C:\Windows\Minidump",
                     @"C:\$Recycle.Bin"
                 })
        {
            targets.Add(new CleanupTargetDto(path, FolderSize(path), Directory.Exists(path)));
        }

        return new CleanupEstimateDto(targets.ToArray(), targets.Sum(target => target.SizeBytes));
    }

    private static long FolderSize(string path)
    {
        long size = 0;
        var files = 0;
        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                try
                {
                    size += new FileInfo(file).Length;
                }
                catch
                {
                    // A file disappeared while scanning.
                }

                if (++files > 200_000)
                {
                    break;
                }
            }
        }
        catch
        {
            // Partial size is still useful.
        }

        return size;
    }

    public static AgentSummaryDto Summary()
    {
        var hardware = HardwareInfo.Get();
        var software = SoftwareInventory.List();
        return new AgentSummaryDto(
            $"{hardware.OsDescription} ({hardware.OsVersion})",
            hardware.MachineName,
            $"{hardware.UserDomain}\\{hardware.UserName}",
            hardware.ProcessorCount,
            hardware.RamTotalBytes,
            software.Entries.Length,
            $"{hardware.UptimeSeconds / 3600:0.0} h",
            RemoteAdmin.Shared.Versions.Agent);
    }

    public static EnvironmentDiffDto EnvironmentDiff()
    {
        var machine = ReadEnvironment(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        var user = ReadEnvironment(Registry.CurrentUser, @"Environment");
        var entries = new List<EnvironmentDiffEntryDto>();
        foreach (var name in machine.Keys.Union(user.Keys).OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            machine.TryGetValue(name, out var machineValue);
            user.TryGetValue(name, out var userValue);
            var state = machineValue is null
                ? "user only"
                : userValue is null
                    ? "machine only"
                    : string.Equals(machineValue, userValue, StringComparison.Ordinal)
                        ? "same"
                        : "user overrides";
            entries.Add(new EnvironmentDiffEntryDto(name, machineValue ?? "", userValue ?? "", state));
        }

        return new EnvironmentDiffDto(entries.ToArray());
    }

    private static Dictionary<string, string> ReadEnvironment(RegistryKey hive, string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var key = hive.OpenSubKey(path);
        if (key is null)
        {
            return values;
        }

        foreach (var name in key.GetValueNames())
        {
            values[name] = key.GetValue(name)?.ToString() ?? "";
        }

        return values;
    }

    public static UsbDeviceListDto UsbDevices()
    {
        var devices = new List<UsbDeviceDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Name, Status, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB%'");
        foreach (System.Management.ManagementObject device in searcher.Get())
        {
            using (device)
            {
                devices.Add(new UsbDeviceDto(
                    device["Name"]?.ToString() ?? "",
                    device["Status"]?.ToString() ?? "",
                    device["PNPDeviceID"]?.ToString() ?? ""));
            }
        }

        return new UsbDeviceListDto(devices.OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static readonly Regex GuidRegex = new(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    public static PowerProfileListDto PowerProfiles()
    {
        var active = "";
        try
        {
            var match = GuidRegex.Match(Run("powercfg.exe", "/getactivescheme"));
            if (match.Success)
            {
                active = match.Value;
            }
        }
        catch
        {
            // No active scheme reported.
        }

        var profiles = new List<PowerProfileDto>();
        try
        {
            foreach (var line in Run("powercfg.exe", "/list").Split('\n'))
            {
                var match = GuidRegex.Match(line);
                if (!match.Success)
                {
                    continue;
                }

                var name = "";
                var open = line.LastIndexOf('(');
                var close = line.LastIndexOf(')');
                if (open >= 0 && close > open)
                {
                    name = line[(open + 1)..close].Trim();
                }

                profiles.Add(new PowerProfileDto(
                    name.Length > 0 ? name : match.Value,
                    string.Equals(match.Value, active, StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch
        {
            // powercfg unavailable.
        }

        return new PowerProfileListDto(profiles.ToArray(), active);
    }

    public static SecureBootDto SecureBoot()
    {
        bool? secureBoot = null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key?.GetValue("UEFISecureBootEnabled") is int value)
            {
                secureBoot = value != 0;
            }
        }
        catch
        {
            // Legacy BIOS or unreadable key.
        }

        var version = "";
        var manufacturer = "";
        var state = "";
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\CIMV2\Security\MicrosoftTpm",
                "SELECT SpecVersion, ManufacturerIdTxt, IsEnabled_InitialValue, IsActivated_InitialValue FROM Win32_Tpm");
            foreach (System.Management.ManagementObject tpm in searcher.Get())
            {
                using (tpm)
                {
                    version = tpm["SpecVersion"]?.ToString() ?? "";
                    manufacturer = tpm["ManufacturerIdTxt"]?.ToString() ?? "";
                    state = $"enabled={Convert.ToBoolean(tpm["IsEnabled_InitialValue"] ?? false)}, "
                            + $"activated={Convert.ToBoolean(tpm["IsActivated_InitialValue"] ?? false)}";
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            state = "unavailable: " + exception.Message;
        }

        return new SecureBootDto(secureBoot, version, manufacturer, state);
    }

    public static BitLockerListDto BitLocker()
    {
        var volumes = new List<BitLockerVolumeDto>();
        var note = "";
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\CIMV2\Security\MicrosoftVolumeEncryption",
                "SELECT DriveLetter, ConversionStatus, ProtectionStatus, EncryptionMethod FROM Win32_EncryptableVolume");
            foreach (System.Management.ManagementObject volume in searcher.Get())
            {
                using (volume)
                {
                    volumes.Add(new BitLockerVolumeDto(
                        volume["DriveLetter"]?.ToString() ?? "",
                        Convert.ToInt32(volume["ConversionStatus"] ?? 0) switch
                        {
                            0 => "fully decrypted",
                            1 => "fully encrypted",
                            2 => "encryption in progress",
                            3 => "decryption in progress",
                            4 => "encryption paused",
                            5 => "decryption paused",
                            _ => "unknown"
                        },
                        Convert.ToInt32(volume["ProtectionStatus"] ?? 0) switch
                        {
                            0 => "off",
                            1 => "on",
                            _ => "unknown"
                        },
                        Convert.ToInt32(volume["EncryptionMethod"] ?? 0) switch
                        {
                            1 => "AES 128 with diffuser",
                            2 => "AES 256 with diffuser",
                            3 => "AES 128",
                            4 => "AES 256",
                            6 => "XTS-AES 128",
                            7 => "XTS-AES 256",
                            _ => "unknown"
                        }));
                }
            }
        }
        catch (Exception exception)
        {
            note = "BitLocker needs the agent elevated: " + exception.Message;
        }

        return new BitLockerListDto(volumes.ToArray(), note);
    }

    public static HardwareErrorListDto HardwareErrors()
    {
        var errors = new List<HardwareErrorDto>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(
                "System",
                PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger']]]"));
            while (errors.Count < 200)
            {
                using var record = reader.ReadEvent();
                if (record is null)
                {
                    break;
                }

                var details = "";
                try
                {
                    details = (record.FormatDescription() ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                }
                catch
                {
                    // Message DLL missing.
                }

                if (details.Length > 300)
                {
                    details = details[..300] + "…";
                }

                errors.Add(new HardwareErrorDto(
                    record.TimeCreated?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    record.Id,
                    record.ProviderName ?? "",
                    details));
            }
        }
        catch
        {
            // Event log unavailable.
        }

        return new HardwareErrorListDto(errors.OrderByDescending(error => error.Time, StringComparer.Ordinal).ToArray());
    }

    public static ThirdPartyServiceListDto ThirdPartyServices()
    {
        var services = new List<ThirdPartyServiceDto>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Name, DisplayName, State, StartName, PathName FROM Win32_Service");
        foreach (System.Management.ManagementObject service in searcher.Get())
        {
            using (service)
            {
                var path = (service["PathName"]?.ToString() ?? "").Trim();
                if (path.StartsWith('"'))
                {
                    var close = path.IndexOf('"', 1);
                    path = close > 0 ? path[1..close] : path.Trim('"');
                }
                else
                {
                    var exe = path.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                    if (exe > 0)
                    {
                        path = path[..(exe + 4)];
                    }
                }

                if (path.Length == 0 || IsUnderWindowsFolder(path))
                {
                    continue;
                }

                services.Add(new ThirdPartyServiceDto(
                    service["Name"]?.ToString() ?? "",
                    service["DisplayName"]?.ToString() ?? "",
                    service["State"]?.ToString() ?? "",
                    service["StartName"]?.ToString() ?? "",
                    path));
            }
        }

        return new ThirdPartyServiceListDto(services
            .OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }

    private static bool IsUnderWindowsFolder(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return windows.Length > 0 && path.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
    }

    public static ActivationStatusDto Activation()
    {
        var products = new List<ActivationDto>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, LicenseStatus, PartialProductKey, GracePeriodRemaining FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL");
            foreach (System.Management.ManagementObject product in searcher.Get())
            {
                using (product)
                {
                    var status = Convert.ToInt32(product["LicenseStatus"] ?? 0);
                    var graceMinutes = Convert.ToInt64(product["GracePeriodRemaining"] ?? 0);
                    products.Add(new ActivationDto(
                        product["Name"]?.ToString() ?? "",
                        status switch
                        {
                            0 => "unlicensed",
                            1 => "licensed",
                            2 => "OOB grace",
                            3 => "OOT grace",
                            4 => "non-genuine grace",
                            5 => "notification",
                            6 => "extended grace",
                            _ => $"unknown ({status})"
                        },
                        product["PartialProductKey"]?.ToString() ?? "",
                        graceMinutes > 0 ? $"{graceMinutes / 1440} day(s)" : ""));
                }
            }
        }
        catch
        {
            // Licensing WMI provider unavailable.
        }

        return new ActivationStatusDto(products.ToArray());
    }

    public static SessionResourceListDto SessionResources()
    {
        var sessions = new Dictionary<int, (long Memory, long CpuTicks)>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT SessionId, WorkingSetSize, UserModeTime, KernelModeTime FROM Win32_Process");
        foreach (System.Management.ManagementObject process in searcher.Get())
        {
            using (process)
            {
                var session = Convert.ToInt32(process["SessionId"] ?? 0);
                var memory = Convert.ToInt64(process["WorkingSetSize"] ?? 0L);
                var cpu = Convert.ToInt64(process["UserModeTime"] ?? 0L) + Convert.ToInt64(process["KernelModeTime"] ?? 0L);
                sessions[session] = sessions.TryGetValue(session, out var existing)
                    ? (existing.Memory + memory, existing.CpuTicks + cpu)
                    : (memory, cpu);
            }
        }

        return new SessionResourceListDto(sessions
            .OrderBy(pair => pair.Key)
            .Select(pair => new SessionResourceDto(
                pair.Key,
                pair.Value.Memory,
                TimeSpan.FromTicks(pair.Value.CpuTicks).TotalSeconds))
            .ToArray());
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Runs a tool and keeps its exit code, for admin operations whose output matters.</summary>
    private static AdminShellResultDto RunShell(string fileName, string arguments)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {fileName}");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit(120_000);
        var text = string.Join(
            Environment.NewLine,
            new[] { output, error }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part.Trim()));
        return new AdminShellResultDto(text, process.ExitCode);
    }

    private static string Run(string fileName, string arguments)
    {        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {fileName}");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit(30000);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
        }

        return output;
    }

    private static List<string> SplitCsv(string line)
    {
        var values = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                values.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        values.Add(current.ToString());
        return values;
    }
}
