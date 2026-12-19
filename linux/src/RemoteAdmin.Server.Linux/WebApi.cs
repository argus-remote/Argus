using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// HTTP + WebSocket API of the web dashboard: request/response commands, file
/// transfers, and the live multiplexed stream (screen, audio, shell) per machine.
/// </summary>
internal static class WebApi
{
    private const string SessionCookie = "argus_session";
    private const string SudoCookie = "argus_sudo";
    private const int SudoMinutes = 10;
    private static readonly ConcurrentDictionary<string, (int Count, long Window)> LoginAttempts = new();
    private static readonly ConcurrentDictionary<string, (int Count, long Window)> SlackAttempts = new();

    public sealed record LoginRequest(string? Key, string? Totp);
    public sealed record SudoRequest(string? Key, string? Totp);
    public sealed record CommandRequest(string Command, JsonElement? Payload);
    public sealed record MetaRequest(bool? Favorite, string[]? Tags, string? Notes);
    public sealed record WebDavRequest(string? Path);
    public sealed record SettingsRequest(
        string? Psk,
        string? AccessKey,
        string? CurrentKey,
        bool? ReadOnly,
        int? SessionHours,
        string? SyslogServer);

    public static void Map(
        WebApplication app,
        ServerConfig config,
        MachineRegistry registry,
        X509Certificate2 certificate,
        X509Certificate2? authority,
        string? agentBinaryPath,
        string? windowsAgentBinaryPath = null,
        MachineMetaStore? metaStore = null)
    {
        var certificateFingerprint = Certificates.Fingerprint(certificate);

        // ------------------------------------------------------------ Slack bot
        // Slash-command endpoint (no dashboard session): Slack signs the request with
        // the signing secret - v0 = HMAC-SHA256 over "v0:timestamp:body", 5-minute window.
        app.MapPost("/api/slack/command", async (HttpContext context) =>
        {
            if (config.SlackSigningSecret.Length == 0)
            {
                return Results.NotFound(new { error = "slack command endpoint disabled" });
            }

            if (IsSlackRateLimited(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", config))
            {
                AuditLog.Write("web.slackRateLimited", context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
                return Results.StatusCode(429);
            }

            var timestamp = context.Request.Headers["X-Slack-Request-Timestamp"].ToString();
            var signature = context.Request.Headers["X-Slack-Signature"].ToString();
            if (!long.TryParse(timestamp, out var timestampValue)
                || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestampValue) > 300)
            {
                return Results.Json(new { error = "stale request" }, statusCode: 401);
            }

            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            var expected = "v0=" + Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(config.SlackSigningSecret),
                Encoding.UTF8.GetBytes($"v0:{timestamp}:{body}"))).ToLowerInvariant();
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(expected),
                    Encoding.ASCII.GetBytes(signature)))
            {
                return Results.Json(new { error = "invalid signature" }, statusCode: 401);
            }

            var fields = body
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(
                    parts => Uri.UnescapeDataString(parts[0]),
                    parts => Uri.UnescapeDataString(parts[1].Replace('+', ' ')),
                    StringComparer.OrdinalIgnoreCase);
            var text = fields.TryGetValue("text", out var commandText) ? commandText.Trim() : "";
            string reply;
            try
            {
                reply = await RunSlackCommandAsync(registry, config, text, context.RequestAborted);
            }
            catch (Exception exception)
            {
                reply = "error: " + exception.Message;
            }

            AuditLog.Write("web.slack", text.Length > 120 ? text[..120] : text);
            return Results.Json(new { response_type = "ephemeral", text = reply });
        });

        // ------------------------------------------------------------ authentication
        app.MapPost("/api/login", (HttpContext context, LoginRequest request) =>
        {
            var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            if (IsLoginRateLimited(address, config))
            {
                return Results.StatusCode(429);
            }

            if (!KeyMatches(config.WebAccessKeyHash, request.Key))
            {
                AuditLog.Write("web.loginFailed", address);
                return Results.Json(new { ok = false, error = "Invalid access key." }, statusCode: 401);
            }

            if (config.DashboardTotpSecret is { Length: > 0 } secret && !Totp.Validate(secret, request.Totp ?? ""))
            {
                AuditLog.Write("web.totpFailed", address);
                return Results.Json(new { ok = false, error = "Invalid 2FA code.", needTotp = true }, statusCode: 401);
            }

            var expiry = DateTimeOffset.UtcNow.AddHours(Math.Clamp(config.SessionHours, 1, 720)).ToUnixTimeSeconds();
            var signature = Sign(config.WebAccessKeyHash ?? "", expiry);
            context.Response.Cookies.Append(SessionCookie, $"{expiry}.{signature}", new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = context.Request.IsHttps,
                MaxAge = TimeSpan.FromHours(Math.Clamp(config.SessionHours, 1, 720))
            });
            AuditLog.Write("web.login", address);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/logout", (HttpContext context) =>
        {
            context.Response.Cookies.Delete(SessionCookie);
            context.Response.Cookies.Delete(SudoCookie);
            return Results.Json(new { ok = true });
        });

        // Re-authentication ("sudo mode") for destructive actions: a short-lived signed
        // cookie, valid SudoMinutes, refreshed by proving the access key (+ TOTP).
        app.MapPost("/api/sudo", (HttpContext context, SudoRequest request) =>
        {
            var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            if (IsLoginRateLimited(address, config))
            {
                return Results.StatusCode(429);
            }

            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            if (!KeyMatches(config.WebAccessKeyHash, request.Key))
            {
                AuditLog.Write("web.sudoFailed", address);
                return Results.Json(new { ok = false, error = "Invalid access key." }, statusCode: 401);
            }

            if (config.DashboardTotpSecret is { Length: > 0 } secret && !Totp.Validate(secret, request.Totp ?? ""))
            {
                AuditLog.Write("web.sudoTotpFailed", address);
                return Results.Json(new { ok = false, error = "Invalid 2FA code.", needTotp = true }, statusCode: 401);
            }

            var sudoMinutes = config.SudoMinutes > 0 ? Math.Clamp(config.SudoMinutes, 1, 60) : SudoMinutes;
            var expiry = DateTimeOffset.UtcNow.AddMinutes(sudoMinutes).ToUnixTimeSeconds();
            context.Response.Cookies.Append(SudoCookie, $"{expiry}.{Sign(config.WebAccessKeyHash ?? "", expiry)}", new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = context.Request.IsHttps,
                MaxAge = TimeSpan.FromMinutes(sudoMinutes)
            });
            AuditLog.Write("web.sudo", address);
            return Results.Json(new { ok = true, minutes = sudoMinutes });
        });

        app.MapGet("/api/session", (HttpContext context) => Results.Json(new
        {
            authenticated = IsAuthenticated(context, config),
            needKey = config.WebAccessKeyHash is not null,
            needTotp = config.DashboardTotpSecret is { Length: > 0 },
            name = Environment.MachineName,
            version = Versions.Agent
        }));

        app.MapGet("/api/server", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            return Results.Json(new
            {
                name = Environment.MachineName,
                version = Versions.Agent,
                agentPort = config.Port,
                webPort = config.WebPort,
                fingerprint = certificateFingerprint,
                pskSet = !string.IsNullOrEmpty(config.Psk),
                mtls = config.AllowedClientFingerprints.Count > 0 || config.UseClientCa,
                readOnly = config.ReadOnly,
                tls13Only = config.Tls13Only,
                strictVersions = config.StrictVersions,
                connectedAgents = registry.Machines.Count,
                idleLockMinutes = config.IdleLockMinutes > 0 ? Math.Clamp(config.IdleLockMinutes, 1, 240) : 10
            });
        });

        app.MapGet("/api/audit", (HttpContext context, int count = 200) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            try
            {
                var lines = File.Exists(AuditLog.FilePath)
                    ? File.ReadLines(AuditLog.FilePath).TakeLast(Math.Clamp(count, 1, 5000)).ToArray()
                    : Array.Empty<string>();
                return Results.Json(new { entries = lines });
            }
            catch (Exception exception)
            {
                return Results.Json(new { entries = Array.Empty<string>(), error = exception.Message });
            }
        });

        app.MapGet("/api/audit/verify", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var (ok, message) = AuditLog.Verify();
            return Results.Json(new { ok, message });
        });

        // ------------------------------------------------------------ server settings
        app.MapGet("/api/settings", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            return Results.Json(new
            {
                port = config.Port,
                webPort = config.WebPort,
                webBind = config.WebBind,
                unifiedPort = config.UnifiedPort,
                tls13Only = config.Tls13Only,
                strictVersions = config.StrictVersions,
                useClientCa = config.UseClientCa,
                allowedClients = config.AllowedClientFingerprints.Count,
                readOnly = config.ReadOnly,
                sessionHours = config.SessionHours,
                syslogServer = config.SyslogServer ?? "",
                pskSet = !string.IsNullOrEmpty(config.Psk)
            });
        });

        app.MapPost("/api/settings", (HttpContext context, SettingsRequest request) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var changed = new List<string>();
            if (request.AccessKey is { Length: > 0 })
            {
                if (!KeyMatches(config.WebAccessKeyHash, request.CurrentKey))
                {
                    return Results.Json(new { ok = false, error = "The current access key is wrong." }, statusCode: 400);
                }

                if (request.AccessKey.Length < 12)
                {
                    return Results.Json(new { ok = false, error = "The new access key must be at least 12 characters." }, statusCode: 400);
                }

                if (config.Psk is { Length: > 0 } psk && psk == request.AccessKey)
                {
                    return Results.Json(new { ok = false, error = "Never reuse the agent PSK as the dashboard key." }, statusCode: 400);
                }

                config.WebAccessKeyHash = ServerConfig.HashPassword(request.AccessKey);
                changed.Add("accessKey");
            }

            if (request.Psk is not null)
            {
                config.Psk = request.Psk.Length == 0 ? null : request.Psk;
                changed.Add("psk");
            }

            if (request.ReadOnly is bool readOnly)
            {
                config.ReadOnly = readOnly;
                changed.Add("readOnly");
            }

            if (request.SessionHours is int sessionHours)
            {
                config.SessionHours = Math.Clamp(sessionHours, 1, 720);
                changed.Add("sessionHours");
            }

            if (request.SyslogServer is not null)
            {
                config.SyslogServer = request.SyslogServer.Length == 0 ? null : request.SyslogServer;
                AuditLog.SyslogServer = config.SyslogServer;
                changed.Add("syslogServer");
            }

            config.Save();
            AuditLog.Write("web.settings", string.Join(",", changed));
            return Results.Json(new { ok = true, changed = changed.ToArray() });
        });

        // ------------------------------------------------------------ two-factor authentication
        app.MapGet("/api/totp/status", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            return Results.Json(new { enabled = config.DashboardTotpSecret is { Length: > 0 } });
        });

        app.MapPost("/api/totp/generate", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var secret = Totp.GenerateSecret();
            config.DashboardTotpSecret = secret;
            config.Save();
            AuditLog.Write("web.totpEnabled", context.Connection.RemoteIpAddress?.ToString() ?? "");
            return Results.Json(new { enabled = true, secret, url = Totp.GetOtpAuthUrl(secret) });
        });

        app.MapPost("/api/totp/disable", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            // Turning the second factor off is a destructive security action: sudo mode.
            if (!IsSudo(context, config))
            {
                return Results.Json(
                    new { ok = false, sudoRequired = true, error = "Re-authentication required for this action." },
                    statusCode: 403);
            }

            config.DashboardTotpSecret = null;
            config.Save();
            AuditLog.Write("web.totpDisabled", context.Connection.RemoteIpAddress?.ToString() ?? "");
            return Results.Json(new { enabled = false });
        });

        // ------------------------------------------------------------ deployment builder
        app.MapGet("/api/deploy-info", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            return Results.Json(new
            {
                binaryAvailable = agentBinaryPath is not null && File.Exists(agentBinaryPath),
                binaryName = agentBinaryPath is not null ? Path.GetFileName(agentBinaryPath) : null,
                windowsBinaryAvailable = windowsAgentBinaryPath is not null && File.Exists(windowsAgentBinaryPath),
                windowsBinaryName = windowsAgentBinaryPath is not null ? Path.GetFileName(windowsAgentBinaryPath) : null,
                pskSet = !string.IsNullOrEmpty(config.Psk),
                fingerprint = certificateFingerprint,
                caAvailable = authority is not null,
                defaultHost = $"{Environment.MachineName}:{config.Port}",
                port = config.Port
            });
        });

        app.MapPost("/api/build-client", (HttpContext context, ClientBuilder.BuildRequest request) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            try
            {
                var result = ClientBuilder.Build(request, config, certificate, authority, agentBinaryPath, windowsAgentBinaryPath);
                AuditLog.Write("web.buildClient", result.Summary.Replace('\n', ';'));
                return Results.File(result.Zip, "application/zip", result.FileName);
            }
            catch (Exception exception)
            {
                return Results.Json(new { ok = false, error = exception.Message }, statusCode: 400);
            }
        });

        // ------------------------------------------------------------ WebDAV mount
        var webDavServers = new ConcurrentDictionary<string, (WebDavServer Server, string Root)>();
        app.MapPost("/api/machines/{id}/webdav", (HttpContext context, string id, WebDavRequest request) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            if (!IsAllowedInRole(config, "fs.list"))
            {
                return Results.Json(new { error = "Read-only role." }, statusCode: 403);
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            var root = string.IsNullOrWhiteSpace(request.Path) ? "/" : request.Path;
            if (webDavServers.TryGetValue(id, out var existing))
            {
                if (existing.Root == root)
                {
                    return Results.Json(new { url = existing.Server.Url });
                }

                existing.Server.Dispose();
                webDavServers.TryRemove(id, out _);
            }

            try
            {
                var server = new WebDavServer(machine.Connection, FreePort(), root);
                webDavServers[id] = (server, root);
                AuditLog.Write("web.webdav", $"{machine.Hello.Name}: {root}");
                return Results.Json(new { url = server.Url });
            }
            catch (Exception exception)
            {
                return Results.Json(new { error = exception.Message }, statusCode: 400);
            }
        });

        app.MapDelete("/api/machines/{id}/webdav", (HttpContext context, string id) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            if (webDavServers.TryRemove(id, out var entry))
            {
                entry.Server.Dispose();
            }

            return Results.Json(new { ok = true });
        });

        // ------------------------------------------------------------ machines
        app.MapGet("/api/machines", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            return Results.Json(registry.Machines
                .OrderBy(machine => machine.Hello.Name, StringComparer.OrdinalIgnoreCase)
                .Select(machine => machine.Summary)
                .ToArray());
        });

        app.MapGet("/api/machines/{id}", (HttpContext context, string id) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            return machine is null ? Results.NotFound() : Results.Json(machine.Summary);
        });

        app.MapPost("/api/machines/{id}/meta", (HttpContext context, string id, MetaRequest request) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null || metaStore is null)
            {
                return Results.NotFound();
            }

            metaStore.Set(machine.Hello.Name, request.Favorite, request.Tags, request.Notes);
            return Results.Json(new { ok = true });
        });

        // Quarantine: an unapproved agent receives no commands until this is called.
        app.MapPost("/api/machines/{id}/approve", (HttpContext context, string id) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            if (!config.ApprovedAgents.Contains(machine.Hello.Name, StringComparer.OrdinalIgnoreCase))
            {
                config.ApprovedAgents.Add(machine.Hello.Name);
                config.Save();
            }

            machine.Pending = false;
            AuditLog.Write("web.agentApproved", $"{machine.Hello.Name} ({machine.Connection.RemoteAddress})");
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/machines/{id}/command", async (HttpContext context, string id, CommandRequest request) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            if (machine.Pending)
            {
                return Results.Json(
                    new { ok = false, pendingApproval = true, error = "This agent is waiting for approval." },
                    statusCode: 403);
            }

            try
            {
                if (!IsAllowedInRole(config, request.Command))
                {
                    return Results.Json(new { ok = false, error = "Read-only role: this action is disabled." }, statusCode: 403);
                }

                if (RequiresSudo(request.Command) && !IsSudo(context, config))
                {
                    AuditLog.Write("web.sudoRequired", $"{machine.Hello.Name}: {request.Command}");
                    return Results.Json(
                        new { ok = false, sudoRequired = true, error = "Re-authentication required for this action." },
                        statusCode: 403);
                }

                if (IsAudited(request.Command))
                {
                    AuditLog.Write("web.command", $"{machine.Hello.Name}: {request.Command}");
                }

                var response = await machine.Connection.RequestAsync(
                    request.Command,
                    request.Payload,
                    TimeSpan.FromSeconds(request.Command is Commands.NetworkPing
                        or Commands.NetworkTrace
                        or Commands.SoftwareList
                        or Commands.ProcessList
                        or Commands.FileGrep
                        or Commands.FileFolderSizes
                        or Commands.FileSearch
                        or Commands.FileManifest
                        or Commands.FileVerifyManifest
                        or Commands.ServicesList
                        ? 180
                        : 30),
                    context.RequestAborted);
                return Results.Json(new { ok = true, payload = response.Payload });
            }
            catch (Exception exception)
            {
                return Results.Json(new { ok = false, error = exception.Message });
            }
        });

        // ------------------------------------------------------------ leak diagnosis
        app.MapPost("/api/machines/{id}/leaks", async (HttpContext context, string id, int? samples, int? intervalMs) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            if (!IsAllowedInRole(config, Commands.ProcessList))
            {
                return Results.Json(new { ok = false, error = "Read-only role: this action is disabled." }, statusCode: 403);
            }

            try
            {
                var interval = TimeSpan.FromMilliseconds(Math.Clamp(intervalMs ?? 2000, 500, 10_000));
                var findings = await LeakAnalyzer.AnalyzeAsync(
                    async cancellationToken =>
                    {
                        var response = await machine.Connection.RequestAsync(
                            Commands.ProcessList,
                            null,
                            TimeSpan.FromSeconds(60),
                            cancellationToken);
                        return response.As<ProcessListDto>() ?? throw new InvalidDataException("Invalid process list");
                    },
                    samples ?? 10,
                    interval,
                    context.RequestAborted);
                AuditLog.Write("web.leaks", $"{machine.Hello.Name}: {findings.Length} suspect(s)");
                return Results.Json(new { ok = true, samples = Math.Clamp(samples ?? 10, 4, 30), intervalMs = (int)interval.TotalMilliseconds, findings });
            }
            catch (Exception exception)
            {
                return Results.Json(new { ok = false, error = exception.Message });
            }
        });

        // ------------------------------------------------------------ PDF report
        app.MapGet("/api/machines/{id}/report.pdf", async (HttpContext context, string id) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            var hello = machine.Hello;
            var report = new PdfReport(
                "ARGUS agent report",
                $"{hello.Name} - generated {DateTime.Now:g} by {Environment.UserName}");
            report.KeyValue("Machine", hello.Name);
            report.KeyValue("Operating system", hello.Os);
            report.KeyValue("Architecture", hello.Arch);
            report.KeyValue("User", hello.User);
            report.KeyValue("Agent version", hello.Version);
            report.KeyValue("Rights", hello.Elevated ? "elevated" : "standard");
            report.KeyValue("Address", machine.Connection.RemoteAddress);

            try
            {
                var response = await machine.Connection.RequestAsync(
                    Commands.SystemHardware, null, TimeSpan.FromSeconds(60), context.RequestAborted);
                if (response.As<HardwareInfoDto>() is { } hardware)
                {
                    var uptime = TimeSpan.FromSeconds(hardware.UptimeSeconds);
                    report.Heading("Hardware");
                    report.KeyValue("CPU", hardware.CpuName);
                    report.KeyValue("Processors", hardware.ProcessorCount.ToString());
                    report.KeyValue("Memory", $"{FormatSize(hardware.RamTotalBytes - hardware.RamAvailableBytes)} used / {FormatSize(hardware.RamTotalBytes)} total");
                    report.KeyValue("GPUs", hardware.Gpus.Length == 0 ? "n/a" : string.Join(", ", hardware.Gpus));
                    report.KeyValue("Monitors", string.Join(" | ", hardware.Monitors));
                    report.KeyValue("Uptime", $"{uptime.Days}d {uptime.Hours}h {uptime.Minutes}m");

                    report.Heading("Drives");
                    report.Table(
                        new[] { "Drive", "Label", "Free", "Total", "Used %" },
                        hardware.Drives.Select(drive => new[]
                        {
                            drive.Name,
                            drive.Label,
                            FormatSize(drive.FreeBytes),
                            FormatSize(drive.TotalBytes),
                            drive.TotalBytes > 0 ? (100 * (drive.TotalBytes - drive.FreeBytes) / drive.TotalBytes).ToString("0") : "-"
                        }),
                        new[] { 60f, 160f, 80f, 80f, 60f });
                }
            }
            catch (Exception exception)
            {
                report.Text($"Hardware unavailable: {exception.Message}");
            }

            try
            {
                var response = await machine.Connection.RequestAsync(
                    Commands.ProcessList, null, TimeSpan.FromSeconds(60), context.RequestAborted);
                if (response.As<ProcessListDto>() is { } processes)
                {
                    report.Heading("Top processes by memory");
                    report.Table(
                        new[] { "PID", "Name", "CPU %", "Memory", "Private" },
                        processes.Processes
                            .OrderByDescending(process => process.PrivateBytes > 0 ? process.PrivateBytes : process.WorkingSetBytes)
                            .Take(15)
                            .Select(process => new[]
                            {
                                process.Pid.ToString(),
                                process.Name,
                                process.CpuPercent.ToString("0.0"),
                                FormatSize(process.WorkingSetBytes),
                                FormatSize(process.PrivateBytes)
                            }),
                        new[] { 45f, 170f, 55f, 75f, 75f });
                }
            }
            catch (Exception exception)
            {
                report.Text($"Process list unavailable: {exception.Message}");
            }

            AuditLog.Write("web.report", $"{hello.Name}: PDF report");
            var fileName = $"argus-report-{new string(hello.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray())}.pdf";
            return Results.File(report.ToArray(), "application/pdf", fileName);
        });

        // ------------------------------------------------------------ Home Assistant
        // Read-only fleet state for HA rest sensors (cookie session or X-Argus-Key header).
        app.MapGet("/api/ha/state", (HttpContext context) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machines = registry.Machines.Select(machine => new
            {
                id = machine.Id,
                name = machine.Hello.Name,
                user = machine.Hello.User,
                os = machine.Hello.Os,
                arch = machine.Hello.Arch,
                version = machine.Hello.Version,
                address = machine.Connection.RemoteAddress,
                online = !machine.Connection.IsClosed,
                elevated = machine.Hello.Elevated,
                connectedAt = machine.ConnectedAt,
                tags = machine.Meta.Tags,
                favorite = machine.Meta.Favorite
            }).ToArray();
            return Results.Json(new
            {
                online = machines.Count(machine => machine.online),
                total = machines.Length,
                machines
            });
        });

        // ------------------------------------------------------------ file transfer
        app.MapGet("/api/machines/{id}/download", async (HttpContext context, string id, string path, bool compress = false) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound();
            }

            var connection = machine.Connection;
            var channel = connection.AllocateChannel();
            var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(8)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });
            connection.RegisterChannel(
                channel,
                data => queue.Writer.WriteAsync(data).AsTask().Wait(TimeSpan.FromSeconds(15)),
                () => queue.Writer.TryComplete());

            try
            {
                var response = await connection.RequestAsync(
                    Commands.FileDownload,
                    new { path, channel, compress },
                    TimeSpan.FromSeconds(15),
                    context.RequestAborted);
                var name = response.As<FileStreamDto>()?.Name ?? Path.GetFileName(path);
                context.Response.ContentType = "application/octet-stream";
                context.Response.Headers.ContentDisposition =
                    $"attachment; filename*=UTF-8''{Uri.EscapeDataString(name)}";
                await foreach (var chunk in queue.Reader.ReadAllAsync(context.RequestAborted))
                {
                    await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                }

                return Results.Empty;
            }
            catch (OperationCanceledException)
            {
                return Results.Empty;
            }
            catch (Exception exception)
            {
                return Results.Json(new { error = exception.Message }, statusCode: 400);
            }
            finally
            {
                connection.UnregisterChannel(channel);
            }
        });

        app.MapGet("/api/machines/{id}/zip", async (HttpContext context, string id, string path) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound();
            }

            var connection = machine.Connection;
            var channel = connection.AllocateChannel();
            var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(8)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });
            connection.RegisterChannel(
                channel,
                data => queue.Writer.WriteAsync(data).AsTask().Wait(TimeSpan.FromSeconds(15)),
                () => queue.Writer.TryComplete());

            try
            {
                var response = await connection.RequestAsync(
                    Commands.FileDownloadZip,
                    new { path, channel, compress = false },
                    TimeSpan.FromSeconds(15),
                    context.RequestAborted);
                var name = response.As<FileStreamDto>()?.Name ?? "folder.zip";
                context.Response.ContentType = "application/zip";
                context.Response.Headers.ContentDisposition =
                    $"attachment; filename*=UTF-8''{Uri.EscapeDataString(name)}";
                await foreach (var chunk in queue.Reader.ReadAllAsync(context.RequestAborted))
                {
                    await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                }

                return Results.Empty;
            }
            catch (OperationCanceledException)
            {
                return Results.Empty;
            }
            catch (Exception exception)
            {
                return Results.Json(new { error = exception.Message }, statusCode: 400);
            }
            finally
            {
                connection.UnregisterChannel(channel);
            }
        });

        app.MapPost("/api/machines/{id}/upload", async (HttpContext context, string id, string path, long offset = 0, bool compress = false) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            if (!IsAllowedInRole(config, "fs.upload"))
            {
                return Results.Json(new { ok = false, error = "Read-only role: this action is disabled." }, statusCode: 403);
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            var connection = machine.Connection;
            var channel = connection.AllocateChannel();
            try
            {
                await connection.RequestAsync(
                    Commands.FileUpload,
                    new { path, channel, size = context.Request.ContentLength ?? 0, offset, compress },
                    TimeSpan.FromSeconds(15),
                    context.RequestAborted);

                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0)
                {
                    var chunk = compress ? TransferCompression.Compress(buffer[..read]) : buffer[..read];
                    await connection.SendBinaryAsync(channel, chunk, context.RequestAborted);
                }

                await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty, context.RequestAborted);
                return Results.Json(new { ok = true });
            }
            catch (Exception exception)
            {
                return Results.Json(new { ok = false, error = exception.Message }, statusCode: 400);
            }
        });

        // ------------------------------------------------------------ agent update
        app.MapPost("/api/machines/{id}/update-agent", async (HttpContext context, string id) =>
        {
            if (!IsAuthenticated(context, config))
            {
                return Results.Unauthorized();
            }

            if (!IsAllowedInRole(config, "self.update"))
            {
                return Results.Json(new { ok = false, error = "Read-only role: this action is disabled." }, statusCode: 403);
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                return Results.NotFound(new { error = "Machine not connected." });
            }

            var isWindowsAgent = machine.Hello.Os.Contains("Windows", StringComparison.OrdinalIgnoreCase);
            var binaryPath = isWindowsAgent ? windowsAgentBinaryPath : agentBinaryPath;
            if (binaryPath is null || !File.Exists(binaryPath))
            {
                return Results.Json(new { ok = false, error = $"No agent binary configured for this platform ({(isWindowsAgent ? "Windows" : "Linux")})." }, statusCode: 400);
            }

            try
            {
                var bytes = await File.ReadAllBytesAsync(binaryPath, context.RequestAborted);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                var channel = machine.Connection.AllocateChannel();
                await machine.Connection.RequestAsync(
                    Commands.SelfUpdate,
                    new { channel, size = bytes.Length, hash },
                    TimeSpan.FromSeconds(15),
                    context.RequestAborted);

                for (var offset = 0; offset < bytes.Length; offset += 64 * 1024)
                {
                    var count = Math.Min(64 * 1024, bytes.Length - offset);
                    await machine.Connection.SendBinaryAsync(channel, bytes.AsMemory(offset, count), context.RequestAborted);
                }

                await machine.Connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty, context.RequestAborted);
                AuditLog.Write("web.updateAgent", $"{machine.Hello.Name} ({bytes.Length} bytes, {hash[..16]}…)");
                return Results.Json(new { ok = true, size = bytes.Length, hash });
            }
            catch (Exception exception)
            {
                return Results.Json(new { ok = false, error = exception.Message }, statusCode: 400);
            }
        });

        // ------------------------------------------------------------ live stream (WebSocket)
        app.Map("/ws/machines/{id}", async (HttpContext context, string id) =>
        {
            if (!IsAuthenticated(context, config))
            {
                context.Response.StatusCode = 401;
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }

            var machine = registry.Find(id);
            if (machine is null)
            {
                context.Response.StatusCode = 404;
                return;
            }

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var stream = machine.AddStream(socket);
            try
            {
                var buffer = new byte[256 * 1024];
                while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
                {
                    var result = await socket.ReceiveAsync(buffer, context.RequestAborted);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
                        // Clone: the async command handling outlives this JsonDocument.
                        HandleStreamCommand(machine, document.RootElement.Clone(), config);
                    }
                    else if (result.Count > 4)
                    {
                        // Browser → agent binary payload: 4-byte channel + data.
                        var channel = BinaryPrimitives.ReadInt32BigEndian(buffer);
                        await machine.Connection.SendBinaryAsync(channel, buffer.AsMemory(4, result.Count - 4));
                    }
                }
            }
            catch
            {
                // Browser disconnected.
            }
            finally
            {
                machine.RemoveStream(stream);
            }
        });
    }

    private static void HandleStreamCommand(MachineRegistry.Machine machine, JsonElement root, ServerConfig config)
    {
        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? "" : "";
        JsonElement? payload = root.TryGetProperty("payload", out var payloadElement) ? payloadElement : null;
        var connection = machine.Connection;

        // Read-only role: viewing is allowed, acting on the machine is not.
        if (config.ReadOnly && (type.StartsWith("input.", StringComparison.Ordinal) || type.StartsWith("shell.", StringComparison.Ordinal)))
        {
            machine.BroadcastJson(new { type = "error", source = type, message = "Read-only role: this action is disabled." });
            return;
        }

        void Run(string command, string? broadcastAs = null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    // Installing the audio tools (first use) can take a while.
                    var timeout = command == Commands.AudioStart ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30);
                    var response = await connection.RequestAsync(command, payload, timeout);
                    if (broadcastAs is not null)
                    {
                        machine.BroadcastJson(new { type = broadcastAs, payload = response.Payload });
                    }
                    else if (type == "cmd" && root.TryGetProperty("requestId", out var requestId))
                    {
                        machine.BroadcastJson(new { type = "cmd.result", requestId = requestId.GetString(), ok = true, payload = response.Payload });
                    }
                }
                catch (Exception exception)
                {
                    var error = new { type = "error", source = command, message = exception.Message };
                    if (type == "cmd" && root.TryGetProperty("requestId", out var requestId))
                    {
                        machine.BroadcastJson(new { type = "cmd.result", requestId = requestId.GetString(), ok = false, error = exception.Message });
                    }
                    else
                    {
                        machine.BroadcastJson(error);
                    }
                }
            });
        }

        switch (type)
        {
            case "cmd" when root.TryGetProperty("command", out var command):
                Run(command.GetString() ?? "");
                break;

            case "screen.start":
                if (machine.AddScreenRef() == 1)
                {
                    Run(Commands.ScreenStart, "screen.info");
                }

                break;
            case "screen.stop":
                if (machine.RemoveScreenRef() == 0)
                {
                    Run(Commands.ScreenStop);
                }

                break;

            case "audio.start":
                Run(Commands.AudioStart, "audio.format");
                break;
            case "audio.stop":
                Run(Commands.AudioStop);
                break;

            case "shell.start":
                Run(Commands.ShellStart, "shell.started");
                break;
            case "shell.write":
                Run(Commands.ShellWrite);
                break;
            case "shell.stop":
                Run(Commands.ShellStop);
                break;

            case "input.mouse":
                Run(Commands.InputMouse);
                break;
            case "input.key":
                Run(Commands.InputKey);
                break;
            case "input.text":
                Run(Commands.InputText);
                break;
            case "input.touch":
                Run(Commands.InputTouch);
                break;
        }
    }

    /// <summary>Commands understood from Slack: clients, info, ping and run.</summary>
    private static async Task<string> RunSlackCommandAsync(
        MachineRegistry registry,
        ServerConfig config,
        string text,
        CancellationToken cancellationToken)
    {
        var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var machines = registry.Machines;
        if (parts.Length == 0 || parts[0].Equals("clients", StringComparison.OrdinalIgnoreCase))
        {
            return machines.Count == 0
                ? "No agent connected."
                : string.Join("\n", machines.Select(machine =>
                    $"- {machine.Hello.Name} ({machine.Connection.RemoteAddress}) {machine.Hello.Os}"));
        }

        var command = parts[0].ToLowerInvariant();
        if (command is not ("info" or "ping" or "run"))
        {
            return "Commands: clients | info <agent> | ping <agent> | run <agent> <command>";
        }

        if (parts.Length < 2)
        {
            return $"Usage: {command} <agent>{(command == "run" ? " <command>" : "")}";
        }

        var target = machines.FirstOrDefault(machine =>
            string.Equals(machine.Hello.Name, parts[1], StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return $"Agent '{parts[1]}' not found.";
        }

        if (command == "ping")
        {
            var started = Environment.TickCount64;
            await target.Connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5), cancellationToken);
            return $"{parts[1]}: pong ({Environment.TickCount64 - started} ms)";
        }

        if (command == "info")
        {
            var response = await target.Connection.RequestAsync(
                Commands.SystemInfo, null, TimeSpan.FromSeconds(15), cancellationToken);
            return response.As<SystemInfoDto>() is { } info
                ? $"{info.MachineName}: {info.Os} {info.Arch}, {info.ProcessorCount} CPU, screen {info.ScreenWidth}x{info.ScreenHeight}, uptime {TimeSpan.FromSeconds(info.UptimeSeconds):d\\.hh\\:mm}"
                : "No system information.";
        }

        if (parts.Length < 3)
        {
            return "Usage: run <agent> <command>";
        }

        if (config.ReadOnly)
        {
            return "Read-only mode: command blocked.";
        }

        var result = await target.Connection.RequestAsync(
            Commands.AdminShell,
            new AdminShellRequest(parts[2]),
            TimeSpan.FromSeconds(120),
            cancellationToken);
        var output = result.As<AdminShellResultDto>()?.Output ?? "";
        return output.Length > 1500 ? output[..1500] + "..." : output;
    }

    private static string FormatSize(long bytes)    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = Math.Abs(bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{(bytes < 0 ? "-" : "")}{value:0.#} {units[unit]}";
    }

    private static bool IsAudited(string command) =>
        command.StartsWith("fs.write", StringComparison.Ordinal)
        || command.StartsWith("fs.delete", StringComparison.Ordinal)
        || command.StartsWith("fs.rename", StringComparison.Ordinal)
        || command.StartsWith("fs.upload", StringComparison.Ordinal)
        || command.StartsWith("shell.", StringComparison.Ordinal)
        || command.StartsWith("admin.", StringComparison.Ordinal)
        || command.StartsWith("proc.kill", StringComparison.Ordinal)
        || command.StartsWith("services.control", StringComparison.Ordinal)
        || command == Commands.Power;

    /// <summary>Commands refused when the dashboard runs in read-only mode.</summary>
    public static bool IsAllowedInRole(ServerConfig config, string command)
    {
        if (!config.ReadOnly)
        {
            return true;
        }

        return IsReadOnlyCommand(command);
    }

    private static readonly string[] ReadOnlyPrefixes =
    {
        "sys.", "fs.list", "fs.drives", "fs.readText", "fs.properties", "fs.search", "fs.hash",
        "fs.grep", "fs.folderSizes", "fs.locks", "fs.acl", "fs.manifest", "fs.verifyManifest",
        "proc.list", "proc.modules", "proc.memoryMap", "proc.threads", "proc.signature",
        "proc.owner", "proc.windows", "services.list", "services.details", "startup.list",
        "software.list", "net.connections", "net.ping", "net.resolve", "net.testPort", "net.trace",
        "clipboard.get", "monitors.list", "reg.query", "reg.search", "admin.users.list",
        "admin.groups.list", "admin.tasks.list", "admin.events.list", "admin.drivers.list",
        "admin.firewall.state", "admin.firewall.rules", "admin.rdp.state", "admin.printers.list",
        "admin.printers.queue", "admin.disks.list", "admin.disks.partitions", "admin.disks.smart",
        "admin.volumes.list", "admin.devices.list", "admin.license", "admin.updates.history",
        "admin.updates.list", "admin.pagefile.list", "admin.job.list", "admin.job.output",
        "admin.wsl.list", "audio.devices"
    };

    private static bool IsReadOnlyCommand(string command) =>
        ReadOnlyPrefixes.Any(prefix => command.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Commands that need a recent re-authentication (sudo mode) before running.</summary>
    public static bool RequiresSudo(string command)
    {
        if (command.StartsWith("admin.", StringComparison.Ordinal))
        {
            return !IsReadOnlyCommand(command);
        }

        string[] destructive =
        {
            "shell.", "proc.kill", "proc.suspend", "proc.resume", "proc.priority", "proc.affinity",
            "services.control", "power", "input.", "fs.write", "fs.delete", "fs.rename", "fs.upload",
            "fs.mkdir", "reg.write", "reg.delete", "clipboard.set", "message.", "chat.send",
            "self.update", "agent.reconnect"
        };
        return destructive.Any(prefix => command.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>True when the request carries a fresh sudo proof (or a raw access key).</summary>
    public static bool IsSudo(HttpContext context, ServerConfig config)
    {
        if (config.WebAccessKeyHash is null)
        {
            return true;
        }

        var headerKey = context.Request.Headers["X-Argus-Key"].ToString();
        if (headerKey.Length > 0 && KeyMatches(config.WebAccessKeyHash, headerKey))
        {
            return true;
        }

        var cookie = context.Request.Cookies[SudoCookie];
        if (string.IsNullOrEmpty(cookie))
        {
            return false;
        }

        var parts = cookie.Split('.');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var expiry))
        {
            return false;
        }

        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiry)
        {
            return false;
        }

        var expected = Sign(config.WebAccessKeyHash, expiry);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(parts[1]));
    }

    // ------------------------------------------------------------ auth helpers

    /// <summary>Asks the OS for a free TCP port (used by the WebDAV mounts).</summary>
    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static bool IsAuthenticated(HttpContext context, ServerConfig config)
    {
        if (config.WebAccessKeyHash is null)
        {
            return true;
        }

        // Long-lived access for scripts and Home Assistant: the raw key is hashed and
        // compared like the login form does (send it over HTTPS as X-Argus-Key).
        var headerKey = context.Request.Headers["X-Argus-Key"].ToString();
        if (headerKey.Length > 0 && KeyMatches(config.WebAccessKeyHash, headerKey))
        {
            return true;
        }

        var cookie = context.Request.Cookies[SessionCookie];
        if (string.IsNullOrEmpty(cookie))
        {
            return false;
        }

        var parts = cookie.Split('.');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var expiry))
        {
            return false;
        }

        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiry)
        {
            return false;
        }

        var expected = Sign(config.WebAccessKeyHash, expiry);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(parts[1]));
    }

    private static string Sign(string keyHash, long expiry)
    {
        var secret = Encoding.UTF8.GetBytes(keyHash);
        var message = Encoding.UTF8.GetBytes(expiry.ToString());
        return Convert.ToHexString(HMACSHA256.HashData(secret, message));
    }

    private static bool KeyMatches(string? expectedHash, string? provided)
    {
        if (expectedHash is null)
        {
            return true;
        }

        if (provided is null)
        {
            return false;
        }

        var providedHash = ServerConfig.HashPassword(provided);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedHash.ToUpperInvariant()),
            Encoding.UTF8.GetBytes(providedHash.ToUpperInvariant()));
    }

    private static bool IsLoginRateLimited(string address, ServerConfig config)
    {
        var now = Environment.TickCount64;
        var entry = LoginAttempts.AddOrUpdate(
            address,
            _ => (1, now),
            (_, existing) => now - existing.Window > 60_000 ? (1, now) : (existing.Count + 1, existing.Window));
        return entry.Count > (config.WebLoginAttemptsPerMinute > 0 ? config.WebLoginAttemptsPerMinute : 10);
    }

    /// <summary>Slack retries aggressively, so the bot gets a higher ceiling than the login form.</summary>
    private static bool IsSlackRateLimited(string address, ServerConfig config)
    {
        var now = Environment.TickCount64;
        var entry = SlackAttempts.AddOrUpdate(
            address,
            _ => (1, now),
            (_, existing) => now - existing.Window > 60_000 ? (1, now) : (existing.Count + 1, existing.Window));
        return entry.Count > (config.SlackAttemptsPerMinute > 0 ? config.SlackAttemptsPerMinute : 30);
    }
}
