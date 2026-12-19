using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Installed packages, read from whichever package manager the distribution uses.</summary>
internal static class SoftwareInventory
{
    public static SoftwareListDto List()
    {
        var entries = new List<SoftwareEntryDto>();
        if (Platform.IsMac)
        {
            if (!Platform.HasTool("brew"))
            {
                throw new NotSupportedException("Homebrew is required to list software on macOS.");
            }

            var (exitCode, output) = Platform.Exec("brew", new[] { "list", "--versions" }, timeoutMs: 60000);
            if (exitCode != 0)
            {
                throw new InvalidOperationException(output.Trim());
            }

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    entries.Add(new SoftwareEntryDto(parts[0], parts[^1], "Homebrew", "", "brew uninstall " + parts[0]));
                }
            }

            return new SoftwareListDto(entries.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        }

        if (Platform.HasTool("dpkg-query"))
        {
            var (_, output) = Platform.Exec(
                "dpkg-query",
                new[] { "-W", "-f=${Package}\t${Version}\t${Maintainer}\t${db:Status-Abbrev}\n" },
                timeoutMs: 30000);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 3 && parts[3].StartsWith("ii", StringComparison.Ordinal))
                {
                    entries.Add(new SoftwareEntryDto(parts[0], parts[1], parts[2], "", parts[0]));
                }
            }
        }
        else if (Platform.HasTool("rpm"))
        {
            var (_, output) = Platform.Exec(
                "rpm",
                new[] { "-qa", "--qf", "%{NAME}\t%{VERSION}-%{RELEASE}\t%{VENDOR}\t%{INSTALLTIME:date}\n" },
                timeoutMs: 30000);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 4)
                {
                    entries.Add(new SoftwareEntryDto(parts[0], parts[1], parts[2], parts[3], parts[0]));
                }
            }
        }
        else if (Platform.HasTool("pacman"))
        {
            var (_, output) = Platform.Exec("pacman", new[] { "-Q" }, timeoutMs: 30000);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', 2);
                if (parts.Length == 2)
                {
                    entries.Add(new SoftwareEntryDto(parts[0], parts[1], "Arch Linux", "", parts[0]));
                }
            }
        }
        else
        {
            throw new NotSupportedException("No supported package manager found (dpkg, rpm or pacman).");
        }

        if (Platform.HasTool("flatpak"))
        {
            var (exitCode, output) = Platform.Exec("flatpak", new[] { "list", "--columns=application,version,origin" }, timeoutMs: 15000);
            if (exitCode == 0)
            {
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split('\t');
                    entries.Add(new SoftwareEntryDto(parts[0], parts.Length > 1 ? parts[1] : "", "Flatpak", "", "flatpak uninstall " + parts[0]));
                }
            }
        }

        return new SoftwareListDto(entries.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
