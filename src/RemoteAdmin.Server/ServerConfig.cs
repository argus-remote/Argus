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

    /// <summary>Reject agents whose version differs from the dashboard's version.</summary>
    public bool StrictVersions { get; set; }

    /// <summary>Validate client certificates against an internal CA (client-ca.pfx) instead of the fingerprint allow-list.</summary>
    public bool UseClientCa { get; set; }

    /// <summary>HTTP port accepting WebSocket agents (0 = disabled).</summary>
    public int HttpPort { get; set; }

    /// <summary>UI language: "en" (default) or "fr".</summary>
    public string Language { get; set; } = "en";

    /// <summary>Optional accent color (HTML, e.g. "#00A0D2") for the dashboard.</summary>
    public string? AccentColor { get; set; }

    /// <summary>Read-only role: destructive actions are blocked in the dashboard.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Decoy TCP port that logs connection attempts (0 = disabled).</summary>
    public int HoneypotPort { get; set; }

    /// <summary>SHA-256 (hex) of the dashboard password; null means no password.</summary>
    public string? DashboardPasswordHash { get; set; }

    /// <summary>Base32 TOTP secret for a second factor at dashboard startup; null disables 2FA.</summary>
    public string? DashboardTotpSecret { get; set; }

    /// <summary>Client certificate fingerprints rejected even when they chain to the CA.</summary>
    public List<string> RevokedClientFingerprints { get; set; } = new();

    public static string HashPassword(string password) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(password)));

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
