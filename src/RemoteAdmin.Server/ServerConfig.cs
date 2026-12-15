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

    /// <summary>Use the Windows apps theme instead of the dashboard's own dark/light choice.</summary>
    public bool FollowSystemTheme { get; set; }

    /// <summary>Optional accent color (HTML, e.g. "#00A0D2") for the dashboard.</summary>
    public string? AccentColor { get; set; }

    /// <summary>Read-only role: destructive actions are blocked in the dashboard.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Decoy TCP port that logs connection attempts (0 = disabled).</summary>
    public int HoneypotPort { get; set; }

    /// <summary>Suppress tray balloon notifications.</summary>
    public bool SilentNotifications { get; set; }

    /// <summary>Only accept TLS 1.3 (all agents must support it).</summary>
    public bool Tls13Only { get; set; }

    /// <summary>Tab strip position: 0 top, 1 bottom, 2 left, 3 right.</summary>
    public int TabPosition { get; set; }

    /// <summary>Compact density (smaller paddings and fonts), applied after a restart.</summary>
    public bool CompactUi { get; set; }

    /// <summary>Optional syslog collector (host or host:port); audit entries are also sent there.</summary>
    public string? SyslogServer { get; set; }

    /// <summary>SHA-256 (hex) of the dashboard password; null means no password.</summary>
    public string? DashboardPasswordHash { get; set; }

    /// <summary>Base32 TOTP secret for a second factor at dashboard startup; null disables 2FA.</summary>
    public string? DashboardTotpSecret { get; set; }

    /// <summary>SHA-256 hashes of single-use 2FA backup codes.</summary>
    public List<string> TotpBackupCodeHashes { get; set; } = new();

    /// <summary>SHA-256 of a single-use temporary access code (bypasses password/2FA once).</summary>
    public string? TemporaryAccessCodeHash { get; set; }

    /// <summary>Client certificate fingerprints rejected even when they chain to the CA.</summary>
    public List<string> RevokedClientFingerprints { get; set; } = new();

    /// <summary>Keeps the fingerprint history so a rotated certificate can be traced back.</summary>
    public List<string> CertificateHistory { get; set; } = new();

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
            if (File.Exists(ConfigPath))
            {
                File.Copy(ConfigPath, ConfigPath + ".bak", true);
            }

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
