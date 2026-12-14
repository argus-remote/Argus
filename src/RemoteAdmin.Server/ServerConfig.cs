using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>Settings loaded from server.json next to the executable.</summary>
internal sealed class ServerConfig
{
    public int Port { get; set; } = 4444;

    /// <summary>Start listening automatically when the dashboard opens.</summary>
    public bool AutoStart { get; set; }

    /// <summary>Use the dark dashboard theme.</summary>
    public bool DarkTheme { get; set; }

    /// <summary>Open a client's dashboard tab automatically when it connects.</summary>
    public bool OpenOnConnect { get; set; }

    /// <summary>Launch the dashboard at Windows logon through a Startup folder shortcut.</summary>
    public bool StartWithWindows { get; set; }

    /// <summary>Optional pre-shared key; when set, clients must supply the same value.</summary>
    public string? Psk { get; set; }

    /// <summary>
    /// SHA-256 fingerprints of client certificates allowed to connect (mTLS).
    /// Empty means client certificates are not required (legacy PSK-only mode).
    /// </summary>
    public List<string> AllowedClientFingerprints { get; set; } = new();

    private static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "server.json");

    public static ServerConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                return JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(ConfigPath), ProtocolJson.Options)
                       ?? new ServerConfig();
            }
        }
        catch
        {
            // Fall back to defaults on a malformed file.
        }

        return new ServerConfig();
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(
                this,
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Saving settings is best effort.
        }
    }
}
