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
    public string Name { get; set; } = Environment.MachineName;

    /// <summary>Optional named mutex that keeps a single agent instance running.</summary>
    public string? Mutex { get; set; }

    /// <summary>Client certificate (mTLS) presented to the server; defaults to client.pfx next to the executable.</summary>
    public string? ClientCertificate { get; set; }

    private static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "client.json");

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
        if (File.Exists(ConfigPath))
        {
            try
            {
                config = JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(ConfigPath), ProtocolJson.Options)
                         ?? new AgentConfig();
            }
            catch (Exception exception)
            {
                Console.WriteLine($"[!] Could not read client.json: {exception.Message}");
            }
        }

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--server" when i + 1 < args.Length:
                    if (TryParseEndpoint(args[++i], out var host, out var port))
                    {
                        config.ServerHost = host;
                        config.ServerPort = port;
                        config.Hosts = Array.Empty<string>();
                    }

                    break;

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
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Saving the pin is best effort.
        }
    }
}
