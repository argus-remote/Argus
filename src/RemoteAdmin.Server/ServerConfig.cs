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

    /// <summary>Restart the server elevated (UAC) at startup so administrative actions are available.</summary>
    public bool RunAsAdmin { get; set; }

    /// <summary>Decoy TCP port that logs connection attempts (0 = disabled).</summary>
    public int HoneypotPort { get; set; }

    /// <summary>Maximum simultaneously connected agents (0 = unlimited).</summary>
    public int MaxConnections { get; set; }

    /// <summary>Maximum simultaneous connections per agent machine (0 = unlimited).</summary>
    public int MaxConnectionsPerAgent { get; set; }

    /// <summary>UI scale factor (1 = normal, 1.25 = larger text and controls).</summary>
    public double UiScale { get; set; } = 1;

    /// <summary>Touch mode: bigger controls for tablets.</summary>
    public bool TouchMode { get; set; }

    /// <summary>HTTPS port of the browser dashboard (0 = disabled).</summary>
    public int WebPort { get; set; }

    /// <summary>SHA-256 of the browser dashboard access key (falls back to the dashboard password).</summary>
    public string? WebAccessKeyHash { get; set; }

    /// <summary>Slack signing secret for the slash-command endpoint (empty = disabled).</summary>
    public string SlackSigningSecret { get; set; } = "";

    /// <summary>Folder of the deployed agent package used as a template by the web builder.</summary>
    public string? AgentPackagePath { get; set; }

    /// <summary>Suppress tray balloon notifications.</summary>
    public bool SilentNotifications { get; set; }

    /// <summary>Telegram bot token for push alerts (empty = disabled).</summary>
    public string TelegramBotToken { get; set; } = "";

    /// <summary>Telegram chat id that receives the alerts.</summary>
    public string TelegramChatId { get; set; } = "";

    /// <summary>S3 endpoint for captures and exports (empty = disabled).</summary>
    public string S3Endpoint { get; set; } = "";

    /// <summary>Standby folder receiving the replicated state (empty = HA replication disabled).</summary>
    public string ReplicaFolder { get; set; } = "";

    /// <summary>Seconds between two state replications (default 5 min).</summary>
    public int ReplicaIntervalSeconds { get; set; } = 300;

    public string S3Region { get; set; } = "us-east-1";

    public string S3Bucket { get; set; } = "";

    public string S3AccessKey { get; set; } = "";

    public string S3SecretKey { get; set; } = "";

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

    /// <summary>Constant-time comparison of a candidate hash with a stored one (no timing oracle).</summary>
    public static bool HashMatches(string candidateHash, string? storedHash)
    {
        if (string.IsNullOrEmpty(storedHash))
        {
            return false;
        }

        try
        {
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(candidateHash),
                Convert.FromHexString(storedHash));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// SHA-256 fingerprints of client certificates allowed to connect (mTLS).
    /// Empty means client certificates are not required (legacy PSK-only mode).
    /// </summary>
    public List<string> AllowedClientFingerprints { get; set; } = new();

    /// <summary>New agents must be approved once before they are accepted.</summary>
    public bool RequireApproval { get; set; }

    /// <summary>Agent names already approved (approval mode remembers them across restarts).</summary>
    public List<string> ApprovedAgents { get; set; } = new();

    /// <summary>CIDR allow-list for agent connections (empty = every address); e.g. "10.0.0.0/8".</summary>
    public List<string> AllowedAgentNetworks { get; set; } = new();

    /// <summary>Days before the rotated audit archive (audit.log.1) is deleted; 0 keeps it forever.</summary>
    public int AuditRetentionDays { get; set; }

    /// <summary>Connection attempts per address per minute before the address is banned (0 = default 20).</summary>
    public int AgentAttemptsPerMinute { get; set; }

    /// <summary>Ban duration in minutes after a flood (0 = default 15).</summary>
    public int AgentBanMinutes { get; set; }

    /// <summary>Handshake timeout in seconds (0 = default 15).</summary>
    public int AgentHandshakeSeconds { get; set; }

    /// <summary>Simultaneous connections accepted from one address (0 = default 20).</summary>
    public int AgentMaxPerAddress { get; set; }

    /// <summary>Audit log rotation size in MB (0 = default 5).</summary>
    public int AuditRotateMb { get; set; }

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
