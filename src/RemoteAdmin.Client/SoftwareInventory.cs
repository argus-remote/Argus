using Microsoft.Win32;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Installed software inventory from the uninstall registry keys.</summary>
internal static class SoftwareInventory
{
    public static SoftwareListDto List()
    {
        var entries = new List<SoftwareEntryDto>();
        var locations = new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Default)
        };

        foreach (var (hive, view) in locations)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (key is null)
            {
                continue;
            }

            foreach (var subKeyName in key.GetSubKeyNames())
            {
                using var subKey = key.OpenSubKey(subKeyName);
                if (subKey is null)
                {
                    continue;
                }

                try
                {
                    var name = subKey.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (Convert.ToInt32(subKey.GetValue("SystemComponent") ?? 0) == 1)
                    {
                        continue;
                    }

                    entries.Add(new SoftwareEntryDto(
                        name,
                        subKey.GetValue("DisplayVersion")?.ToString() ?? "",
                        subKey.GetValue("Publisher")?.ToString() ?? "",
                        subKey.GetValue("InstallDate")?.ToString() ?? "",
                        subKey.GetValue("UninstallString")?.ToString() ?? ""));
                }
                catch
                {
                    // Broken uninstall entry.
                }
            }
        }

        return new SoftwareListDto(entries
            .DistinctBy(entry => (entry.Name, entry.Version))
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }
}
