using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Headless Argus server for Linux: accepts agents over TLS (and WebSocket) and
/// serves the responsive web dashboard used from a desktop browser or a phone.
/// </summary>
internal static class Program
{
    /// <summary>Remembers hello nonces for a few minutes so a captured Hello cannot be replayed.</summary>
    private static readonly ConcurrentDictionary<string, long> SeenNonces = new();

    public static async Task<int> Main(string[] args)
    {
        if (args.Any(argument => argument is "--help" or "-h" or "/?"))
        {
            Console.WriteLine("""
Argus server - Linux / web edition

Usage: argus-server [options]

  --port N             TLS port for the agents (default 4444)
  --web-port N         HTTP port of the dashboard (default 8080)
  --web-bind MODE      "any" (default) or "localhost"
  --psk KEY            pre-shared key required from the agents
  --access-key KEY     dashboard access key (a random one is generated otherwise)
  --agent-binary PATH  agent executable included in Linux packages
  --agent-binary-win PATH  Windows agent executable included in Windows packages
  --tls13-only         only accept TLS 1.3
  --require-approval   new agents stay in quarantine until approved in the dashboard
  --no-unified-port    disable the web dashboard on the agent port
  --version            print the version
  --help               this text

Configuration is read from server.json (ARGUS_CONFIG_DIR or the executable folder).
""");
            return 0;
        }

        if (args.Any(argument => argument == "--version"))
        {
            Console.WriteLine("Argus server " + Versions.Agent + " (linux/web edition)");
            return 0;
        }

        var config = ServerConfig.Load();
        ApplyArguments(config, args);

        var configDirectory = Path.GetDirectoryName(ServerConfig.ConfigPath) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(configDirectory);
        Environment.SetEnvironmentVariable("ARGUS_CONFIG_DIR", configDirectory);

        var certificate = Certificates.LoadOrCreate(Path.Combine(configDirectory, "server.pfx"));
        var fingerprint = Certificates.Fingerprint(certificate);
        AuditLog.SyslogServer = config.SyslogServer;

        // A broken audit chain means the log was edited outside the server: say so loudly.
        var (auditOk, auditMessage) = AuditLog.Verify();
        if (!auditOk)
        {
            Console.Error.WriteLine($"WARNING: audit log verification failed - {auditMessage}");
            AuditLog.Write("server.auditBroken", auditMessage);
        }

        AuditLog.ApplyRetention(config.AuditRetentionDays);
        if (config.AuditRotateMb > 0)
        {
            AuditLog.RotateBytes = config.AuditRotateMb * 1024L * 1024;
        }
        AuditLog.Write("server.start", $"v{Versions.Agent} port {config.Port} web {config.WebPort}");
        // Re-check every 6 hours: an edit while the server runs is caught too.
        using var auditTimer = new Timer(
            _ =>
            {
                var (ok, message) = AuditLog.Verify();
                if (!ok)
                {
                    AuditLog.Write("server.auditBroken", message);
                }
            },
            null,
            TimeSpan.FromHours(6),
            TimeSpan.FromHours(6));

        if (config.WebAccessKeyHash is null)
        {
            var key = GenerateAccessKey();
            config.WebAccessKeyHash = ServerConfig.HashPassword(key);
            config.Save();
            Console.WriteLine("==============================================================");
            Console.WriteLine("  Dashboard access key (shown once): " + key);
            Console.WriteLine("  Only its hash is stored in server.json. Delete the field");
            Console.WriteLine("  to generate a new one.");
            Console.WriteLine("==============================================================");
        }

        // Client certificate authority (mTLS with an internal CA).
        X509Certificate2? authority = null;
        var authorityPath = Path.Combine(configDirectory, "client-ca.pfx");
        if (config.UseClientCa || File.Exists(authorityPath))
        {
            authority = LoadOrCreateAuthority(authorityPath);
        }

        Func<X509Certificate2, bool>? clientValidator = null;
        if (authority is not null || config.AllowedClientFingerprints.Count > 0)
        {
            var allowedClients = config.AllowedClientFingerprints.ToArray();
            var revokedClients = config.RevokedClientFingerprints.ToArray();
            var ca = authority;
            clientValidator = certificate2 =>
            {
                if (certificate2.NotAfter < DateTime.Now)
                {
                    Console.WriteLine($"[!] Client certificate expired on {certificate2.NotAfter:yyyy-MM-dd} - rejected.");
                    return false;
                }

                var clientFingerprint = Certificates.Fingerprint(certificate2);
                if (revokedClients.Any(revoked => string.Equals(revoked, clientFingerprint, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                if (ca is not null && Certificates.ChainsTo(certificate2, ca))
                {
                    return true;
                }

                return allowedClients.Any(allowed => string.Equals(allowed, clientFingerprint, StringComparison.OrdinalIgnoreCase));
            };
        }

        var metaStore = new MachineMetaStore(Path.Combine(configDirectory, "machines.json"));
        var registry = new MachineRegistry(metaStore);
        if (!string.IsNullOrWhiteSpace(config.HaWebhookUrl))
        {
            var haWebhookUrl = config.HaWebhookUrl;
            registry.MachinesChanged += () => _ = PushHaEventAsync(haWebhookUrl, registry);
        }

        // Agent executable shipped in generated deployment packages.
        var agentBinary = config.AgentBinaryPath;
        if (string.IsNullOrWhiteSpace(agentBinary) || !File.Exists(agentBinary))
        {
            agentBinary = new[]
                {
                    Path.Combine(AppContext.BaseDirectory, "argus-agent"),
                    Path.Combine(AppContext.BaseDirectory, "argus-agent.exe"),
                    Path.Combine(AppContext.BaseDirectory, "agent", "argus-agent")
                }
                .FirstOrDefault(File.Exists);
        }

        // Windows agent executable for Windows packages.
        var windowsAgentBinary = config.WindowsAgentBinaryPath;
        if (string.IsNullOrWhiteSpace(windowsAgentBinary) || !File.Exists(windowsAgentBinary))
        {
            windowsAgentBinary = new[]
                {
                    Path.Combine(AppContext.BaseDirectory, "RemoteAdmin.Client.exe"),
                    Path.Combine(AppContext.BaseDirectory, "agent-windows", "RemoteAdmin.Client.exe")
                }
                .FirstOrDefault(File.Exists);
        }

        await using var listener = new AgentListener(
            certificate,
            hello =>
            {
                if (config.StrictVersions && !string.Equals(hello.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[!] Agent {hello.Name} rejected: version {hello.Version} (expected {Versions.Agent}).");
                    return false;
                }

                if (!AcceptNonce(hello.Nonce))
                {
                    Console.WriteLine($"[!] Agent {hello.Name} rejected: replayed nonce.");
                    return false;
                }

                return PskMatches(config.Psk, hello.Psk);
            },
            clientValidator);
        listener.Tls13Only = config.Tls13Only;
        listener.AllowedNetworks = config.AllowedAgentNetworks;
        if (config.AgentAttemptsPerMinute > 0)
        {
            listener.MaxAttemptsPerMinute = config.AgentAttemptsPerMinute;
        }

        if (config.AgentBanMinutes > 0)
        {
            listener.BanMilliseconds = config.AgentBanMinutes * 60_000L;
        }

        if (config.AgentHandshakeSeconds > 0)
        {
            listener.HandshakeTimeout = TimeSpan.FromSeconds(config.AgentHandshakeSeconds);
        }

        if (config.AgentMaxPerAddress > 0)
        {
            listener.MaxConcurrentPerAddress = config.AgentMaxPerAddress;
        }
        // One public port for everything: browsers (ALPN http/1.1) are relayed to the web dashboard.
        // Agents are still validated (mTLS) after ALPN routing, so this also works with client certificates.
        var unifiedPort = config.UnifiedPort;
        if (unifiedPort)
        {
            listener.HttpProxyPort = config.WebPort;
        }
        listener.AgentConnected += connection =>
        {
            var machine = registry.OnAgentConnected(connection);
            machine.Pending = config.RequireApproval
                              && !config.ApprovedAgents.Contains(machine.Hello.Name, StringComparer.OrdinalIgnoreCase);
            if (machine.Pending)
            {
                AuditLog.Write("agent.quarantined", $"{machine.Hello.Name} ({connection.RemoteAddress})");
            }

            var previousAddresses = KnownAddressStore.Add(machine.Hello.Name, connection.RemoteAddress);
            if (previousAddresses.Length > 0)
            {
                AuditLog.Write(
                    "agent.newAddress",
                    $"{machine.Hello.Name}: {connection.RemoteAddress} (previously {string.Join(", ", previousAddresses)})");
            }
        };
        listener.HandshakeFailed += message =>
        {
            Console.WriteLine("[!] " + message);
            AuditLog.Write("agent.handshakeFailed", message);
        };

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options =>
        {
            // Do not advertise the server, and keep slow clients from holding sockets.
            options.AddServerHeader = false;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(2);
            // Bounds against resource exhaustion (slowloris, huge headers, stream floods).
            options.Limits.MaxConcurrentConnections = 512;
            options.Limits.MaxConcurrentUpgradedConnections = 128;
            options.Limits.MinRequestBodyDataRate = new Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate(bytesPerSecond: 240, gracePeriod: TimeSpan.FromSeconds(5));
            options.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
            options.Limits.MaxRequestLineSize = 8 * 1024;
        });
        var bindAddress = config.WebBind is "any" or "0.0.0.0" or "::" ? "0.0.0.0" : "localhost";
        builder.WebHost.UseUrls($"http://{bindAddress}:{config.WebPort}");

        var app = builder.Build();

        // Security headers for every response: no framing, no sniffing, no inline scripts.
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            headers["X-XSS-Protection"] = "0";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["X-Permitted-Cross-Domain-Policies"] = "none";
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                headers.CacheControl = "no-store";
            }
            headers["Content-Security-Policy"] =
                "default-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; "
                + "style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self' ws: wss:; "
                + "frame-ancestors 'none'";
            if (context.Request.IsHttps)
            {
                headers["Strict-Transport-Security"] =
                    $"max-age={(config.HstsMaxAgeDays > 0 ? config.HstsMaxAgeDays : 365) * 86_400}";
            }

            await next();
        });
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(config.WebSocketKeepAliveSeconds > 0 ? config.WebSocketKeepAliveSeconds : 30)
        });

        // Assets must always revalidate, otherwise a browser keeps an old app.js for hours.
        static void NoCache(StaticFileResponseContext context) =>
            context.Context.Response.Headers.CacheControl = "no-cache";

        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = NoCache });

        // The mobile launcher ships next to the server (mobile/ copied at install time).
        var mobileDirectory = Path.Combine(AppContext.BaseDirectory, "mobile");
        if (Directory.Exists(mobileDirectory))
        {
            var mobileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(mobileDirectory);
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = mobileProvider,
                RequestPath = "/mobile"
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = mobileProvider,
                RequestPath = "/mobile",
                OnPrepareResponse = NoCache
            });
        }

        WebApi.Map(app, config, registry, certificate, authority, agentBinary, windowsAgentBinary, metaStore);

        // Agent over WebSocket, for HTTP tunnels (ngrok, Cloudflare…).
        app.Map("/agent-ws", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }

            var socket = await context.WebSockets.AcceptWebSocketAsync();
            AgentConnection? connection = null;
            try
            {
                connection = await listener.AcceptWebSocketAsync(
                    socket,
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    context.RequestAborted);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Closed += _ => closed.TrySetResult();
                if (connection.IsClosed)
                {
                    closed.TrySetResult();
                }

                try
                {
                    await closed.Task.WaitAsync(context.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    // The tunnel closed.
                }
            }
            catch (Exception exception)
            {
                Console.WriteLine("[!] agent-ws: " + exception.Message);
            }
            finally
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
                else
                {
                    try
                    {
                        await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.ProtocolError, "handshake failed", CancellationToken.None);
                    }
                    catch
                    {
                        // Already closed.
                    }
                }
            }
        });

        if (config.AutoStart)
        {
            listener.Start(config.Port);
        }

        Console.WriteLine();
        Console.WriteLine("  Argus server - Linux edition");
        Console.WriteLine("  -----------------------------");
        Console.WriteLine($"  Agents      : tls://0.0.0.0:{config.Port}  (+ http://<host>:{config.WebPort}/agent-ws)");
        Console.WriteLine($"  Dashboard   : http://{bindAddress}:{config.WebPort}/");
        if (unifiedPort)
        {
            Console.WriteLine($"  Same port   : https://<host>:{config.Port}/  (dashboard over TLS, self-signed)");
        }
        Console.WriteLine($"  Fingerprint : {fingerprint}");
        Console.WriteLine($"  PSK         : {(string.IsNullOrEmpty(config.Psk) ? "not set" : "set")}");
        Console.WriteLine($"  mTLS        : {(clientValidator is null ? "off" : "on")}");
        Console.WriteLine($"  Config dir  : {configDirectory}");
        Console.WriteLine();

        await app.RunAsync();
        return 0;
    }

    private static void ApplyArguments(ServerConfig config, string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var port):
                    config.Port = port;
                    i++;
                    break;
                case "--web-port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var webPort):
                    config.WebPort = webPort;
                    i++;
                    break;
                case "--web-bind" when i + 1 < args.Length:
                    config.WebBind = args[++i];
                    break;
                case "--psk" when i + 1 < args.Length:
                    config.Psk = args[++i];
                    break;
                case "--access-key" when i + 1 < args.Length:
                    config.WebAccessKeyHash = ServerConfig.HashPassword(args[++i]);
                    break;
                case "--agent-binary" when i + 1 < args.Length:
                    config.AgentBinaryPath = args[++i];
                    break;
                case "--agent-binary-win" when i + 1 < args.Length:
                    config.WindowsAgentBinaryPath = args[++i];
                    break;
                case "--tls13-only":
                    config.Tls13Only = true;
                    break;
                case "--no-unified-port":
                    config.UnifiedPort = false;
                    break;
                case "--require-approval":
                    config.RequireApproval = true;
                    break;
            }
        }
    }

    private static string GenerateAccessKey()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(24);
        return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray());
    }

    private static bool AcceptNonce(string nonce)
    {
        if (string.IsNullOrEmpty(nonce))
        {
            return true; // older agents do not send one
        }

        var now = Environment.TickCount64;
        foreach (var entry in SeenNonces)
        {
            if (now - entry.Value > 600_000)
            {
                SeenNonces.TryRemove(entry.Key, out _);
            }
        }

        return SeenNonces.TryAdd(nonce, now);
    }

    private static bool PskMatches(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return true;
        }

        if (provided is null)
        {
            return false;
        }

        var expectedBytes = System.Text.Encoding.UTF8.GetBytes(expected);
        var providedBytes = System.Text.Encoding.UTF8.GetBytes(provided);
        try
        {
            return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
        }
        finally
        {
            // Do not leave the secret in memory longer than needed.
            CryptographicOperations.ZeroMemory(expectedBytes);
            CryptographicOperations.ZeroMemory(providedBytes);
        }
    }

    /// <summary>Loads the internal client CA, creating it on first use.</summary>
    /// <summary>Pushes a Home Assistant webhook event when agents connect or leave (best effort).</summary>
    private static async Task PushHaEventAsync(string url, MachineRegistry registry)
    {
        try
        {
            var machines = registry.Machines.Select(machine => new
            {
                name = machine.Hello.Name,
                online = !machine.Connection.IsClosed,
                os = machine.Hello.Os
            }).ToArray();
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                @event = "argus.machines",
                online = machines.Count(machine => machine.online),
                total = machines.Length,
                machines
            });
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            await http.PostAsync(
                url,
                new StringContent(payload, System.Text.Encoding.UTF8, "application/json"));
        }
        catch
        {
            // HA is best effort: never block agent handling on the webhook.
        }
    }

    private static X509Certificate2 LoadOrCreateAuthority(string path)    {
        if (File.Exists(path))
        {
            return new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
        }

        var authority = Certificates.CreateCertificateAuthority();
        File.WriteAllBytes(path, authority.Export(X509ContentType.Pfx));
        Console.WriteLine($"[*] Client CA created: {path}");
        return authority;
    }
}
