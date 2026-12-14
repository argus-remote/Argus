using System.Diagnostics;
using System.DirectoryServices;
using System.Security.Principal;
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
                foreach (var member in (System.Collections.IEnumerable)child.Invoke("Members", null))
                {
                    using var entry = new DirectoryEntry(member);
                    members.Add(entry.Name);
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
        var output = Run("schtasks.exe", "/query /fo CSV /nh");
        var tasks = new List<ScheduledTaskDto>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var columns = SplitCsv(line.Trim());
            if (columns.Count < 3)
            {
                continue;
            }

            var name = columns[0];
            if (name.Equals("TaskName", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("\\MicrosoftEdge", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            tasks.Add(new ScheduledTaskDto(name, columns[2], "", columns[1]));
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
            "DAILY" => $"DAILY /st {NormalizeTime(request.Time)}",
            _ => $"ONCE /st {NormalizeTime(request.Time)}"
        };
        Run("schtasks.exe", arguments);
        return new { };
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
        for (var index = log.Entries.Count - 1; index >= 0 && entries.Count < count; index--)
        {
            var entry = log.Entries[index];
            entries.Add(new EventLogEntryDto(
                entry.TimeGenerated.ToString("yyyy-MM-dd HH:mm:ss"),
                entry.EntryType.ToString(),
                entry.Source,
                (entry.Message ?? "").Trim()));
        }

        return new EventLogDto(logName, entries.ToArray());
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

    // ---------------------------------------------------------------- helpers

    private static string Run(string fileName, string arguments)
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
