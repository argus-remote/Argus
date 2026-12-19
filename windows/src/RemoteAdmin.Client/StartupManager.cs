using Microsoft.Win32;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Enumerates and removes programs that start with Windows.</summary>
internal static class StartupManager
{
    private sealed record RegistryLocation(string Label, RegistryHive Hive, string Path);

    private static readonly RegistryLocation[] RegistryLocations =
    {
        new("HKLM\\Run", RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        new("HKLM\\Run (32-bit)", RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
        new("HKLM\\RunOnce", RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
        new("HKCU\\Run", RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        new("HKCU\\RunOnce", RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce")
    };

    public static StartupListDto List()
    {
        var entries = new List<StartupEntryDto>();

        foreach (var location in RegistryLocations)
        {
            using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Default);
            using var key = baseKey.OpenSubKey(location.Path);
            if (key is null)
            {
                continue;
            }

            foreach (var name in key.GetValueNames())
            {
                entries.Add(new StartupEntryDto(location.Label, name, key.GetValue(name)?.ToString() ?? ""));
            }
        }

        var folders = new[]
        {
            ("Startup folder (user)", Environment.GetFolderPath(Environment.SpecialFolder.Startup)),
            ("Startup folder (common)", Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup))
        };

        foreach (var (label, folder) in folders)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder))
            {
                entries.Add(new StartupEntryDto(label, Path.GetFileName(file), file));
            }
        }

        return new StartupListDto(entries
            .OrderBy(entry => entry.Location)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }

    public static void Delete(string location, string name, string command)
    {
        var registryLocation = RegistryLocations.FirstOrDefault(entry => entry.Label == location);
        if (registryLocation is not null)
        {
            using var baseKey = RegistryKey.OpenBaseKey(registryLocation.Hive, RegistryView.Default);
            using var key = baseKey.OpenSubKey(registryLocation.Path, true)
                            ?? throw new DirectoryNotFoundException($"Startup key not found: {location}");
            key.DeleteValue(name, false);
            return;
        }

        if (File.Exists(command))
        {
            File.Delete(command);
            return;
        }

        throw new FileNotFoundException($"Startup item not found: {command}");
    }
}
