using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Per-machine metadata (favorite, tags, notes) kept by agent name in
/// machines.json: it survives reconnections (the connection id changes).
/// </summary>
public sealed class MachineMetaStore
{
    public sealed class Entry
    {
        public bool Favorite { get; set; }
        public List<string> Tags { get; set; } = new();
        public string Notes { get; set; } = "";
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;
    private readonly object _lock = new();

    public MachineMetaStore(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path), ProtocolJson.Options);
                if (loaded is not null)
                {
                    foreach (var (key, value) in loaded)
                    {
                        _entries[key] = value;
                    }
                }
            }
        }
        catch
        {
            // A malformed file starts empty rather than breaking the server.
        }
    }

    public Entry Get(string machineName)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(machineName, out var entry))
            {
                return new Entry { Favorite = entry.Favorite, Tags = entry.Tags.ToList(), Notes = entry.Notes };
            }

            return new Entry();
        }
    }

    public void Set(string machineName, bool? favorite, string[]? tags, string? notes)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(machineName, out var entry))
            {
                entry = new Entry();
                _entries[machineName] = entry;
            }

            if (favorite is bool favoriteValue)
            {
                entry.Favorite = favoriteValue;
            }

            if (tags is not null)
            {
                entry.Tags = tags
                    .Select(tag => tag.Trim())
                    .Where(tag => tag.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (notes is not null)
            {
                entry.Notes = notes;
            }

            try
            {
                File.WriteAllText(_path, JsonSerializer.Serialize(
                    _entries,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            }
            catch
            {
                // Persisting metadata is best effort.
            }
        }
    }
}
