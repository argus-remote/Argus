using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Settings loaded from client.json next to the executable, overridable from the command line.</summary>
internal sealed class AgentConfig
{
    private const int DefaultPort = 4444;

    public string ServerHost { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = DefaultPort;

    /// <summary>Optional failover list such as ["10.0.0.5:4444", "[2a01:...:4733]:4444"].</summary>
    public string[] Hosts { get; set; } = Array.Empty<string>();

    public int ReconnectDelayMs { get; set; } = 5000;

    public string? PinnedFingerprint { get; set; }
    public string? Psk { get; set; }

    /// <summary>DPAPI-protected PSK (written by the agent itself on the target machine).</summary>
    public string? PskProtected { get; set; }
    public string Name { get; set; } = Environment.MachineName;

    /// <summary>Optional named mutex that keeps a single agent instance running.</summary>
    public string? Mutex { get; set; }

    /// <summary>Client certificate (mTLS) presented to the server; defaults to client.pfx next to the executable.</summary>
    public string? ClientCertificate { get; set; }

    /// <summary>Force IPv6 for every connection (no IPv4 fallback).</summary>
    public bool Ipv6Only { get; set; }

    /// <summary>Guest mode: only read-only system information commands are accepted.</summary>
    public bool GuestMode { get; set; }

    /// <summary>Skips the on-screen authorization prompt before remote control (unattended mode).</summary>
    public bool AutoConsentControl { get; set; }

    /// <summary>Try the server addresses in random order instead of the configured order.</summary>
    public bool ShuffleHosts { get; set; }

    /// <summary>Optional memory limit of the agent process in MB (job object, 0 = none).</summary>
    public int MaxMemoryMb { get; set; }

    /// <summary>Write the agent console output to agent.log (rotated at 5 MB).</summary>
    public bool LogToFile { get; set; }

    /// <summary>Write every protocol frame (kind, command, size) to trace.log.</summary>
    public bool Trace { get; set; }

    /// <summary>Uninstall after this many days (temporary deployment, 0 = never).</summary>
    public int ExpiresAfterDays { get; set; }

    /// <summary>Optional outbound HTTP proxy (http://host:port, optional user:password).</summary>
    public string? Proxy { get; set; }

    /// <summary>Only accept TLS 1.3 (all agents must support it).</summary>
    public bool Tls13Only { get; set; }

    /// <summary>
    /// Trust any certificate valid for the OS trust store instead of pinning the exact
    /// server certificate. Needed behind TLS-terminating tunnels (ngrok, Cloudflare…).
    /// </summary>
    public bool TrustSystemCertificates { get; set; }

    /// <summary>Optional process priority (Normal, BelowNormal, Idle…).</summary>
    public string? Priority { get; set; }

    /// <summary>Optional DNS-over-HTTPS endpoint (e.g. https://cloudflare-dns.com/dns-query).</summary>
    public string? DohServer { get; set; }

    private static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "client.json");

    /// <summary>client.json embedded at build time (AgentEmbeddedConfig MSBuild property), if any.</summary>
    private static string? ReadEmbeddedConfig()
    {
        try
        {
            using var stream = typeof(AgentConfig).Assembly.GetManifestResourceStream("client.json");
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Loads the client certificate if one is deployed; null keeps the legacy PSK-only mode.</summary>
    public X509Certificate2? LoadClientCertificate()
    {
        var path = string.IsNullOrWhiteSpace(ClientCertificate)
            ? Path.Combine(AppContext.BaseDirectory, "client.pfx")
            : ClientCertificate;
        if (!File.Exists(path))
        {
            return null;
        }

        return new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
    }

    public (string Host, int Port)[] GetEndpoints()
    {
        var endpoints = new List<(string Host, int Port)>();
        foreach (var entry in Hosts ?? Array.Empty<string>())
        {
            if (entry.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
                || entry.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(entry, UriKind.Absolute, out var uri))
                {
                    endpoints.Add((entry, uri.Port));
                }

                continue;
            }

            if (TryParseEndpoint(entry, out var host, out var port))
            {
                endpoints.Add((host, port));
            }
        }

        if (endpoints.Count == 0 && !string.IsNullOrWhiteSpace(ServerHost))
        {
            endpoints.Add((ServerHost, ServerPort));
        }
        return endpoints.ToArray();
    }

    /// <summary>Accepts host, host:port, [ipv6], [ipv6]:port or a bare IPv6 literal.</summary>
    public static bool TryParseEndpoint(string value, out string host, out int port) =>
        EndpointParser.TryParse(value, out host, out port);

    public static AgentConfig Load(string[] args)
    {
        var config = new AgentConfig();
        var json = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : ReadEmbeddedConfig();
        if (json is not null)
        {
            try
            {
                config = JsonSerializer.Deserialize<AgentConfig>(json, ProtocolJson.Options)
                         ?? new AgentConfig();
            }
            catch (Exception exception)
            {
                Console.WriteLine($"[!] Could not read client.json: {exception.Message}");
            }
        }

        if (!string.IsNullOrEmpty(config.PskProtected) && string.IsNullOrEmpty(config.Psk))
        {
            config.Psk = Unprotect(config.PskProtected);
        }

        for (var i = 0; i < args.Length; i++)        {
            switch (args[i])
            {
                case "--server" when i + 1 < args.Length:
                {
                    var server = args[++i];
                    if (server.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
                        || server.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                    {
                        config.ServerHost = server;
                        config.ServerPort = 0;
                        config.Hosts = Array.Empty<string>();
                    }
                    else if (TryParseEndpoint(server, out var host, out var port))
                    {
                        config.ServerHost = host;
                        config.ServerPort = port;
                        config.Hosts = Array.Empty<string>();
                    }

                    break;
                }

                case "--fingerprint" when i + 1 < args.Length:
                    config.PinnedFingerprint = args[++i];
                    break;

                case "--psk" when i + 1 < args.Length:
                    config.Psk = args[++i];
                    break;

                case "--name" when i + 1 < args.Length:
                    config.Name = args[++i];
                    break;

                case "--mutex" when i + 1 < args.Length:
                    config.Mutex = args[++i];
                    break;

                case "--client-cert" when i + 1 < args.Length:
                    config.ClientCertificate = args[++i];
                    break;

                case "--ipv6-only":
                    config.Ipv6Only = true;
                    break;

                case "--guest":
                    config.GuestMode = true;
                    break;

                case "--shuffle-hosts":
                    config.ShuffleHosts = true;
                    break;

                case "--trace":
                    config.Trace = true;
                    break;

                case "--trust-system-certs":
                    config.TrustSystemCertificates = true;
                    break;

                case "--priority" when i + 1 < args.Length:
                    config.Priority = args[++i];
                    break;

                case "--proxy" when i + 1 < args.Length:
                    config.Proxy = args[++i];
                    break;

                case "--doh" when i + 1 < args.Length:
                    config.DohServer = args[++i];
                    break;

                case "--reconnect-delay" when i + 1 < args.Length && int.TryParse(args[i + 1], out var delay):
                    config.ReconnectDelayMs = delay;
                    i++;
                    break;
            }
        }

        return config;
    }

    public void Save()
    {
        try
        {
            // Never persist the plaintext PSK: keep only its DPAPI-protected form.
            var plain = Psk;
            try
            {
                if (!string.IsNullOrEmpty(plain))
                {
                    PskProtected = Protect(plain);
                }

                Psk = null;
                var json = JsonSerializer.Serialize(this, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                File.WriteAllText(ConfigPath, json);
            }
            finally
            {
                Psk = plain;
            }
        }
        catch
        {
            // Saving the pin is best effort.
        }
    }

    /// <summary>Replaces the plaintext PSK in client.json with a DPAPI-protected value (current user).</summary>
    public void ProtectSecrets()
    {
        if (string.IsNullOrEmpty(Psk) || !File.Exists(ConfigPath))
        {
            return;
        }

        try
        {
            var text = File.ReadAllText(ConfigPath);
            if (!text.Contains("\"psk\"", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var protectedValue = Protect(Psk);
            if (Unprotect(protectedValue) != Psk)
            {
                return; // never rewrite if the round trip fails
            }

            var node = System.Text.Json.Nodes.JsonNode.Parse(text)?.AsObject();
            if (node is null)
            {
                return;
            }

            node.Remove("psk");
            node["pskProtected"] = protectedValue;
            File.WriteAllText(ConfigPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Protection is best effort.
        }
    }

    private static string Protect(string value) =>
        Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
            System.Text.Encoding.UTF8.GetBytes(value),
            null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser));

    private static string? Unprotect(string value)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(
                Convert.FromBase64String(value),
                null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null;
        }
    }
}
