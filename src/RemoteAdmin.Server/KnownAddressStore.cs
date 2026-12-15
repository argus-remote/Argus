using System.Text.Json;

namespace RemoteAdmin.Server;

/// <summary>Remembers which addresses each machine has connected from, to flag new ones.</summary>
internal static class KnownAddressStore
{
    private static readonly Dictionary<string, List<string>> Entries = Load();

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "client-addresses.json");

    private static Dictionary<string, List<string>> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(FilePath))
                       ?? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // Malformed file: start empty.
        }

        return new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    }

    public static string[] Get(string machine)
    {
        lock (Entries)
        {
            return Entries.TryGetValue(machine, out var addresses) ? addresses.ToArray() : Array.Empty<string>();
        }
    }

    /// <summary>Records the address; returns true when it was not known before.</summary>
    public static bool Add(string machine, string address)
    {
        lock (Entries)
        {
            if (!Entries.TryGetValue(machine, out var addresses))
            {
                addresses = new List<string>();
                Entries[machine] = addresses;
            }

            var isNew = addresses.Count > 0 && !addresses.Contains(address, StringComparer.OrdinalIgnoreCase);
            if (!addresses.Contains(address, StringComparer.OrdinalIgnoreCase))
            {
                addresses.Add(address);
                if (addresses.Count > 20)
                {
                    addresses.RemoveAt(0);
                }

                try
                {
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(
                        Entries,
                        new JsonSerializerOptions { WriteIndented = true }));
                }
                catch
                {
                    // Saving is best effort.
                }
            }

            return isNew;
        }
    }
}
