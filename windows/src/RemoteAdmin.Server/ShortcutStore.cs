using System.Text.Json;

namespace RemoteAdmin.Server;

/// <summary>Keyboard shortcuts of the dashboard, persisted in shortcuts.json.</summary>
internal static class ShortcutStore
{
    public static readonly string[] Actions =
    {
        "refresh", "filter", "clearFilter", "palette", "lock", "help"
    };

    private static readonly Dictionary<string, Keys> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["refresh"] = Keys.F5,
        ["filter"] = Keys.Control | Keys.F,
        ["clearFilter"] = Keys.Escape,
        ["palette"] = Keys.Control | Keys.K,
        ["lock"] = Keys.Control | Keys.L,
        ["help"] = Keys.F1
    };

    private static Dictionary<string, Keys> _shortcuts = Load();

    public static IReadOnlyDictionary<string, Keys> All => _shortcuts;

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "shortcuts.json");

    public static Keys Get(string action) =>
        _shortcuts.TryGetValue(action, out var keys) ? keys : Defaults[action];

    private static Dictionary<string, Keys> Load()
    {
        var result = new Dictionary<string, Keys>(Defaults, StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(FilePath))
            {
                return result;
            }

            var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath));
            if (stored is null)
            {
                return result;
            }

            foreach (var (action, value) in stored)
            {
                if (Enum.TryParse<Keys>(value, out var keys))
                {
                    result[action] = keys;
                }
            }
        }
        catch
        {
            // Defaults on a malformed file.
        }

        return result;
    }

    public static void Update(Dictionary<string, Keys> shortcuts)
    {
        _shortcuts = new Dictionary<string, Keys>(shortcuts, StringComparer.OrdinalIgnoreCase);
        try
        {
            File.WriteAllText(
                FilePath,
                JsonSerializer.Serialize(
                    _shortcuts.ToDictionary(pair => pair.Key, pair => pair.Value.ToString()),
                    new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Saving is best effort.
        }
    }
}
