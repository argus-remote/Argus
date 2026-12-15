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
                ? new ClientMeta { Note = meta.Note, Tag = meta.Tag, Color = meta.Color, Favorite = meta.Favorite }
                : new ClientMeta();
        }
    }

    public static void Set(string machine, string note, string tag, string color = "", bool favorite = false)
    {
        lock (Entries)
        {
            if (note.Length == 0 && tag.Length == 0 && color.Length == 0 && !favorite)
            {
                Entries.Remove(machine);
            }
            else
            {
                Entries[machine] = new ClientMeta { Note = note, Tag = tag, Color = color, Favorite = favorite };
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
