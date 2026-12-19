using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Autostart entries on Linux: XDG autostart, cron @reboot and enabled user services.</summary>
internal static class StartupManager
{
    public static StartupListDto List()
    {
        var entries = new List<StartupEntryDto>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (Platform.IsMac)
        {
            foreach (var folder in new[]
                     {
                         Path.Combine(home, "Library/LaunchAgents"),
                         "/Library/LaunchAgents",
                         "/Library/LaunchDaemons"
                     })
            {
                if (!Directory.Exists(folder))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(folder, "*.plist"))
                {
                    entries.Add(new StartupEntryDto("launchd:" + folder, Path.GetFileNameWithoutExtension(file), file));
                }
            }

            return new StartupListDto(entries.ToArray());
        }

        foreach (var folder in new[] { Path.Combine(home, ".config/autostart"), "/etc/xdg/autostart" })
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.desktop"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var command = "";
                try
                {
                    foreach (var line in File.ReadLines(file))
                    {
                        if (line.StartsWith("Name=", StringComparison.Ordinal))
                        {
                            name = line[5..];
                        }
                        else if (line.StartsWith("Exec=", StringComparison.Ordinal))
                        {
                            command = line[5..];
                        }
                    }
                }
                catch
                {
                    // Unreadable entry.
                }

                entries.Add(new StartupEntryDto("autostart:" + folder, name, command));
            }
        }

        try
        {
            var (exitCode, output) = Platform.Exec("crontab", new[] { "-l" }, timeoutMs: 10000);
            if (exitCode == 0)
            {
                var lineNumber = 0;
                foreach (var line in output.Split('\n'))
                {
                    lineNumber++;
                    if (line.Contains("@reboot", StringComparison.OrdinalIgnoreCase))
                    {
                        entries.Add(new StartupEntryDto("cron:user", $"@reboot #{lineNumber}", line.Trim()));
                    }
                }
            }
        }
        catch
        {
            // No crontab.
        }

        if (Platform.HasTool("systemctl"))
        {
            var (_, output) = Platform.Exec(
                "systemctl",
                new[] { "--user", "list-unit-files", "--type=service", "--state=enabled", "--no-pager", "--no-legend" },
                timeoutMs: 15000);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 1)
                {
                    entries.Add(new StartupEntryDto("systemd-user", parts[0], "systemctl --user start " + parts[0]));
                }
            }
        }

        return new StartupListDto(entries.ToArray());
    }

    public static void Delete(string location, string name, string command)
    {
        if (location.StartsWith("launchd:", StringComparison.Ordinal))
        {
            var file = Path.Combine(location["launchd:".Length..], name + ".plist");
            Platform.Exec("launchctl", new[] { "unload", file }, timeoutMs: 15000);
            if (File.Exists(file))
            {
                File.Delete(file);
                return;
            }

            throw new FileNotFoundException($"Launch agent not found: {file}");
        }

        if (location.StartsWith("autostart:", StringComparison.Ordinal))
        {
            var folder = location["autostart:".Length..];
            var file = Directory.EnumerateFiles(folder, "*.desktop")
                .FirstOrDefault(candidate =>
                {
                    try
                    {
                        return File.ReadLines(candidate).Any(line =>
                            line.StartsWith("Name=", StringComparison.Ordinal)
                            && string.Equals(line[5..], name, StringComparison.Ordinal));
                    }
                    catch
                    {
                        return false;
                    }
                })
                ?? Path.Combine(folder, name + ".desktop");
            if (File.Exists(file))
            {
                File.Delete(file);
                return;
            }

            throw new FileNotFoundException($"Autostart entry not found: {name}");
        }

        if (location.StartsWith("cron:", StringComparison.Ordinal))
        {
            var (_, current) = Platform.Exec("crontab", new[] { "-l" }, timeoutMs: 10000);
            var kept = current.Split('\n')
                .Where(line => !string.Equals(line.Trim(), command.Trim(), StringComparison.Ordinal))
                .ToArray();
            Platform.Exec("crontab", new[] { "-" }, stdin: string.Join('\n', kept), timeoutMs: 10000);
            return;
        }

        if (location == "systemd-user")
        {
            Platform.Exec("systemctl", new[] { "--user", "disable", name }, timeoutMs: 15000);
            return;
        }

        throw new ArgumentException($"Unknown startup location '{location}'");
    }
}
