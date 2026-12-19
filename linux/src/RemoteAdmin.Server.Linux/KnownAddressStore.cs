using System.Text.Json;

namespace RemoteAdmin.Server;

// Remembers the addresses each agent connected from, so a new one is flagged in the audit.
internal static class KnownAddressStore
{
    private static readonly object Sync = new();
    private static Dictionary<string, List<string>>? _entries;

    private static string FilePath =>
        Path.Combine(Environment.GetEnvironmentVariable("ARGUS_CONFIG_DIR") ?? AppContext.BaseDirectory, "known-addresses.json");

    private static Dictionary<string, List<string>> Entries
    {
        get
        {
            if (_entries is not null)
            {
                return _entries;
            }

            try
            {
                _entries = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(FilePath)) ?? new()
                    : new Dictionary<string, List<string>>();
            }
            catch
            {
                _entries = new Dictionary<string, List<string>>();
            }

            return _entries;
        }
    }

    /// <summary>Records the address; returns the previous ones when it had never been seen.</summary>
    public static string[] Add(string machine, string address)
    {
        lock (Sync)
        {
            if (!Entries.TryGetValue(machine, out var addresses))
            {
                Entries[machine] = addresses = new List<string>();
            }

            if (addresses.Contains(address, StringComparer.OrdinalIgnoreCase))
            {
                return Array.Empty<string>();
            }

            var previous = addresses.ToArray();
            addresses.Add(address);
            try
            {
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Entries, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // Best effort: the alert still fires.
            }

            return previous;
        }
    }
}
