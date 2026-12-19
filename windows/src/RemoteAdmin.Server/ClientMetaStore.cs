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

    /// <summary>Suppresses the tray notifications for this machine.</summary>
    public bool MuteNotifications { get; set; }

    /// <summary>How many times this machine connected, and when it was last seen.</summary>
    public int ConnectionCount { get; set; }

    public string LastSeen { get; set; } = "";

    /// <summary>Ticket state for this machine (empty, open, in progress, waiting, closed).</summary>
    public string TicketStatus { get; set; } = "";

    /// <summary>Persisted whiteboard strokes (JSON) for this machine.</summary>
    public string Annotation { get; set; } = "";

    /// <summary>Previous annotation snapshots (JSON), oldest first.</summary>
    public List<string> AnnotationHistory { get; set; } = new();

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
            return Entries.TryGetValue(machine, out var meta) ? Copy(meta) : new ClientMeta();
        }
    }

    /// <summary>Snapshot of every stored machine metadata (fleet views).</summary>
    public static (string Machine, ClientMeta Meta)[] List()
    {
        lock (Entries)
        {
            return Entries.Select(pair => (pair.Key, Copy(pair.Value))).ToArray();
        }
    }

    private static ClientMeta Copy(ClientMeta meta) => new()
    {
        Note = meta.Note,
        Tag = meta.Tag,
        Color = meta.Color,
        Favorite = meta.Favorite,
        MuteNotifications = meta.MuteNotifications,
        ConnectionCount = meta.ConnectionCount,
        LastSeen = meta.LastSeen,
        TicketStatus = meta.TicketStatus,
        Annotation = meta.Annotation,
        AnnotationHistory = new List<string>(meta.AnnotationHistory),
        DiskAlertPercent = meta.DiskAlertPercent
    };

    public static void Set(string machine, ClientMeta meta)    {
        lock (Entries)
        {
            if (meta.Note.Length == 0 && meta.Tag.Length == 0 && meta.Color.Length == 0 && !meta.Favorite && !meta.MuteNotifications && meta.ConnectionCount == 0 && meta.LastSeen.Length == 0 && meta.TicketStatus.Length == 0 && meta.Annotation.Length == 0 && meta.AnnotationHistory.Count == 0 && meta.DiskAlertPercent == 10)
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
