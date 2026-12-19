using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>Settings loaded from server.json next to the executable (Linux / web edition).</summary>
internal sealed class ServerConfig
{
    /// <summary>TLS port the agents connect to.</summary>
    public int Port { get; set; } = 4444;

    /// <summary>Start listening automatically when the server starts.</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>Optional pre-shared key; when set, clients must supply the same value.</summary>
    public string? Psk { get; set; }

    /// <summary>Reject agents whose version differs from the server's version.</summary>
    public bool StrictVersions { get; set; }

    /// <summary>Validate client certificates against an internal CA (client-ca.pfx) instead of the fingerprint allow-list.</summary>
    public bool UseClientCa { get; set; }

    /// <summary>Only accept TLS 1.3 (all agents must support it).</summary>
    public bool Tls13Only { get; set; }

    /// <summary>HTTP port of the web dashboard.</summary>
    public int WebPort { get; set; } = 8080;

    /// <summary>Interface the web dashboard binds to ("localhost" keeps it private, "any" exposes it).</summary>
    public string WebBind { get; set; } = "any";

    /// <summary>SHA-256 (hex) of the dashboard access key; null means no key (not recommended).</summary>
    public string? WebAccessKeyHash { get; set; }

    /// <summary>Base32 TOTP secret for a second factor at login; null disables 2FA.</summary>
    public string? DashboardTotpSecret { get; set; }

    /// <summary>Slack signing secret for the slash-command endpoint; empty disables the bot.</summary>
    public string SlackSigningSecret { get; set; } = "";

    /// <summary>Home Assistant webhook URL notified when agents connect or disconnect; empty disables it.</summary>
    public string HaWebhookUrl { get; set; } = "";

    /// <summary>New agents stay in quarantine (commands refused) until approved.</summary>
    public bool RequireApproval { get; set; }

    /// <summary>Agent names approved once; quarantine mode remembers them across restarts.</summary>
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

    /// <summary>WebSocket keep-alive interval in seconds (0 = default 30).</summary>
    public int WebSocketKeepAliveSeconds { get; set; }

    /// <summary>Lifetime of the sudo re-authentication, in minutes (0 = default 10, max 60).</summary>
    public int SudoMinutes { get; set; }

    /// <summary>Web dashboard auto-lock after this many idle minutes (0 = default 10).</summary>
    public int IdleLockMinutes { get; set; }

    /// <summary>Dashboard login/sudo attempts per address per minute (0 = default 10).</summary>
    public int WebLoginAttemptsPerMinute { get; set; }

    /// <summary>Slack bot requests per address per minute (0 = default 30).</summary>
    public int SlackAttemptsPerMinute { get; set; }

    /// <summary>HSTS max-age in days for HTTPS responses (0 = default 365).</summary>
    public int HstsMaxAgeDays { get; set; }

    /// <summary>Client certificate fingerprints rejected even when they chain to the CA.</summary>
    public List<string> RevokedClientFingerprints { get; set; } = new();

    /// <summary>SHA-256 fingerprints of client certificates allowed to connect (mTLS).</summary>
    public List<string> AllowedClientFingerprints { get; set; } = new();

    /// <summary>Optional syslog collector (host or host:port); audit entries are also sent there.</summary>
    public string? SyslogServer { get; set; }

    /// <summary>Session lifetime of the web dashboard cookie, in hours.</summary>
    public int SessionHours { get; set; } = 12;

    /// <summary>Also serve the web dashboard over TLS on the agent port (browsers are multiplexed by ALPN).</summary>
    public bool UnifiedPort { get; set; } = true;

    /// <summary>Read-only dashboard role: destructive commands are refused by the server.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Path of the agent executable included in generated deployment packages (empty = auto-detect).</summary>
    public string? AgentBinaryPath { get; set; }

    /// <summary>Path of the Windows agent executable for Windows deployment packages (empty = auto-detect).</summary>
    public string? WindowsAgentBinaryPath { get; set; }

    public static string HashPassword(string password) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(password)));

    public static string ConfigPath =>
        Path.Combine(Environment.GetEnvironmentVariable("ARGUS_CONFIG_DIR") ?? AppContext.BaseDirectory, "server.json");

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
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            var json = JsonSerializer.Serialize(
                this,
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(ConfigPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            // Saving settings is best effort.
        }
    }
}
