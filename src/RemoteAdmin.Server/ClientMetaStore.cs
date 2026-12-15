using System.Text.Json;

namespace RemoteAdmin.Server;

/// <summary>Free-form note and tag attached to one machine, kept next to server.json.</summary>
internal sealed class ClientMeta
{
    public string Note { get; set; } = "";

    public string Tag { get; set; } = "";

    /// <summary>Optional HTML color (e.g. "#1E90FF") shown for this machine.</summary>
    public string Color { get; set; } = "";

    public bool Favorite { get; set; }

    /// <summary>Persisted whiteboard strokes (JSON) for this machine.</summary>
    public string Annotation { get; set; } = "";

    /// <summary>Warn when a drive has less free space than this percentage (0 = no alert).</summary>
    public int DiskAlertPercent { get; set; } = 10;
}

internal static class ClientMetaStore
{
    private static readonly Dictionary<string, ClientMeta> Entries = Load();

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "client-meta.json");

    private static Dictionary<string, ClientMeta> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<Dictionary<string, ClientMeta>>(File.ReadAllText(FilePath))
                       ?? new Dictionary<string, ClientMeta>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // Malformed file: start empty.
        }

        return new Dictionary<string, ClientMeta>(StringComparer.OrdinalIgnoreCase);
    }

    public static ClientMeta Get(string machine)
    {
        lock (Entries)
        {
            return Entries.TryGetValue(machine, out var meta)
                ? new ClientMeta { Note = meta.Note, Tag = meta.Tag, Color = meta.Color, Favorite = meta.Favorite, DiskAlertPercent = meta.DiskAlertPercent }
                : new ClientMeta();
        }
    }

    public static void Set(string machine, ClientMeta meta)
    {
        lock (Entries)
        {
            if (meta.Note.Length == 0 && meta.Tag.Length == 0 && meta.Color.Length == 0 && !meta.Favorite && meta.DiskAlertPercent == 10)
            {
                Entries.Remove(machine);
            }
            else
            {
                Entries[machine] = meta;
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
    }
}
