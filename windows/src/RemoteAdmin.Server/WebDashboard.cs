using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// HTTPS dashboard usable from any browser (desktop or phone): password login,
/// client list, generic command runner and screen snapshots. It reuses the agent
/// connection, so it exposes the same features as the desktop dashboard.
/// </summary>
public sealed class WebDashboard : IDisposable
{
    private readonly X509Certificate2 _certificate;
    private readonly string _passwordHash;
    private readonly string? _totpSecret;
    private readonly Func<IReadOnlyList<AgentConnection>> _clients;
    private readonly Func<AgentConnection, bool> _isTabOpen;
    private readonly string? _agentPackagePath;
    private readonly X509Certificate2? _clientAuthority;
    private readonly Action<string>? _registerClientCertificate;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private static readonly HttpClient PushHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly Lazy<VapidKeys> _vapid = new(() => VapidKeys.LoadOrCreate(Path.Combine(AppContext.BaseDirectory, "vapid-keys.json")));
    private readonly ConcurrentDictionary<string, WebSession> _sessions = new();
    private readonly ConcurrentDictionary<string, (int Count, long WindowStart)> _loginFailures = new();
    private readonly ConcurrentDictionary<string, (int Count, long WindowStart)> _slackAttempts = new();
    private const int MaxLoginFailures = 5;
    private const long LoginWindowMs = 15 * 60_000;

    /// <summary>Slack retries aggressively, so the bot gets a higher ceiling than the login form.</summary>
    private bool IsSlackRateLimited(string address)
    {
        var now = Environment.TickCount64;
        var entry = _slackAttempts.AddOrUpdate(
            address,
            _ => (1, now),
            (_, existing) => now - existing.WindowStart > 60_000 ? (1, now) : (existing.Count + 1, existing.WindowStart));
        return entry.Count > 30;
    }

    /// <summary>True after too many failed logins from one address within the window.</summary>
    private bool IsLoginLockedOut(string address) =>
        _loginFailures.TryGetValue(address, out var failures)
        && failures.Count >= MaxLoginFailures
        && Environment.TickCount64 - failures.WindowStart < LoginWindowMs;

    private void RegisterLoginFailure(string address) =>
        _loginFailures.AddOrUpdate(
            address,
            _ => (1, Environment.TickCount64),
            (_, existing) => Environment.TickCount64 - existing.WindowStart > LoginWindowMs
                ? (1, Environment.TickCount64)
                : (existing.Count + 1, existing.WindowStart));

    /// <summary>Slack signing secret for the slash-command endpoint (empty = disabled).</summary>
    public string SlackSigningSecret { get; set; } = "";

    /// <summary>One bearer token issued by the web login, with the metadata shown in the sessions list.</summary>
    private sealed record WebSession(string Token, DateTimeOffset Created, DateTimeOffset Expires, string RemoteAddress, string UserAgent, string Operator)
    {
        public string Id => SessionId(Token);
    }

    private static string SessionId(string token) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..12].ToLowerInvariant();

    private readonly ConcurrentDictionary<string, (string Kind, DateTimeOffset Expires)> _challenges = new();

    private string NewChallenge(string kind)
    {
        var challenge = Base64Url.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        _challenges[challenge] = (kind, DateTimeOffset.UtcNow.AddMinutes(5));
        foreach (var expired in _challenges.Where(pair => pair.Value.Expires < DateTimeOffset.UtcNow).Select(pair => pair.Key).ToArray())
        {
            _challenges.TryRemove(expired, out _);
        }

        return challenge;
    }

    private bool ConsumeChallenge(string challenge, string kind) =>
        _challenges.TryRemove(challenge, out var stored)
        && stored.Kind == kind
        && stored.Expires > DateTimeOffset.UtcNow;

    private static string HostOf(WebRequest request) =>
        request.Headers.TryGetValue("Host", out var host) && host.Length > 0 ? host : "localhost";

    private static string RpIdOf(WebRequest request)
    {
        var host = HostOf(request);
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            return end > 0 ? host[..(end + 1)] : host;
        }

        var colon = host.LastIndexOf(':');
        return colon > 0 ? host[..colon] : host;
    }

    private static string OriginOf(WebRequest request) => "https://" + HostOf(request);

    private static string UserAgentOf(WebRequest request) =>
        request.Headers.TryGetValue("User-Agent", out var agent) ? agent : "";

    private string OperatorOf(WebRequest request)
    {
        var token = TokenOf(request);
        return token.Length > 0 && _sessions.TryGetValue(token, out var session) ? session.Operator : "web";
    }

    private string CreateSession(string remoteAddress, string userAgent, string operatorName = "web")
    {
        var token = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        operatorName = string.IsNullOrWhiteSpace(operatorName) ? "web" : operatorName.Trim();
        foreach (var expired in _sessions.Where(pair => pair.Value.Expires < now).Select(pair => pair.Key).ToArray())
        {
            _sessions.TryRemove(expired, out _);
        }

        if (_sessions.Count >= 50)
        {
            _sessions.TryRemove(_sessions.OrderBy(pair => pair.Value.Created).First().Key, out _);
        }

        _sessions[token] = new WebSession(token, now, now.AddHours(8), remoteAddress, userAgent, operatorName);
        return token;
    }

    /// <summary>
    /// Slack slash-command endpoint (no bearer token): the request is authenticated with the
    /// Slack signing secret - v0 HMAC-SHA256 over "v0:timestamp:body", 5-minute window.
    /// </summary>
    private async Task HandleSlackCommandAsync(WebRequest request, string remoteAddress, Stream stream, CancellationToken cancellationToken)
    {
        if (SlackSigningSecret.Length == 0)
        {
            await RespondJsonAsync(stream, 404, new { error = "slack command endpoint disabled" }, cancellationToken);
            return;
        }

        if (IsSlackRateLimited(remoteAddress))
        {
            await RespondJsonAsync(stream, 429, new { error = "too many requests" }, cancellationToken);
            return;
        }

        var timestamp = request.Headers.TryGetValue("X-Slack-Request-Timestamp", out var timestampText) ? timestampText : "";
        var signature = request.Headers.TryGetValue("X-Slack-Signature", out var signatureText) ? signatureText : "";
        if (!long.TryParse(timestamp, out var timestampValue)
            || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestampValue) > 300)
        {
            await RespondJsonAsync(stream, 401, new { error = "stale request" }, cancellationToken);
            return;
        }

        var bodyText = Encoding.UTF8.GetString(request.Body);
        var expected = "v0=" + Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(SlackSigningSecret),
            Encoding.UTF8.GetBytes($"v0:{timestamp}:{bodyText}"))).ToLowerInvariant();
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expected),
                Encoding.ASCII.GetBytes(signature)))
        {
            await RespondJsonAsync(stream, 401, new { error = "invalid signature" }, cancellationToken);
            return;
        }

        var fields = bodyText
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
            reply = await RunSlackCommandAsync(text, cancellationToken);
        }
        catch (Exception exception)
        {
            reply = "error: " + exception.Message;
        }

        await RespondJsonAsync(stream, 200, new { response_type = "ephemeral", text = reply }, cancellationToken);
    }

    /// <summary>Commands understood from Slack: clients, info, ping and run.</summary>
    private async Task<string> RunSlackCommandAsync(string text, CancellationToken cancellationToken)
    {
        var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var clients = _clients();
        if (parts.Length == 0 || parts[0].Equals("clients", StringComparison.OrdinalIgnoreCase))
        {
            return clients.Count == 0
                ? "No agent connected."
                : string.Join("\n", clients.Select(client =>
                    $"- {client.Hello?.Name} ({client.RemoteAddress}) {client.Hello?.Os}"));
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

        var target = clients.FirstOrDefault(candidate =>
            string.Equals(candidate.Hello?.Name, parts[1], StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return $"Agent '{parts[1]}' not found.";
        }

        if (command == "ping")
        {
            var started = Environment.TickCount64;
            await target.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5), cancellationToken);
            return $"{parts[1]}: pong ({Environment.TickCount64 - started} ms)";
        }

        if (command == "info")
        {
            var response = await target.RequestAsync(Commands.SystemInfo, null, TimeSpan.FromSeconds(15), cancellationToken);
            return response.As<SystemInfoDto>() is { } info
                ? $"{info.MachineName}: {info.Os} {info.Arch}, {info.ProcessorCount} CPU, screen {info.ScreenWidth}x{info.ScreenHeight}, uptime {TimeSpan.FromSeconds(info.UptimeSeconds):d\\.hh\\:mm}"
                : "No system information.";
        }

        if (parts.Length < 3)
        {
            return "Usage: run <agent> <command>";
        }

        if (RoleContext.ReadOnly)
        {
            return "Read-only mode: command blocked.";
        }

        var result = await target.RequestAsync(Commands.AdminShell, new { command = parts[2] }, TimeSpan.FromSeconds(120), cancellationToken);
        var output = result.As<AdminShellResultDto>()?.Output ?? "";
        return output.Length > 1500 ? output[..1500] + "…" : output;
    }
    private readonly ConcurrentDictionary<AgentConnection, ShellBuffer> _shellBuffers = new();
    private readonly ConcurrentDictionary<AgentConnection, ChatBuffer> _chatBuffers = new();

    /// <summary>Output lines of the shells started from the web page, per agent connection.</summary>
    private sealed class ShellBuffer
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<(long Sequence, int ShellId, string Text, bool IsError)> Lines = new();
        public readonly HashSet<int> Shells = new();
        public long Sequence;
    }

    private ShellBuffer BufferFor(AgentConnection connection) =>
        _shellBuffers.GetOrAdd(connection, key =>
        {
            var buffer = new ShellBuffer();
            key.EventReceived += message =>
            {
                if (message.Command != Commands.ShellOutput
                    || message.As<ShellOutputDto>() is not { } output
                    || !buffer.Shells.Contains(output.ShellId))
                {
                    return;
                }

                var sequence = Interlocked.Increment(ref buffer.Sequence);
                buffer.Lines.Enqueue((sequence, output.ShellId, output.Text, output.IsError));
                while (buffer.Lines.Count > 2000 && buffer.Lines.TryDequeue(out _))
                {
                }
            };
            key.Closed += closed => _shellBuffers.TryRemove(key, out _);
            return buffer;
        });
    /// <summary>Chat lines exchanged with the target user, per agent connection.</summary>
    private sealed class ChatBuffer
    {
        public readonly ConcurrentQueue<(long Sequence, string From, string Text, string Time)> Lines = new();
        public long Sequence;
        public bool Closed;
    }

    private ChatBuffer ChatFor(AgentConnection connection) =>
        _chatBuffers.GetOrAdd(connection, key =>
        {
            var buffer = new ChatBuffer();
            key.EventReceived += message =>
            {
                if (message.Command == Commands.ChatReply && message.As<ChatLineDto>() is { } line)
                {
                    var sequence = Interlocked.Increment(ref buffer.Sequence);
                    buffer.Lines.Enqueue((sequence, line.From, line.Text, line.Time));
                    while (buffer.Lines.Count > 500 && buffer.Lines.TryDequeue(out _))
                    {
                    }

                    buffer.Closed = false;
                }
                else if (message.Command == Commands.ChatClosed)
                {
                    buffer.Closed = true;
                }
            };
            key.Closed += closed => _chatBuffers.TryRemove(key, out _);
            return buffer;
        });

    private readonly Task _acceptLoop;

    public WebDashboard(
        X509Certificate2 certificate,
        int port,
        string passwordHash,
        Func<IReadOnlyList<AgentConnection>> clients,
        Func<AgentConnection, bool> isTabOpen,
        string? agentPackagePath = null,
        X509Certificate2? clientAuthority = null,
        Action<string>? registerClientCertificate = null,
        string? totpSecret = null)
    {
        _certificate = certificate;
        _passwordHash = passwordHash;
        _totpSecret = totpSecret;
        _clients = clients;
        _isTabOpen = isTabOpen;
        _agentPackagePath = agentPackagePath;
        _clientAuthority = clientAuthority;
        _registerClientCertificate = registerClientCertificate;
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        Port = port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port { get; }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch
            {
                break;
            }

            _ = HandleAsync(tcp, cancellationToken);
        }
    }

    /// <summary>Per-connection state for HTTP keep-alive (leftover bytes and close flag).</summary>
    private sealed class ConnectionContext
    {
        public byte[] Pending = Array.Empty<byte>();
        public bool Close;
    }

    private static readonly AsyncLocal<ConnectionContext?> CurrentConnection = new();

    private async Task HandleAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        try
        {
            using (tcp)
            await using (var ssl = new SslStream(tcp.GetStream(), false))
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, cancellationToken);

                var remoteAddress = tcp.Client.RemoteEndPoint?.ToString() ?? "unknown";
                var connection = new ConnectionContext();
                CurrentConnection.Value = connection;
                while (!cancellationToken.IsCancellationRequested)
                {
                    connection.Close = false;
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    idle.CancelAfter(TimeSpan.FromSeconds(60));
                    WebRequest? request;
                    try
                    {
                        request = await ReadRequestAsync(ssl, connection, idle.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (request is null)
                    {
                        break;
                    }

                    await RouteAsync(ssl, request, remoteAddress, cancellationToken);
                    if (connection.Close
                        || (request.Headers.TryGetValue("Connection", out var connectionHeader)
                            && connectionHeader.Contains("close", StringComparison.OrdinalIgnoreCase)))
                    {
                        break;
                    }
                }
            }
        }
        catch
        {
            // A browser dropping the connection is normal.
        }
    }

    /// <summary>Upper bound for a buffered request body (uploads included).</summary>
    private const int MaxBodyBytes = 512 * 1024 * 1024;

    private sealed record WebRequest(string Method, string Path, Dictionary<string, string> Headers, byte[] Body);
    private static async Task<WebRequest?> ReadRequestAsync(Stream stream, ConnectionContext connection, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(8192);
        buffer.AddRange(connection.Pending);
        connection.Pending = Array.Empty<byte>();
        var chunk = new byte[4096];
        var headerEnd = IndexOfHeaderEnd(buffer);
        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                return null;
            }

            for (var i = 0; i < read; i++)
            {
                buffer.Add(chunk[i]);
            }

            headerEnd = IndexOfHeaderEnd(buffer);
            if (buffer.Count > 128 * 1024)
            {
                return null;
            }
        }

        var all = buffer.ToArray();
        var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2)
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var separator = line.IndexOf(':');
            if (separator > 0)
            {
                headers[line[..separator].Trim()] = line[(separator + 1)..].Trim();
            }
        }

        var bodyLength = headers.TryGetValue("Content-Length", out var lengthText) && int.TryParse(lengthText, out var length)
            ? length
            : 0;
        if (bodyLength < 0)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellationToken);
            return null;
        }

        if (bodyLength > MaxBodyBytes)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 413 Payload Too Large\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellationToken);
            return null;
        }

        var body = new byte[bodyLength];
        var already = all.Length - headerEnd - 4;
        if (already > bodyLength)
        {
            // A pipelined request follows: keep its bytes for the next read.
            connection.Pending = all[(headerEnd + 4 + bodyLength)..];
        }

        var copied = Math.Min(already, bodyLength);
        if (copied > 0)
        {
            Array.Copy(all, headerEnd + 4, body, 0, copied);
        }

        var offset = copied;
        while (offset < bodyLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset), cancellationToken);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return new WebRequest(requestLine[0].ToUpperInvariant(), requestLine[1], headers, body);
    }

    private static int IndexOfHeaderEnd(List<byte> buffer)
    {
        for (var i = 3; i < buffer.Count; i++)
        {
            if (buffer[i] == 10 && buffer[i - 1] == 13 && buffer[i - 2] == 10 && buffer[i - 3] == 13)
            {
                return i - 3;
            }
        }

        return -1;
    }

    private async Task RouteAsync(Stream stream, WebRequest request, string remoteAddress, CancellationToken cancellationToken)
    {
        AcceptsGzip.Value = request.Headers.TryGetValue("Accept-Encoding", out var encoding)
                            && encoding.Contains("gzip", StringComparison.OrdinalIgnoreCase);
        HeadRequest.Value = request.Method == "HEAD";
        var path = request.Path.Split('?')[0];
        if (path == "/" || path == "/index.html")
        {
            await RespondAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Page), cancellationToken);
            return;
        }

        if (path == "/manifest.webmanifest")
        {
            await RespondAsync(stream, 200, "OK", "application/manifest+json", Encoding.UTF8.GetBytes(Manifest), "public, max-age=3600", cancellationToken);
            return;
        }

        if (path == "/sw.js")
        {
            await RespondAsync(stream, 200, "OK", "text/javascript; charset=utf-8", Encoding.UTF8.GetBytes(ServiceWorker), "no-cache", cancellationToken);
            return;
        }

        if (path == "/icon.svg")
        {
            await RespondAsync(stream, 200, "OK", "image/svg+xml", Encoding.UTF8.GetBytes(IconSvg), "public, max-age=86400", cancellationToken);
            return;
        }

        if (path is "/icon-192.png" or "/icon-512.png" or "/apple-touch-icon.png" or "/favicon.ico")
        {
            var size = path switch
            {
                "/icon-192.png" => 192,
                "/icon-512.png" => 512,
                _ => 180
            };
            await RespondAsync(stream, 200, "OK", "image/png", GetIconPng(size), "public, max-age=86400", cancellationToken);
            return;
        }

        if (path == "/mobile" || path == "/mobile/" || path == "/mobile/share")
        {
            await RespondAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(MobilePage), cancellationToken);
            return;
        }

        if (path == "/mobile.webmanifest")
        {
            await RespondAsync(stream, 200, "OK", "application/manifest+json", Encoding.UTF8.GetBytes(MobileManifest), "public, max-age=3600", cancellationToken);
            return;
        }

        if (path == "/api/slack/command" && request.Method == "POST")
        {
            await HandleSlackCommandAsync(request, remoteAddress, stream, cancellationToken);
            return;
        }

        if (path == "/api/login" && request.Method == "POST")
        {
            if (IsLoginLockedOut(remoteAddress))
            {
                await RespondJsonAsync(stream, 429, new { error = "too many attempts, retry later" }, cancellationToken);
                return;
            }

            var login = JsonSerializer.Deserialize<LoginRequest>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            var password = login?.Password ?? "";
            if (!ServerConfig.HashMatches(ServerConfig.HashPassword(password), _passwordHash))
            {
                RegisterLoginFailure(remoteAddress);
                await Task.Delay(500, cancellationToken); // slow down guessing
                await RespondJsonAsync(stream, 401, new { error = "invalid password" }, cancellationToken);
                return;
            }

            if (_totpSecret is { Length: > 0 })
            {
                var code = login?.Code ?? "";
                if (code.Length == 0)
                {
                    await RespondJsonAsync(stream, 401, new { error = "code required", totpRequired = true }, cancellationToken);
                    return;
                }

                if (!Totp.Validate(_totpSecret, code))
                {
                    RegisterLoginFailure(remoteAddress);
                    await Task.Delay(500, cancellationToken); // slow down guessing
                    await RespondJsonAsync(stream, 401, new { error = "invalid code", totpRequired = true }, cancellationToken);
                    return;
                }
            }

            _loginFailures.TryRemove(remoteAddress, out _);

            var operatorName = (login?.Operator ?? "").Trim();
            var token = CreateSession(remoteAddress, UserAgentOf(request), operatorName);
            AuditLog.Write("web.login", remoteAddress + (operatorName.Length > 0 ? " as " + operatorName : ""));
            await RespondJsonAsync(stream, 200, new { token }, cancellationToken);
            return;
        }

        if (path == "/api/passkey/login/options" && request.Method == "POST")
        {
            var credentials = PasskeyStore.Load();
            if (credentials.Length == 0)
            {
                await RespondJsonAsync(stream, 400, new { error = "no passkey registered" }, cancellationToken);
                return;
            }

            var challenge = NewChallenge("login");
            await RespondJsonAsync(stream, 200, new
            {
                challenge,
                rpId = RpIdOf(request),
                allowCredentials = credentials.Select(item => new { type = "public-key", id = item.Id }).ToArray()
            }, cancellationToken);
            return;
        }

        if (path == "/api/passkey/login/verify" && request.Method == "POST")
        {
            PasskeyAssertionDto? assertion = null;
            try
            {
                assertion = JsonSerializer.Deserialize<PasskeyAssertionDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            }
            catch
            {
                // Rejected below.
            }

            if (assertion?.Id is not { Length: > 0 } id
                || assertion.ClientDataJSON is null
                || assertion.AuthenticatorData is null
                || assertion.Signature is null)
            {
                await RespondJsonAsync(stream, 400, new { error = "invalid assertion" }, cancellationToken);
                return;
            }

            var credential = PasskeyStore.Load().FirstOrDefault(item => item.Id == id);
            byte[] clientData;
            try { clientData = Base64Url.Decode(assertion.ClientDataJSON); }
            catch { clientData = Array.Empty<byte>(); }
            var challenge = clientData.Length > 0 ? WebAuthn.ParseClientData(clientData).Challenge : "";
            if (credential is null || !ConsumeChallenge(challenge, "login"))
            {
                await RespondJsonAsync(stream, 401, new { error = "unknown credential or expired challenge" }, cancellationToken);
                return;
            }

            try
            {
                using var key = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint
                    {
                        X = Base64Url.Decode(credential.X),
                        Y = Base64Url.Decode(credential.Y)
                    }
                });
                var signCount = WebAuthn.VerifyAssertion(
                    clientData,
                    Base64Url.Decode(assertion.AuthenticatorData),
                    Base64Url.Decode(assertion.Signature),
                    challenge,
                    OriginOf(request),
                    RpIdOf(request),
                    key,
                    credential.SignCount);
                PasskeyStore.UpdateSignCount(id, signCount);
            }
            catch (Exception exception)
            {
                await RespondJsonAsync(stream, 401, new { error = exception.Message }, cancellationToken);
                return;
            }

            var passkeyToken = CreateSession(remoteAddress, UserAgentOf(request), credential.Name);
            AuditLog.Write("web.loginPasskey", credential.Name + " from " + remoteAddress);
            await RespondJsonAsync(stream, 200, new { token = passkeyToken }, cancellationToken);
            return;
        }

        if (!IsAuthenticated(request))
        {
            await RespondJsonAsync(stream, 401, new { error = "authentication required" }, cancellationToken);
            return;
        }

        if (path == "/api/push/key")
        {
            await RespondJsonAsync(stream, 200, new { publicKey = _vapid.Value.PublicKey }, cancellationToken);
            return;
        }

        if (path == "/api/push/subscribe" && request.Method == "POST")
        {
            PushSubscriptionDto? body = null;
            try
            {
                body = JsonSerializer.Deserialize<PushSubscriptionDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            }
            catch
            {
                // Invalid JSON is rejected below.
            }

            if (body?.Endpoint is not { Length: > 0 } endpoint
                || body.Keys?.P256dh is not { Length: > 0 } p256dh
                || body.Keys?.Auth is not { Length: > 0 } auth)
            {
                await RespondJsonAsync(stream, 400, new { error = "invalid subscription" }, cancellationToken);
                return;
            }

            PushStore.Add(new WebPush.Subscription(endpoint, p256dh, auth));
            await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
            return;
        }

        if (path == "/api/push/unsubscribe" && request.Method == "POST")
        {
            var body = JsonSerializer.Deserialize<PushUnsubscribeDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            var removed = body?.Endpoint is { Length: > 0 } endpoint && PushStore.Remove(endpoint);
            await RespondJsonAsync(stream, 200, new { ok = true, removed }, cancellationToken);
            return;
        }

        if (path == "/api/push/test" && request.Method == "POST")
        {
            var (sent, failed) = await SendPushAsync("Argus", "Test notification", "/mobile/", cancellationToken);
            await RespondJsonAsync(stream, 200, new { sent, failed }, cancellationToken);
            return;
        }

        if (path == "/api/logout" && request.Method == "POST")
        {
            var token = TokenOf(request);
            if (token.Length > 0 && _sessions.TryRemove(token, out _))
            {
                AuditLog.Write("web.logout", remoteAddress);
            }

            await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
            return;
        }

        if (path == "/api/sessions")
        {
            var current = TokenOf(request);
            var now = DateTimeOffset.UtcNow;
            var sessions = _sessions.Values
                .Where(session => session.Expires > now)
                .OrderByDescending(session => session.Created)
                .Select(session => new
                {
                    id = session.Id,
                    created = session.Created.ToUnixTimeMilliseconds(),
                    expires = session.Expires.ToUnixTimeMilliseconds(),
                    address = session.RemoteAddress,
                    userAgent = session.UserAgent,
                    @operator = session.Operator,
                    current = session.Token == current
                })
                .ToArray();
            await RespondJsonAsync(stream, 200, sessions, cancellationToken);
            return;
        }

        if (path == "/api/sessions/revoke" && request.Method == "POST")
        {
            var body = JsonSerializer.Deserialize<SessionIdDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            var current = TokenOf(request);
            var target = _sessions.Values.FirstOrDefault(session => session.Id == (body?.Id ?? ""));
            if (target is null)
            {
                await RespondJsonAsync(stream, 404, new { error = "session not found" }, cancellationToken);
                return;
            }

            if (target.Token == current)
            {
                await RespondJsonAsync(stream, 400, new { error = "current session: use logout" }, cancellationToken);
                return;
            }

            _sessions.TryRemove(target.Token, out _);
            AuditLog.Write("web.sessionRevoke", target.RemoteAddress);
            await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
            return;
        }

        if (path == "/api/sessions/revoke-all" && request.Method == "POST")
        {
            var current = TokenOf(request);
            var removed = 0;
            foreach (var session in _sessions.Values.Where(session => session.Token != current).ToArray())
            {
                if (_sessions.TryRemove(session.Token, out _))
                {
                    removed++;
                }
            }

            AuditLog.Write("web.sessionRevokeAll", removed.ToString());
            await RespondJsonAsync(stream, 200, new { ok = true, removed }, cancellationToken);
            return;
        }

        if (path == "/api/latency" && request.Method == "POST")
        {
            var agents = _clients().Take(25).ToArray();
            var results = await Task.WhenAll(agents.Select(async connection =>
            {
                long? latency = null;
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    await connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(3), cancellationToken);
                    latency = (long)Math.Round((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
                catch
                {
                    // Unreachable agent: no latency sample.
                }

                return new { name = connection.Hello?.Name ?? "?", latencyMs = latency };
            }));
            await RespondJsonAsync(stream, 200, results, cancellationToken);
            return;
        }

        if (path == "/api/passkeys")
        {
            var passkeys = PasskeyStore.Load()
                .Select(item => new { id = item.Id, name = item.Name, created = item.Created })
                .ToArray();
            await RespondJsonAsync(stream, 200, passkeys, cancellationToken);
            return;
        }

        if (path == "/api/passkey/register/options" && request.Method == "POST")
        {
            var challenge = NewChallenge("register");
            await RespondJsonAsync(stream, 200, new
            {
                challenge,
                rp = new { name = "Argus", id = RpIdOf(request) },
                user = new
                {
                    id = Base64Url.Encode(Encoding.UTF8.GetBytes("argus-operator")),
                    name = "operator",
                    displayName = "Argus operator"
                },
                pubKeyCredParams = new[] { new { type = "public-key", alg = -7 } },
                timeout = 60000,
                attestation = "none",
                authenticatorSelection = new { userVerification = "required", residentKey = "preferred" },
                excludeCredentials = PasskeyStore.Load().Select(item => new { type = "public-key", id = item.Id }).ToArray()
            }, cancellationToken);
            return;
        }

        if (path == "/api/passkey/register/verify" && request.Method == "POST")
        {
            PasskeyRegistrationDto? registration = null;
            try
            {
                registration = JsonSerializer.Deserialize<PasskeyRegistrationDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            }
            catch
            {
                // Rejected below.
            }

            if (registration?.ClientDataJSON is null || registration.AttestationObject is null)
            {
                await RespondJsonAsync(stream, 400, new { error = "invalid registration" }, cancellationToken);
                return;
            }

            byte[] clientData;
            try { clientData = Base64Url.Decode(registration.ClientDataJSON); }
            catch { clientData = Array.Empty<byte>(); }
            var challenge = clientData.Length > 0 ? WebAuthn.ParseClientData(clientData).Challenge : "";
            if (!ConsumeChallenge(challenge, "register"))
            {
                await RespondJsonAsync(stream, 400, new { error = "expired challenge" }, cancellationToken);
                return;
            }

            try
            {
                var (credentialId, publicKey) = WebAuthn.VerifyRegistration(
                    clientData,
                    Base64Url.Decode(registration.AttestationObject),
                    challenge,
                    OriginOf(request),
                    RpIdOf(request));
                using (publicKey)
                {
                    var parameters = publicKey.ExportParameters(false);
                    var name = string.IsNullOrWhiteSpace(registration.Name) ? "Passkey" : registration.Name.Trim();
                    PasskeyStore.Add(new PasskeyStore.Entry(
                        Base64Url.Encode(credentialId),
                        name,
                        Base64Url.Encode(parameters.Q.X!),
                        Base64Url.Encode(parameters.Q.Y!),
                        0,
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                    AuditLog.Write("web.passkeyAdded", name);
                }
            }
            catch (Exception exception)
            {
                await RespondJsonAsync(stream, 400, new { error = exception.Message }, cancellationToken);
                return;
            }

            await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
            return;
        }

        if (path == "/api/passkey/delete" && request.Method == "POST")
        {
            var body = JsonSerializer.Deserialize<PasskeyIdDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
            var removed = body?.Id is { Length: > 0 } id && PasskeyStore.Remove(id);
            AuditLog.Write("web.passkeyRemoved", removed.ToString());
            await RespondJsonAsync(stream, 200, new { ok = true, removed }, cancellationToken);
            return;
        }

        if (path == "/api/status")
        {
            await RespondJsonAsync(stream, 200, new
            {
                clients = _clients().Count,
                uptime = Environment.TickCount64 / 1000,
                port = Port
            }, cancellationToken);
            return;
        }

        if (path == "/api/clients")
        {
            var clients = _clients()
                .OrderBy(connection => connection.Hello?.Name, StringComparer.OrdinalIgnoreCase)
                .Select(connection => new
                {
                    name = connection.Hello?.Name ?? "?",
                    user = connection.Hello?.User ?? "",
                    os = connection.Hello?.Os ?? "",
                    address = connection.RemoteAddress,
                    elevated = connection.Hello?.Elevated ?? false,
                    version = connection.Hello?.Version ?? "",
                    connected = !connection.IsClosed
                }).ToArray();
            await RespondJsonAsync(stream, 200, clients, cancellationToken);
            return;
        }

        if (path == "/api/ha/state")
        {
            var machines = _clients()
                .OrderBy(connection => connection.Hello?.Name, StringComparer.OrdinalIgnoreCase)
                .Select(connection => new
                {
                    name = connection.Hello?.Name ?? "?",
                    user = connection.Hello?.User ?? "",
                    os = connection.Hello?.Os ?? "",
                    arch = connection.Hello?.Arch ?? "",
                    version = connection.Hello?.Version ?? "",
                    address = connection.RemoteAddress,
                    elevated = connection.Hello?.Elevated ?? false,
                    online = !connection.IsClosed
                }).ToArray();
            await RespondJsonAsync(stream, 200, new
            {
                online = machines.Count(machine => machine.online),
                total = machines.Length,
                machines
            }, cancellationToken);
            return;
        }

        if (path == "/api/meta")
        {
            var meta = ClientMetaStore.List()
                .ToDictionary(
                    pair => pair.Machine,
                    pair => new
                    {
                        tag = pair.Meta.Tag,
                        note = pair.Meta.Note,
                        color = pair.Meta.Color,
                        favorite = pair.Meta.Favorite,
                        ticketStatus = pair.Meta.TicketStatus,
                        lastSeen = pair.Meta.LastSeen,
                        connectionCount = pair.Meta.ConnectionCount,
                        diskAlertPercent = pair.Meta.DiskAlertPercent
                    },
                    StringComparer.OrdinalIgnoreCase);
            await RespondJsonAsync(stream, 200, meta, cancellationToken);
            return;
        }

        if (path == "/api/audit")
        {
            var count = 200;
            if (ParseQuery(request.Path).TryGetValue("count", out var countText) && int.TryParse(countText, out var parsed))
            {
                count = parsed;
            }

            var lines = File.Exists(AuditLog.FilePath)
                ? File.ReadLines(AuditLog.FilePath).TakeLast(Math.Clamp(count, 1, 5000)).ToArray()
                : Array.Empty<string>();
            await RespondJsonAsync(stream, 200, new { entries = lines }, cancellationToken);
            return;
        }

        if (path == "/api/audit/verify")
        {
            var (ok, message) = AuditLog.Verify();
            await RespondJsonAsync(stream, 200, new { ok, message }, cancellationToken);
            return;
        }

        if (path == "/api/server")
        {
            await RespondJsonAsync(stream, 200, new
            {
                name = Environment.MachineName,
                version = Versions.Agent,
                webPort = Port,
                clients = _clients().Count,
                readOnly = RoleContext.ReadOnly
            }, cancellationToken);
            return;
        }

        if (path == "/api/build-info")
        {
            await RespondJsonAsync(stream, 200, new
            {
                packageAvailable = _agentPackagePath is not null && Directory.Exists(_agentPackagePath),
                packagePath = _agentPackagePath,
                fingerprint = Certificates.Fingerprint(_certificate),
                caAvailable = _clientAuthority is not null
            }, cancellationToken);
            return;
        }

        if (path == "/api/build-client" && request.Method == "POST")
        {
            await BuildClientAsync(stream, request, cancellationToken);
            return;
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 4 && segments[0] == "api" && segments[1] == "client")
        {
            var name = Uri.UnescapeDataString(segments[2]);
            var connection = _clients().FirstOrDefault(candidate =>
                string.Equals(candidate.Hello?.Name, name, StringComparison.OrdinalIgnoreCase));
            if (connection is null)
            {
                await RespondJsonAsync(stream, 404, new { error = "client not found" }, cancellationToken);
                return;
            }

            switch (segments[3])
            {
                case "command" when request.Method == "POST":
                    await RunCommandAsync(stream, connection, request, cancellationToken);
                    return;
                case "screen":
                    await CaptureScreenAsync(stream, connection, request, cancellationToken);
                    return;
                case "screenshot":
                    await CaptureScreenshotAsync(stream, connection, request, cancellationToken);
                    return;
                case "stats":
                    await SendStatsAsync(stream, connection, cancellationToken);
                    return;
                case "updates":
                    await ClientUpdatesAsync(stream, connection, cancellationToken);
                    return;
                case "disk-speed":
                    await ClientLongCommandAsync(stream, connection, Commands.AdminDiskSpeed, 180, cancellationToken);
                    return;
                case "disconnect" when request.Method == "POST":
                    await DisconnectClientAsync(stream, connection, request, cancellationToken);
                    return;
                case "download":
                    await DownloadAsync(stream, connection, request, cancellationToken);
                    return;
                case "upload" when request.Method == "POST":
                    await UploadAsync(stream, connection, request, cancellationToken);
                    return;
                case "shell" when segments.Length >= 5:
                    await HandleShellAsync(stream, connection, segments[4], request, cancellationToken);
                    return;
                case "chat" when segments.Length >= 5:
                    await HandleChatAsync(stream, connection, segments[4], request, cancellationToken);
                    return;
                case "meta" when request.Method == "POST":
                    await HandleMetaAsync(stream, connection, request, cancellationToken);
                    return;
                case "meta":
                    await RespondJsonAsync(stream, 200, DescribeMeta(connection), cancellationToken);
                    return;
                case "stream":
                    await StreamScreenAsync(stream, connection, request, cancellationToken);
                    return;
                case "stream.h264":
                    await StreamH264Async(stream, connection, request, cancellationToken);
                    return;
                case "audio":
                    await StreamAudioAsync(stream, connection, cancellationToken);
                    return;
                default:
                    await RespondJsonAsync(stream, 404, new { error = "unknown endpoint" }, cancellationToken);
                    return;
            }
        }

        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            const string notFound = """
<!DOCTYPE html>
<html lang="en">
<head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Not found - Argus</title></head>
<body style="font-family:system-ui,sans-serif;background:#0b1220;color:#e6edf8;text-align:center;padding:48px 16px">
<h1>404</h1>
<p>Page not found.</p>
<p><a style="color:#4da3ff" href="/">Dashboard</a> &middot; <a style="color:#4da3ff" href="/mobile/">Mobile</a></p>
</body>
</html>
""";
            await RespondAsync(stream, 404, "Not Found", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(notFound), cancellationToken);
            return;
        }

        await RespondJsonAsync(stream, 404, new { error = "not found" }, cancellationToken);
    }

    private sealed record LoginRequest(string Password, string? Code = null, string? Operator = null);

    private sealed record PushSubscriptionDto(string? Endpoint, PushKeysDto? Keys);

    private sealed record PushKeysDto(string? P256dh, string? Auth);

    private sealed record PushUnsubscribeDto(string? Endpoint);

    private sealed record SessionIdDto(string? Id);

    private sealed record PasskeyRegistrationDto(string? Name, string? ClientDataJSON, string? AttestationObject);

    private sealed record PasskeyAssertionDto(string? Id, string? ClientDataJSON, string? AuthenticatorData, string? Signature);

    private sealed record PasskeyIdDto(string? Id);

    private sealed record CommandRequest(string Command, JsonElement? Payload);

    private static string TokenOf(WebRequest request)
    {
        var header = request.Headers.TryGetValue("Authorization", out var authorization) ? authorization : "";
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : "";
        if (token.Length == 0 && ParseQuery(request.Path).TryGetValue("token", out var queryToken))
        {
            token = queryToken;
        }

        return token;
    }

    private bool IsAuthenticated(WebRequest request)
    {
        var token = TokenOf(request);
        if (token.Length == 0)
        {
            return false;
        }

        if (!_sessions.TryGetValue(token, out var session))
        {
            return false;
        }

        if (session.Expires < DateTimeOffset.UtcNow)
        {
            _sessions.TryRemove(token, out _);
            return false;
        }

        return true;
    }

    private async Task RunCommandAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        CommandRequest? command;
        try
        {
            command = JsonSerializer.Deserialize<CommandRequest>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
        }
        catch
        {
            await RespondJsonAsync(stream, 400, new { error = "invalid JSON" }, cancellationToken);
            return;
        }

        if (command is null || string.IsNullOrWhiteSpace(command.Command))
        {
            await RespondJsonAsync(stream, 400, new { error = "command required" }, cancellationToken);
            return;
        }

        if (RoleContext.ReadOnly && RoleContext.IsWriteCommand(command.Command))
        {
            await RespondJsonAsync(stream, 403, new { error = "read-only mode: command blocked" }, cancellationToken);
            return;
        }

        if (RoleContext.IsWriteCommand(command.Command))
        {
            AuditLog.Write("web.command", $"{OperatorOf(request)} {connection.Hello?.Name ?? "?"} {command.Command}");
        }

        try
        {
            var response = await connection.RequestAsync(command.Command, command.Payload, TimeSpan.FromSeconds(120));
            var payload = response.Payload?.GetRawText() ?? "null";
            await RespondAsync(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(payload), cancellationToken);
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
    }

    /// <summary>Starts the JPEG stream, keeps one frame, stops it again.</summary>
    private Task CaptureScreenAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken) =>
        CaptureImageAsync(stream, connection, request, false, cancellationToken);

    /// <summary>Same capture, but decoded and re-encoded as PNG for saving or sharing.</summary>
    private Task CaptureScreenshotAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken) =>
        CaptureImageAsync(stream, connection, request, true, cancellationToken);

    private async Task CaptureImageAsync(Stream stream, AgentConnection connection, WebRequest request, bool png, CancellationToken cancellationToken)
    {
        if (_isTabOpen(connection))
        {
            await RespondJsonAsync(stream, 409, new { error = "close the dashboard tab of this client first" }, cancellationToken);
            return;
        }

        var frame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnBinary(int channel, byte[] data)
        {
            if (channel == Commands.ScreenChannel && data.Length > 2 && (data[0] == 0 || data[0] == 1))
            {
                frame.TrySetResult(data);
            }
        }

        connection.BinaryReceived += OnBinary;
        try
        {
            await connection.RequestAsync(
                Commands.ScreenStart,
                new
                {
                    monitor = QueryInt(request, "monitor", 0, 0, 15),
                    maxWidth = QueryInt(request, "width", png ? 1600 : 1280, 320, 2560),
                    quality = QueryInt(request, "quality", png ? 80 : 50, 20, 90),
                    fps = 5,
                    codec = "jpeg",
                    x = QueryInt(request, "x", 0, 0, 100_000),
                    y = QueryInt(request, "y", 0, 0, 100_000),
                    width = QueryInt(request, "w", 0, 0, 100_000),
                    height = QueryInt(request, "h", 0, 0, 100_000)
                },
                TimeSpan.FromSeconds(10));
            var data = await frame.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            var header = (data[0] & 1) == 1 ? 17 : 1;
            if (!png)
            {
                await RespondAsync(stream, 200, "OK", "image/jpeg", data[header..], cancellationToken);
                return;
            }

            using var image = Image.FromStream(new MemoryStream(data, header, data.Length - header));
            using var output = new MemoryStream();
            image.Save(output, System.Drawing.Imaging.ImageFormat.Png);
            await RespondAsync(stream, 200, "OK", "image/png", output.ToArray(), cancellationToken);
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
        finally
        {
            connection.BinaryReceived -= OnBinary;
            try
            {
                await connection.RequestAsync(Commands.ScreenStop, null, TimeSpan.FromSeconds(3));
            }
            catch
            {
                // The connection may be gone.
            }
        }
    }

    /// <summary>Windows updates available on the target. The scan can take minutes, so the timeout is long.</summary>
    private Task ClientUpdatesAsync(Stream stream, AgentConnection connection, CancellationToken cancellationToken) =>
        ClientLongCommandAsync(stream, connection, Commands.AdminUpdatesList, 300, cancellationToken);

    /// <summary>Runs a slow agent command and forwards its JSON payload.</summary>
    private async Task ClientLongCommandAsync(Stream stream, AgentConnection connection, string command, int timeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            var response = await connection.RequestAsync(command, null, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
            var payload = response.Payload?.GetRawText() ?? "null";
            await RespondAsync(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(payload), cancellationToken);
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
    }

    /// <summary>Round-trip latency and traffic counters for the mobile status bar.</summary>
    private async Task SendStatsAsync(Stream stream, AgentConnection connection, CancellationToken cancellationToken)
    {
        long? latency = null;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5), cancellationToken);
            latency = (long)Math.Round((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }
        catch
        {
            // A missed ping is not fatal: the client may be busy or gone.
        }

        connection.ChannelBytes.TryGetValue(Commands.ScreenChannel, out var screenBytes);
        await RespondJsonAsync(stream, 200, new
        {
            connected = !connection.IsClosed,
            latencyMs = latency,
            bytesSent = connection.BytesSent,
            bytesReceived = connection.BytesReceived,
            screenBytes,
            channels = connection.ChannelBytes.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            sampledAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, cancellationToken);
    }

    /// <summary>Closes the agent connection from the dashboard (audited, blocked in read-only mode).</summary>
    private async Task DisconnectClientAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        if (RoleContext.ReadOnly)
        {
            await RespondJsonAsync(stream, 403, new { error = "read-only mode: disconnect blocked" }, cancellationToken);
            return;
        }

        var name = connection.Hello?.Name ?? "?";
        AuditLog.Write("web.disconnect", $"{OperatorOf(request)} {name}");
        await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
        try
        {
            await connection.DisposeAsync();
        }
        catch
        {
            // Already closed.
        }
    }

    private static int QueryInt(WebRequest request, string name, int fallback, int minimum, int maximum) =>
        ParseQuery(request.Path).TryGetValue(name, out var text) && int.TryParse(text, out var value)
            ? Math.Clamp(value, minimum, maximum)
            : fallback;

    private static Dictionary<string, string> ParseQuery(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = path.IndexOf('?');
        if (index < 0)
        {
            return result;
        }

        foreach (var pair in path[(index + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator > 0)
            {
                result[Uri.UnescapeDataString(pair[..separator])] = Uri.UnescapeDataString(pair[(separator + 1)..]);
            }
        }

        return result;
    }

    /// <summary>Streams a remote file to the browser (Content-Length from fs.properties).</summary>
    private async Task DownloadAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        if (!ParseQuery(request.Path).TryGetValue("path", out var path) || path.Length == 0)
        {
            await RespondJsonAsync(stream, 400, new { error = "path required" }, cancellationToken);
            return;
        }

        var headerSent = false;
        try
        {
            var propertiesResponse = await connection.RequestAsync(Commands.FileProperties, new { path }, TimeSpan.FromSeconds(30));
            var properties = propertiesResponse.As<FilePropertiesDto>() ?? throw new InvalidOperationException("Invalid properties response");
            if (properties.IsDirectory)
            {
                await RespondJsonAsync(stream, 400, new { error = "path is a directory" }, cancellationToken);
                return;
            }

            // Optional resume: "Range: bytes=<start>-" (the agent streams from an offset).
            var offset = 0L;
            if (request.Headers.TryGetValue("Range", out var range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var rangeValue = range[6..].Split(',')[0].Trim();
                var dash = rangeValue.IndexOf('-');
                if (dash >= 0 && long.TryParse(rangeValue[..dash], out var start) && start >= 0 && start < properties.Size)
                {
                    offset = start;
                }
            }

            var length = properties.Size - offset;
            var channel = connection.AllocateChannel();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.RegisterChannel(
                channel,
                data =>
                {
                    try
                    {
                        stream.Write(data, 0, data.Length);
                    }
                    catch
                    {
                        finished.TrySetResult();
                    }
                },
                () => finished.TrySetResult());

            var header = new StringBuilder();
            header.Append(offset > 0 ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
            header.Append("Content-Type: application/octet-stream\r\n");
            header.Append("Accept-Ranges: bytes\r\n");
            header.Append($"Content-Length: {length}\r\n");
            if (offset > 0)
            {
                header.Append($"Content-Range: bytes {offset}-{properties.Size - 1}/{properties.Size}\r\n");
            }

            header.Append($"Content-Disposition: attachment; filename=\"{Path.GetFileName(path)}\"\r\n");
            AppendSecurityHeaders(header);
            if (CurrentConnection.Value is { } downloadConnection) downloadConnection.Close = true;
            header.Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);
            headerSent = true;

            await connection.RequestAsync(Commands.FileDownload, new { path, channel, offset, length }, TimeSpan.FromSeconds(30));
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(120), cancellationToken);
        }
        catch (Exception exception)
        {
            if (!headerSent)
            {
                await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
            }
        }
    }

    /// <summary>Writes the raw request body to a remote file.</summary>
    private async Task UploadAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        if (!ParseQuery(request.Path).TryGetValue("path", out var path) || path.Length == 0)
        {
            await RespondJsonAsync(stream, 400, new { error = "path required" }, cancellationToken);
            return;
        }

        try
        {
            var channel = connection.AllocateChannel();
            await connection.RequestAsync(
                Commands.FileUpload,
                new { path, channel, size = (long)request.Body.Length, offset = 0L },
                TimeSpan.FromSeconds(30));
            for (var offset = 0; offset < request.Body.Length; offset += 64 * 1024)
            {
                var size = Math.Min(64 * 1024, request.Body.Length - offset);
                await connection.SendBinaryAsync(channel, request.Body.AsMemory(offset, size), cancellationToken);
            }

            await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty, cancellationToken);
            AuditLog.Write("web.upload", $"{OperatorOf(request)} {connection.Hello?.Name ?? "?"} {path}");
            await RespondJsonAsync(stream, 200, new { ok = true, size = request.Body.Length }, cancellationToken);
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
    }

    private sealed record ShellStartRequestDto(string ShellType);

    private sealed record ShellWriteDto(int ShellId, string Line);

    /// <summary>Interactive shell over HTTP: start, write, stop, and poll the output buffer.</summary>
    private async Task HandleShellAsync(Stream stream, AgentConnection connection, string action, WebRequest request, CancellationToken cancellationToken)
    {
        var buffer = BufferFor(connection);
        try
        {
            switch (action)
            {
                case "start":
                {
                    EnsureWritable(Commands.ShellStart);
                    var body = JsonSerializer.Deserialize<ShellStartRequestDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options)
                               ?? new ShellStartRequestDto("cmd");
                    var response = await connection.RequestAsync(Commands.ShellStart, new { shellType = body.ShellType }, TimeSpan.FromSeconds(30));
                    var started = response.As<ShellStartDto>() ?? throw new InvalidOperationException("Invalid shell response");
                    lock (buffer.Shells)
                    {
                        buffer.Shells.Add(started.ShellId);
                    }

                    await RespondJsonAsync(stream, 200, new { shellId = started.ShellId }, cancellationToken);
                    break;
                }
                case "write":
                {
                    EnsureWritable(Commands.ShellWrite);
                    var body = JsonSerializer.Deserialize<ShellWriteDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options)
                               ?? throw new InvalidOperationException("Invalid payload");
                    await connection.RequestAsync(Commands.ShellWrite, new { shellId = body.ShellId, line = body.Line }, TimeSpan.FromSeconds(30));
                    await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
                    break;
                }
                case "stop":
                {
                    EnsureWritable(Commands.ShellStop);
                    var body = JsonSerializer.Deserialize<ShellWriteDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options)
                               ?? throw new InvalidOperationException("Invalid payload");
                    await connection.RequestAsync(Commands.ShellStop, new { shellId = body.ShellId }, TimeSpan.FromSeconds(30));
                    lock (buffer.Shells)
                    {
                        buffer.Shells.Remove(body.ShellId);
                    }

                    await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
                    break;
                }
                case "output":
                {
                    var after = ParseQuery(request.Path).TryGetValue("after", out var afterText) && long.TryParse(afterText, out var parsed)
                        ? parsed
                        : 0;
                    var lines = buffer.Lines
                        .Where(line => line.Sequence > after)
                        .Take(500)
                        .Select(line => line.Text)
                        .ToArray();
                    var cursor = buffer.Lines.IsEmpty ? after : buffer.Lines.Max(line => line.Sequence);
                    await RespondJsonAsync(stream, 200, new { cursor, lines }, cancellationToken);
                    break;
                }
                default:
                    await RespondJsonAsync(stream, 404, new { error = "unknown shell action" }, cancellationToken);
                    break;
            }
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
    }

    private sealed record ChatSendDto(string Text);

    /// <summary>Chat with the target user over HTTP: send, poll the transcript, close.</summary>
    private async Task HandleChatAsync(Stream stream, AgentConnection connection, string action, WebRequest request, CancellationToken cancellationToken)
    {
        var buffer = ChatFor(connection);
        try
        {
            switch (action)
            {
                case "send":
                {
                    EnsureWritable(Commands.ChatMessage);
                    var body = JsonSerializer.Deserialize<ChatSendDto>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
                    if (body is null || string.IsNullOrWhiteSpace(body.Text))
                    {
                        await RespondJsonAsync(stream, 400, new { error = "text required" }, cancellationToken);
                        return;
                    }

                    var line = new ChatLineDto(Environment.UserName, body.Text.Trim(), DateTime.Now.ToString("HH:mm:ss"));
                    await connection.RequestAsync(Commands.ChatMessage, line, TimeSpan.FromSeconds(15));
                    AuditLog.Write("web.chat", $"{OperatorOf(request)} {connection.Hello?.Name ?? "?"}");
                    var sequence = Interlocked.Increment(ref buffer.Sequence);
                    buffer.Lines.Enqueue((sequence, line.From, line.Text, line.Time));
                    buffer.Closed = false;
                    await RespondJsonAsync(stream, 200, new { ok = true, sequence }, cancellationToken);
                    break;
                }
                case "output":
                {
                    var after = ParseQuery(request.Path).TryGetValue("after", out var afterText) && long.TryParse(afterText, out var parsed)
                        ? parsed
                        : 0;
                    var lines = buffer.Lines
                        .Where(line => line.Sequence > after)
                        .Take(200)
                        .Select(line => new { sequence = line.Sequence, from = line.From, text = line.Text, time = line.Time })
                        .ToArray();
                    var cursor = buffer.Lines.IsEmpty ? after : buffer.Lines.Max(line => line.Sequence);
                    await RespondJsonAsync(stream, 200, new { cursor, closed = buffer.Closed, lines }, cancellationToken);
                    break;
                }
                case "close":
                {
                    EnsureWritable(Commands.ChatClose);
                    await connection.RequestAsync(Commands.ChatClose, null, TimeSpan.FromSeconds(5));
                    buffer.Closed = true;
                    await RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
                    break;
                }
                default:
                    await RespondJsonAsync(stream, 404, new { error = "unknown chat action" }, cancellationToken);
                    break;
            }
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("Read-only", StringComparison.OrdinalIgnoreCase))
        {
            await RespondJsonAsync(stream, 403, new { error = exception.Message }, cancellationToken);
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
    }

    private static readonly System.Drawing.Imaging.ImageCodecInfo JpegEncoder =
        System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
            .First(codec => codec.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);

    private static byte[] EncodeJpeg(Bitmap bitmap, long quality)
    {
        using var memory = new MemoryStream();
        using var parameters = new System.Drawing.Imaging.EncoderParameters(1);
        parameters.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        bitmap.Save(memory, JpegEncoder, parameters);
        return memory.ToArray();
    }

    /// <summary>Live screen as an MJPEG stream (multipart/x-mixed-replace) for the browser.</summary>
    private async Task StreamScreenAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        if (_isTabOpen(connection))
        {
            await RespondJsonAsync(stream, 409, new { error = "close the dashboard tab of this client first" }, cancellationToken);
            return;
        }

        var monitor = QueryInt(request, "monitor", 0, 0, 15);
        var width = QueryInt(request, "width", 1280, 320, 2560);
        var quality = QueryInt(request, "quality", 50, 20, 90);
        var fps = QueryInt(request, "fps", 8, 1, 15);
        var maxKbps = QueryInt(request, "maxKbps", 0, 0, 50_000);
        var regionX = QueryInt(request, "x", 0, 0, 100_000);
        var regionY = QueryInt(request, "y", 0, 0, 100_000);
        var regionWidth = QueryInt(request, "w", 0, 0, 100_000);
        var regionHeight = QueryInt(request, "h", 0, 0, 100_000);
        var encodeInterval = Math.Max(50, 1000 / fps);

        if (CurrentConnection.Value is { } streamConnection) streamConnection.Close = true;
        var header = new StringBuilder();
        header.Append("HTTP/1.1 200 OK\r\n");
        header.Append("Content-Type: multipart/x-mixed-replace; boundary=frame\r\n");
        header.Append("Cache-Control: no-store\r\n");
        AppendSecurityHeaders(header);
        header.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);

        var queue = System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(2)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest
        });
        connection.RegisterChannel(
            Commands.ScreenChannel,
            data => queue.Writer.TryWrite(data),
            () => queue.Writer.TryComplete());
        Bitmap? canvas = null;
        try
        {
            await connection.RequestAsync(
                Commands.ScreenStart,
                new { monitor, maxWidth = width, quality, fps, maxKbps, codec = "jpeg", x = regionX, y = regionY, width = regionWidth, height = regionHeight },
                TimeSpan.FromSeconds(10));
            var lastEncode = 0L;
            await foreach (var data in queue.Reader.ReadAllAsync(cancellationToken))
            {
                if (data.Length < 2)
                {
                    continue;
                }

                var delta = (data[0] & 1) == 1;
                var headerLength = delta ? 17 : 1;
                if (data.Length <= headerLength)
                {
                    continue;
                }

                int x = 0, y = 0;
                if (delta)
                {
                    x = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1));
                    y = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(5));
                }

                using var region = Image.FromStream(new MemoryStream(data, headerLength, data.Length - headerLength));
                if (delta && canvas is not null)
                {
                    using var graphics = Graphics.FromImage(canvas);
                    graphics.DrawImage(region, x, y);
                }
                else
                {
                    var previous = canvas;
                    canvas = new Bitmap(region);
                    previous?.Dispose();
                }

                // Re-encode the canvas at the requested fps (the agent deltas are useless to a browser).
                var now = Environment.TickCount64;
                if (canvas is null || now - lastEncode < encodeInterval)
                {
                    continue;
                }

                lastEncode = now;
                var jpeg = EncodeJpeg(canvas, quality);
                var part = new StringBuilder();
                part.Append("--frame\r\n");
                part.Append("Content-Type: image/jpeg\r\n");
                part.Append($"Content-Length: {jpeg.Length}\r\n\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(part.ToString()), cancellationToken);
                await stream.WriteAsync(jpeg, cancellationToken);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
        }
        catch
        {
            // Browser closed or agent gone.
        }
        finally
        {
            canvas?.Dispose();
            connection.UnregisterChannel(Commands.ScreenChannel);
            try
            {
                await connection.RequestAsync(Commands.ScreenStop, null, TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Already gone.
            }
        }
    }

    /// <summary>
    /// Raw H.264 frames for WebCodecs clients. Each frame is framed as
    /// [length: 4 bytes big-endian][codec byte][Annex B payload]; the codec byte is
    /// the agent frame header (2 = H.264, 0/1 = JPEG fallback).
    /// </summary>
    private async Task StreamH264Async(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        if (_isTabOpen(connection))
        {
            await RespondJsonAsync(stream, 409, new { error = "close the dashboard tab of this client first" }, cancellationToken);
            return;
        }

        var monitor = QueryInt(request, "monitor", 0, 0, 15);
        var width = QueryInt(request, "width", 1280, 320, 2560);
        var quality = QueryInt(request, "quality", 55, 20, 90);
        var fps = QueryInt(request, "fps", 15, 1, 30);
        var maxKbps = QueryInt(request, "maxKbps", 0, 0, 50_000);

        if (CurrentConnection.Value is { } h264Connection) h264Connection.Close = true;
        var header = new StringBuilder();
        header.Append("HTTP/1.1 200 OK\r\n");
        header.Append("Content-Type: application/octet-stream\r\n");
        header.Append("Cache-Control: no-store\r\n");
        AppendSecurityHeaders(header);
        header.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);

        var queue = System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(4)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest
        });
        connection.RegisterChannel(
            Commands.ScreenChannel,
            data => queue.Writer.TryWrite(data),
            () => queue.Writer.TryComplete());
        try
        {
            await connection.RequestAsync(
                Commands.ScreenStart,
                new { monitor, maxWidth = width, quality, fps, maxKbps, codec = "h264" },
                TimeSpan.FromSeconds(10));
            await foreach (var data in queue.Reader.ReadAllAsync(cancellationToken))
            {
                if (data.Length < 2)
                {
                    continue;
                }

                var frameHeader = new byte[5];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(frameHeader, (uint)(data.Length - 1));
                frameHeader[4] = data[0];
                await stream.WriteAsync(frameHeader, cancellationToken);
                await stream.WriteAsync(data.AsMemory(1), cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
        }
        catch
        {
            // Browser closed or agent gone.
        }
        finally
        {
            connection.UnregisterChannel(Commands.ScreenChannel);
            try
            {
                await connection.RequestAsync(Commands.ScreenStop, null, TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Already gone.
            }
        }
    }

    /// <summary>Live system audio as an endless WAV stream (PCM 16 kHz mono).</summary>
    private async Task StreamAudioAsync(Stream stream, AgentConnection connection, CancellationToken cancellationToken)
    {
        if (_isTabOpen(connection))
        {
            await RespondJsonAsync(stream, 409, new { error = "close the dashboard tab of this client first" }, cancellationToken);
            return;
        }

        if (CurrentConnection.Value is { } audioConnection) audioConnection.Close = true;
        var header = new StringBuilder();
        header.Append("HTTP/1.1 200 OK\r\n");
        header.Append("Content-Type: audio/wav\r\n");
        header.Append("Cache-Control: no-store\r\n");
        AppendSecurityHeaders(header);
        header.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);

        // Endless WAV header (PCM 16 kHz mono 16-bit).
        const int rate = 16000;
        const int channels = 1;
        const int bits = 16;
        using var wav = new MemoryStream();
        using (var writer = new BinaryWriter(wav, Encoding.ASCII, true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(0xFFFFFFFF);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(rate);
            writer.Write(rate * channels * bits / 8);
            writer.Write((short)(channels * bits / 8));
            writer.Write((short)bits);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(0x7FFFFFFF);
        }

        await stream.WriteAsync(wav.ToArray(), cancellationToken);

        var queue = System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(20)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest
        });
        connection.RegisterChannel(
            Commands.AudioSystemChannel,
            data => queue.Writer.TryWrite(data),
            () => queue.Writer.TryComplete());
        try
        {
            await connection.RequestAsync(
                Commands.AudioStart,
                new { system = true, microphone = false, codec = "pcm" },
                TimeSpan.FromSeconds(10));
            await foreach (var data in queue.Reader.ReadAllAsync(cancellationToken))
            {
                await stream.WriteAsync(data, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
        }
        catch
        {
            // Browser closed or agent gone.
        }
        finally
        {
            connection.UnregisterChannel(Commands.AudioSystemChannel);
            try
            {
                await connection.RequestAsync(Commands.AudioStop, null, TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Already gone.
            }
        }
    }

    private sealed record MetaRequest(string? Tag, string? Note, bool? Favorite, string? Color, int? DiskAlertPercent, string? TicketStatus);

    private static object DescribeMeta(AgentConnection connection)
    {
        var meta = ClientMetaStore.Get(connection.Hello?.Name ?? "");
        return new
        {
            tag = meta.Tag,
            note = meta.Note,
            favorite = meta.Favorite,
            color = meta.Color,
            diskAlertPercent = meta.DiskAlertPercent
        };
    }

    private static Task HandleMetaAsync(Stream stream, AgentConnection connection, WebRequest request, CancellationToken cancellationToken)
    {
        var name = connection.Hello?.Name ?? "";
        var meta = ClientMetaStore.Get(name);
        var body = JsonSerializer.Deserialize<MetaRequest>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
        if (body is not null)
        {
            meta.Tag = body.Tag ?? meta.Tag;
            meta.Note = body.Note ?? meta.Note;
            meta.Favorite = body.Favorite ?? meta.Favorite;
            meta.Color = body.Color ?? meta.Color;
            meta.DiskAlertPercent = body.DiskAlertPercent ?? meta.DiskAlertPercent;
            meta.TicketStatus = body.TicketStatus ?? meta.TicketStatus;
            ClientMetaStore.Set(name, meta);
        }

        return RespondJsonAsync(stream, 200, new { ok = true }, cancellationToken);
    }

    private sealed record BuildRequest(string? Name, string[]? Hosts, string? Psk, int? ReconnectDelayMs);

    /// <summary>Builds a client package from the deployed template and returns it as a ZIP.</summary>
    private async Task BuildClientAsync(Stream stream, WebRequest request, CancellationToken cancellationToken)
    {
        if (_agentPackagePath is null || !Directory.Exists(_agentPackagePath))
        {
            await RespondJsonAsync(stream, 400, new { error = "agent package folder not configured (agentPackagePath in server.json)" }, cancellationToken);
            return;
        }

        BuildRequest? body;
        try
        {
            body = JsonSerializer.Deserialize<BuildRequest>(Encoding.UTF8.GetString(request.Body), ProtocolJson.Options);
        }
        catch
        {
            await RespondJsonAsync(stream, 400, new { error = "invalid JSON" }, cancellationToken);
            return;
        }

        var hosts = body?.Hosts?
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Select(host => host.Trim())
            .ToArray() ?? Array.Empty<string>();
        if (hosts.Length == 0)
        {
            await RespondJsonAsync(stream, 400, new { error = "at least one host is required" }, cancellationToken);
            return;
        }

        var work = Path.Combine(Path.GetTempPath(), "argus-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            foreach (var file in Directory.GetFiles(_agentPackagePath))
            {
                try
                {
                    File.Copy(file, Path.Combine(work, Path.GetFileName(file)), true);
                }
                catch
                {
                    // A file blocked by the antivirus is skipped: the package stays usable.
                }
            }

            var config = new Dictionary<string, object?>
            {
                ["hosts"] = hosts,
                ["reconnectDelayMs"] = Math.Clamp(body?.ReconnectDelayMs ?? 5000, 500, 600_000),
                ["pinnedFingerprint"] = Certificates.Fingerprint(_certificate)
            };
            if (!string.IsNullOrWhiteSpace(body?.Psk))
            {
                config["psk"] = body.Psk.Trim();
            }

            if (!string.IsNullOrWhiteSpace(body?.Name))
            {
                config["name"] = body.Name.Trim();
            }

            File.WriteAllText(
                Path.Combine(work, "client.json"),
                JsonSerializer.Serialize(config, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

            var certificate = _clientAuthority is not null
                ? Certificates.CreateClientCertificateSignedBy(_clientAuthority)
                : Certificates.CreateClientCertificate();
            using (certificate)
            {
                File.WriteAllBytes(Path.Combine(work, "client.pfx"), certificate.Export(X509ContentType.Pfx));
                _registerClientCertificate?.Invoke(Certificates.Fingerprint(certificate));
            }

            using var memory = new MemoryStream();
            using (var archive = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                foreach (var file in Directory.GetFiles(work))
                {
                    try
                    {
                        var entry = archive.CreateEntry(Path.GetFileName(file), System.IO.Compression.CompressionLevel.Optimal);
                        await using var entryStream = entry.Open();
                        await using var source = File.OpenRead(file);
                        await source.CopyToAsync(entryStream, cancellationToken);
                    }
                    catch
                    {
                        // A file blocked by the antivirus is skipped.
                    }
                }
            }

            AuditLog.Write("web.buildClient", string.Join(",", hosts));
            await RespondAsync(stream, 200, "OK", "application/zip", memory.ToArray(), cancellationToken);
        }
        catch (Exception exception)
        {
            await RespondJsonAsync(stream, 500, new { error = exception.Message }, cancellationToken);
        }
        finally
        {
            try
            {
                Directory.Delete(work, true);
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }
    }

    private async Task<(int Sent, int Failed)> SendPushAsync(string title, string body, string url, CancellationToken cancellationToken)
    {
        var subscriptions = PushStore.Load();
        if (subscriptions.Count == 0)
        {
            return (0, 0);
        }

        var payload = JsonSerializer.Serialize(
            new { title, body, url, tag = "argus-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
            ProtocolJson.Options);
        var sent = 0;
        var failed = 0;
        foreach (var subscription in subscriptions)
        {
            try
            {
                var status = await WebPush.SendAsync(PushHttp, _vapid.Value, subscription, payload, WebPush.Subject, cancellationToken);
                if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    PushStore.Remove(subscription.Endpoint);
                    failed++;
                }
                else if ((int)status is >= 200 and < 300)
                {
                    sent++;
                }
                else
                {
                    failed++;
                }
            }
            catch
            {
                failed++;
            }
        }

        return (sent, failed);
    }

    /// <summary>Notifies the installed mobile apps that an agent came online (best effort).</summary>
    public void NotifyAgentConnected(AgentConnection connection)
    {
        var name = connection.Hello?.Name ?? "agent";
        QueuePush("Agent connected", $"{name} ({connection.Hello?.User}) is online.", "/mobile/?client=" + Uri.EscapeDataString(name));
    }

    /// <summary>Notifies the installed mobile apps that an agent went offline (best effort).</summary>
    public void NotifyAgentDisconnected(string name) =>
        QueuePush("Agent disconnected", name + " went offline.", "/mobile/");

    private void QueuePush(string title, string body, string url)
    {
        if (PushStore.Load().Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await SendPushAsync(title, body, url, CancellationToken.None);
            }
            catch
            {
                // Notifications are best effort.
            }
        });
    }

    private static void EnsureWritable(string command)
    {
        if (RoleContext.ReadOnly && RoleContext.IsWriteCommand(command))
        {
            throw new InvalidOperationException("Read-only mode: command blocked.");
        }
    }

    private static Task RespondJsonAsync(Stream stream, int status, object value, CancellationToken cancellationToken) =>
        RespondAsync(stream, status, StatusText(status), "application/json; charset=utf-8",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, ProtocolJson.Options)), cancellationToken);

    private static string StatusText(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        500 => "Internal Server Error",
        _ => "Unknown"
    };

    /// <summary>Whether the current request accepted gzip (set per request in RouteAsync).</summary>
    private static readonly AsyncLocal<bool> AcceptsGzip = new();

    /// <summary>Whether the current request is a HEAD (headers only, no body).</summary>
    private static readonly AsyncLocal<bool> HeadRequest = new();

    private static void AppendSecurityHeaders(StringBuilder header)
    {
        header.Append("X-Content-Type-Options: nosniff\r\n");
        header.Append("X-Frame-Options: DENY\r\n");
        header.Append("Referrer-Policy: no-referrer\r\n");
        header.Append("Permissions-Policy: camera=(), microphone=(), geolocation=()\r\n");
        header.Append("X-XSS-Protection: 0\r\n");
        header.Append("Cross-Origin-Opener-Policy: same-origin\r\n");
        header.Append("Cross-Origin-Resource-Policy: same-origin\r\n");
        header.Append("X-Permitted-Cross-Domain-Policies: none\r\n");
        header.Append("Strict-Transport-Security: max-age=31536000\r\n");
        header.Append("Content-Security-Policy: default-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'\r\n");
    }

    private static bool IsCompressible(string contentType) =>
        contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("javascript", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("svg", StringComparison.OrdinalIgnoreCase);

    private static Task RespondAsync(Stream stream, int status, string statusText, string contentType, byte[] body, CancellationToken cancellationToken) =>
        RespondAsync(stream, status, statusText, contentType, body, "no-store", cancellationToken);

    private static async Task RespondAsync(Stream stream, int status, string statusText, string contentType, byte[] body, string cacheControl, CancellationToken cancellationToken)
    {
        var compressed = false;
        if (AcceptsGzip.Value && body.Length > 1024 && IsCompressible(contentType))
        {
            using var memory = new MemoryStream();
            await using (var gzip = new System.IO.Compression.GZipStream(memory, System.IO.Compression.CompressionLevel.Fastest, true))
            {
                await gzip.WriteAsync(body, cancellationToken);
            }

            body = memory.ToArray();
            compressed = true;
        }

        var header = new StringBuilder();
        header.Append($"HTTP/1.1 {status} {statusText}\r\n");
        header.Append($"Content-Type: {contentType}\r\n");
        header.Append($"Content-Length: {body.Length}\r\n");
        if (compressed)
        {
            header.Append("Content-Encoding: gzip\r\n");
            header.Append("Vary: Accept-Encoding\r\n");
        }

        header.Append($"Cache-Control: {cacheControl}\r\n");
        AppendSecurityHeaders(header);
        header.Append("Connection: keep-alive\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header.ToString()), cancellationToken);
        if (!HeadRequest.Value)
        {
            await stream.WriteAsync(body, cancellationToken);
        }

        await stream.FlushAsync(cancellationToken);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _listener.Stop();
        }
        catch
        {
            // Already stopped.
        }

        _cts.Dispose();
        if (_vapid.IsValueCreated)
        {
            _vapid.Value.Dispose();
        }
    }

    private const string Manifest = """
{
  "name": "Argus",
  "short_name": "Argus",
  "start_url": "/",
  "display": "standalone",
  "background_color": "#14141a",
  "theme_color": "#14141a",
  "icons": [
    { "src": "/icon.svg", "sizes": "any", "type": "image/svg+xml", "purpose": "any" },
    { "src": "/icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
    { "src": "/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any maskable" }
  ]
}
""";

    private const string MobileManifest = """
{
  "name": "Argus Mobile",
  "short_name": "Argus",
  "description": "Remote administration from your phone",
  "start_url": "/mobile/",
  "scope": "/",
  "display": "standalone",
  "orientation": "any",
  "background_color": "#0b1220",
  "theme_color": "#0b1220",
  "shortcuts": [
    { "name": "Agents", "url": "/mobile/?tab=agents", "icons": [{ "src": "/icon-192.png", "sizes": "192x192" }] },
    { "name": "Alerts", "url": "/mobile/?tab=alerts", "icons": [{ "src": "/icon-192.png", "sizes": "192x192" }] },
    { "name": "Settings", "url": "/mobile/?tab=settings", "icons": [{ "src": "/icon-192.png", "sizes": "192x192" }] }
  ],
  "share_target": {
    "action": "/mobile/share",
    "method": "GET",
    "params": { "title": "title", "text": "text", "url": "url" }
  },
  "icons": [
    { "src": "/icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
    { "src": "/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any" },
    { "src": "/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "maskable" },
    { "src": "/icon.svg", "sizes": "any", "type": "image/svg+xml", "purpose": "any" }
  ]
}
""";

    private const string ServiceWorker = """
// Caches only the mobile shell: API calls and screen/audio streams always go to the network.
const CACHE = 'argus-mobile-v4';
const SHELL = ['/mobile/', '/mobile.webmanifest', '/icon.svg', '/icon-192.png', '/icon-512.png'];

self.addEventListener('install', event => {
  event.waitUntil(caches.open(CACHE).then(cache => cache.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', event => {
  event.waitUntil(
    caches.keys()
      .then(keys => Promise.all(keys.filter(key => key !== CACHE).map(key => caches.delete(key))))
      .then(() => self.clients.claim()));
});

self.addEventListener('fetch', event => {
  const request = event.request;
  if (request.method !== 'GET') return;
  const url = new URL(request.url);
  if (url.origin !== location.origin) return;
  const isMobilePage = request.mode === 'navigate' && (url.pathname === '/mobile' || url.pathname === '/mobile/');
  if (isMobilePage) {
    event.respondWith(fetch(request).catch(() => caches.match('/mobile/')));
    return;
  }
  if (SHELL.includes(url.pathname)) {
    event.respondWith(caches.match(request).then(cached => cached || fetch(request)));
  }
});

self.addEventListener('push', event => {
  let data = {};
  try { data = event.data ? event.data.json() : {}; } catch { data = { body: event.data ? event.data.text() : '' }; }
  event.waitUntil(self.registration.showNotification(data.title || 'Argus', {
    body: data.body || '',
    icon: '/icon-192.png',
    badge: '/icon-192.png',
    tag: data.tag,
    data: { url: data.url || '/mobile/' }
  }));
});

self.addEventListener('notificationclick', event => {
  event.notification.close();
  const url = (event.notification.data && event.notification.data.url) || '/mobile/';
  event.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then(list => {
    for (const client of list) {
      if ('focus' in client) { client.navigate(url); return client.focus(); }
    }
    return self.clients.openWindow(url);
  }));
});
""";

    private static readonly ConcurrentDictionary<int, byte[]> IconPngCache = new();

    /// <summary>PNG app icons generated with GDI+ (iOS needs PNG for the home screen).</summary>
    private static byte[] GetIconPng(int size) => IconPngCache.GetOrAdd(size, static value =>
    {
        using var bitmap = new Bitmap(value, value);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.Clear(Color.FromArgb(11, 18, 32));
            var pad = value * 0.16f;
            var height = value * 0.34f;
            var eye = new RectangleF(pad, (value - height) / 2, value - pad * 2, height);
            using var outline = new Pen(Color.FromArgb(34, 211, 238), Math.Max(2, value * 0.035f));
            graphics.DrawEllipse(outline, eye);
            using var iris = new SolidBrush(Color.FromArgb(139, 92, 246));
            graphics.FillEllipse(iris, value * 0.40f, value * 0.40f, value * 0.20f, value * 0.20f);
            using var pupil = new SolidBrush(Color.FromArgb(5, 7, 15));
            graphics.FillEllipse(pupil, value * 0.46f, value * 0.46f, value * 0.08f, value * 0.08f);
        }

        using var memory = new MemoryStream();
        bitmap.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
        return memory.ToArray();
    });

    private const string IconSvg = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><rect width="512" height="512" rx="110" fill="#0b1220"/><path d="M96 256c60-80 130-120 160-120s100 40 160 120c-60 80-130 120-160 120s-100-40-160-120z" fill="none" stroke="#22d3ee" stroke-width="18"/><circle cx="256" cy="256" r="56" fill="#8b5cf6"/><circle cx="256" cy="256" r="22" fill="#05070f"/></svg>
""";

    private const string Page = """
<!DOCTYPE html>
<html lang="fr">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="theme-color" content="#14141a">
<meta name="description" content="Argus web dashboard - administration à distance">
<link rel="manifest" href="/manifest.webmanifest">
<link rel="icon" href="/icon.svg" type="image/svg+xml">
<title>Argus Web</title>
<style>
:root { color-scheme: dark; }
* { box-sizing: border-box; }
body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: #14141a; color: #e8e8ee; }
header { padding: 12px 16px; background: #1c1c24; display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
h1 { font-size: 18px; margin: 0; }
h2 { font-size: 15px; margin: 0 0 8px; }
main { padding: 16px; display: grid; gap: 16px; grid-template-columns: 280px 1fr; align-items: start; }
@media (max-width: 760px) { main { grid-template-columns: 1fr; } }
@media (max-width: 1024px) { main { grid-template-columns: 1fr; } }
@media (pointer: coarse) { button, input, select, textarea { min-height: 42px; font-size: 16px; } li { padding: 12px 8px; } th, td { padding: 8px 6px; } }
.card { background: #1c1c24; border-radius: 10px; padding: 12px; }
input, select, textarea, button { font: inherit; padding: 8px; border-radius: 8px; border: 1px solid #3a3a46; background: #101016; color: inherit; width: 100%; margin-bottom: 8px; }
button { background: #0066a0; border: none; cursor: pointer; }
button.secondary { background: #2a2a34; }
ul { list-style: none; margin: 0; padding: 0; }
li { padding: 8px; border-radius: 8px; cursor: pointer; display: flex; justify-content: space-between; gap: 8px; }
li:hover, li.active { background: #2a2a34; }
pre { white-space: pre-wrap; word-break: break-word; max-height: 320px; overflow: auto; background: #101016; padding: 8px; border-radius: 8px; }
#screen { width: 100%; border-radius: 8px; background: #000; }
table { width: 100%; border-collapse: collapse; font-size: 13px; }
th, td { text-align: left; padding: 4px 6px; border-bottom: 1px solid #2a2a34; }
td:first-child { cursor: pointer; }
td:first-child:hover { color: #7fd4ff; }
h3 { font-size: 14px; margin: 14px 0 6px; }
#builderCard { grid-column: 1 / -1; }
small { color: #9e9eaa; }
.hidden { display: none !important; }
.row { display: flex; gap: 8px; flex-wrap: wrap; }
.row > * { flex: 1; }
</style>
</head>
<body>
<header>
  <h1>Argus Web</h1>
  <a class="secondary" style="width:auto;margin:0;padding:8px 12px;border-radius:8px;background:#2a2a34;color:inherit;text-decoration:none" href="/mobile/">Mobile</a>
  <span id="whoami"><small></small></span>
  <button class="secondary" style="width:auto;margin:0" onclick="logout()">Logout</button>
</header>
<main>
  <section class="card" id="loginCard">
    <h2>Connexion</h2>
    <input id="password" type="password" placeholder="Mot de passe du site" onkeydown="if(event.key==='Enter')login()">
    <input id="totpCode" class="hidden" inputmode="numeric" autocomplete="one-time-code" maxlength="6" placeholder="Code d'authentification (2FA)" onkeydown="if(event.key==='Enter')login()">
    <button onclick="login()">Se connecter</button>
    <button class="secondary" id="passkeyLogin" onclick="loginPasskey()">Se connecter avec une clé d'accès</button>
    <p id="loginError" style="color:#ff8080"></p>
  </section>

  <section class="card hidden" id="clientsCard">
    <h2>Clients</h2>
    <ul id="clients"></ul>
    <button class="secondary" onclick="loadClients()">Rafraîchir</button>
  </section>

  <section class="card hidden" id="clientCard">
    <h2 id="clientTitle">Client</h2>
    <h3>Fiche client</h3>
    <div class="row">
      <input id="metaTag" placeholder="tag">
      <input id="metaNote" placeholder="note">
      <label style="display:flex;align-items:center;gap:6px;width:auto"><input type="checkbox" id="metaFavorite" style="width:auto"> favori</label>
      <button class="secondary" onclick="saveMeta()">Enregistrer</button>
    </div>
    <input id="command" placeholder="commande (ex. proc.list, fs.list, sys.info)">
    <textarea id="payload" rows="3" placeholder='payload JSON optionnel, ex. {"path":"C:\\"}'></textarea>
    <div class="row">
      <button onclick="runCommand()">Exécuter</button>
      <button class="secondary" onclick="refreshScreen()">Capture écran</button>
      <button class="secondary" onclick="liveScreen()">Écran en direct</button>
    </div>
    <pre id="result"></pre>
    <img id="screen" class="hidden" tabindex="0" alt="écran distant" onclick="screenClick(event)" oncontextmenu="screenRightClick(event); return false;">
    <h3>Audio</h3>
    <div class="row">
      <audio id="audioPlayer" controls style="width:100%"></audio>
    </div>
    <div class="row">
      <button class="secondary" onclick="liveAudio()">Écouter le son système</button>
    </div>

    <h3>Fichiers</h3>
    <div class="row">
      <input id="downloadPath" placeholder="chemin distant à télécharger">
      <button class="secondary" onclick="downloadFile()">Télécharger</button>
    </div>
    <div class="row">
      <input id="uploadFile" type="file">
      <input id="uploadPath" placeholder="chemin distant d'envoi">
      <button class="secondary" onclick="uploadFile()">Envoyer</button>
    </div>
    <h3>Explorateur</h3>
    <div class="row">
      <input id="browsePath" value="C:\">
      <button class="secondary" onclick="browseFiles()">Ouvrir</button>
    </div>
    <table id="fileTable">
      <thead><tr><th>Nom</th><th>Taille</th><th>Modifié</th></tr></thead>
      <tbody id="fileRows"></tbody>
    </table>

    <h3>Shell</h3>
    <pre id="shellOutput"></pre>
    <div class="row">
      <input id="shellLine" placeholder="commande (Entrée pour envoyer)" onkeydown="if(event.key==='Enter')sendShell()">
      <button onclick="sendShell()">Envoyer</button>
      <button class="secondary" onclick="stopShell()">Stop</button>
    </div>
  </section>

  <section class="card hidden" id="passkeysCard">
    <h2>Clés d'accès</h2>
    <p><small>Connexion sans mot de passe (WebAuthn). Nécessite HTTPS avec un nom de domaine.</small></p>
    <ul id="passkeyList"></ul>
    <button class="secondary" onclick="addPasskey()">Ajouter une clé</button>
  </section>

  <section class="card hidden" id="builderCard">
    <h2>Builder client</h2>
    <input id="buildName" placeholder="nom du client (tag)">
    <input id="buildHosts" placeholder="hôtes séparés par des virgules (ex. serveur.example:4444)">
    <input id="buildPsk" placeholder="PSK (vide = pas de PSK)">
    <button onclick="buildClient()">Générer et télécharger</button>
    <pre id="buildResult"></pre>
  </section>
</main>
<script>
let token = localStorage.getItem('argusToken') || '';
let selected = '';
let liveTimer = null;

async function api(path, options = {}) {
  options.headers = Object.assign({ 'Content-Type': 'application/json', 'Authorization': 'Bearer ' + token }, options.headers || {});
  const response = await fetch(path, options);
  if (response.status === 401) { showLogin(); throw new Error('non authentifié'); }
  return response;
}

function showLogin() {
  document.getElementById('loginCard').classList.remove('hidden');
  document.getElementById('clientsCard').classList.add('hidden');
  document.getElementById('clientCard').classList.add('hidden');
}

async function login() {
  const password = document.getElementById('password').value;
  const code = document.getElementById('totpCode').value.trim();
  const response = await fetch('/api/login', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ password, code }) });
  if (!response.ok) {
    let data = {};
    try { data = await response.json(); } catch { }
    if (data.totpRequired) {
      document.getElementById('totpCode').classList.remove('hidden');
      document.getElementById('totpCode').focus();
      document.getElementById('loginError').textContent = data.error === 'invalid code' ? 'Code 2FA invalide' : 'Code 2FA requis';
    } else {
      document.getElementById('loginError').textContent = 'Mot de passe invalide';
    }
    return;
  }
  document.getElementById('totpCode').classList.add('hidden');
  document.getElementById('totpCode').value = '';
  token = (await response.json()).token;
  localStorage.setItem('argusToken', token);
  document.getElementById('loginError').textContent = '';
  await loadClients();
}

async function loadClients() {
  try {
    const response = await api('/api/clients');
    const clients = await response.json();
    const list = document.getElementById('clients');
    list.innerHTML = '';
    clients.forEach(client => {
      const item = document.createElement('li');
      const name = document.createElement('span');
      name.textContent = client.name;
      const badge = document.createElement('small');
      badge.textContent = client.elevated ? 'admin' : '';
      item.append(name, badge);
      item.onclick = () => selectClient(client.name, item);
      list.appendChild(item);
    });
    document.getElementById('loginCard').classList.add('hidden');
    document.getElementById('clientsCard').classList.remove('hidden');
    document.getElementById('passkeysCard').classList.remove('hidden');
    document.getElementById('builderCard').classList.remove('hidden');
    loadPasskeys();
  } catch { showLogin(); }
}

function selectClient(name, item) {
  selected = name;
  document.querySelectorAll('#clients li').forEach(li => li.classList.remove('active'));
  item.classList.add('active');
  document.getElementById('clientTitle').textContent = name;
  document.getElementById('clientCard').classList.remove('hidden');
  loadMeta();
}

async function loadMeta() {
  if (!selected) { return; }
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/meta');
  if (!response.ok) { return; }
  const meta = await response.json();
  document.getElementById('metaTag').value = meta.tag || '';
  document.getElementById('metaNote').value = meta.note || '';
  document.getElementById('metaFavorite').checked = !!meta.favorite;
}

async function saveMeta() {
  if (!selected) { return; }
  await api('/api/client/' + encodeURIComponent(selected) + '/meta', {
    method: 'POST',
    body: JSON.stringify({
      tag: document.getElementById('metaTag').value,
      note: document.getElementById('metaNote').value,
      favorite: document.getElementById('metaFavorite').checked
    })
  });
}

async function runCommand() {
  if (!selected) { alert('Choisis un client'); return; }
  const command = document.getElementById('command').value.trim();
  let payload = null;
  const payloadText = document.getElementById('payload').value.trim();
  if (payloadText) { try { payload = JSON.parse(payloadText); } catch { alert('JSON invalide'); return; } }
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/command', { method: 'POST', body: JSON.stringify({ command, payload }) });
  document.getElementById('result').textContent = await response.text();
}

async function refreshScreen() {
  if (!selected) { alert('Choisis un client'); return; }
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/screen');
  if (!response.ok) { alert(await response.text()); return; }
  const image = document.getElementById('screen');
  image.src = URL.createObjectURL(await response.blob());
  image.classList.remove('hidden');
}

function liveScreen() {
  if (!selected) { alert('Choisis un client'); return; }
  const image = document.getElementById('screen');
  image.src = '/api/client/' + encodeURIComponent(selected) + '/stream?token=' + encodeURIComponent(token);
  image.classList.remove('hidden');
}

function liveAudio() {
  if (!selected) { alert('Choisis un client'); return; }
  const player = document.getElementById('audioPlayer');
  player.src = '/api/client/' + encodeURIComponent(selected) + '/audio?token=' + encodeURIComponent(token);
  player.play().catch(() => {});
}

async function sendInput(payload) {
  if (!selected) { return; }
  await api('/api/client/' + encodeURIComponent(selected) + '/command', { method: 'POST', body: JSON.stringify({ command: 'input.mouse', payload }) });
}

async function screenClick(event) {
  const rect = event.target.getBoundingClientRect();
  const x = (event.clientX - rect.left) / rect.width;
  const y = (event.clientY - rect.top) / rect.height;
  await sendInput({ action: 'move', x, y, button: '', delta: 0 });
  await sendInput({ action: 'down', x, y, button: 'left', delta: 0 });
  await sendInput({ action: 'up', x, y, button: 'left', delta: 0 });
}

async function screenRightClick(event) {
  const rect = event.target.getBoundingClientRect();
  const x = (event.clientX - rect.left) / rect.width;
  const y = (event.clientY - rect.top) / rect.height;
  await sendInput({ action: 'move', x, y, button: '', delta: 0 });
  await sendInput({ action: 'down', x, y, button: 'right', delta: 0 });
  await sendInput({ action: 'up', x, y, button: 'right', delta: 0 });
}

const keyMap = {
  Enter: 13, Escape: 27, Tab: 9, Backspace: 8, ' ': 32,
  ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40,
  Delete: 46, Home: 36, End: 35, PageUp: 33, PageDown: 34, Insert: 45,
  Control: 17, Shift: 16, Alt: 18
};

function toVk(event) {
  if (keyMap[event.key]) { return keyMap[event.key]; }
  if (event.key.length === 1) {
    const code = event.key.toUpperCase().charCodeAt(0);
    if ((code >= 48 && code <= 57) || (code >= 65 && code <= 90)) { return code; }
  }
  if (/^F\d{1,2}$/.test(event.key)) { return 112 + parseInt(event.key.slice(1)) - 1; }
  return 0;
}

async function sendKey(event, down) {
  const vk = toVk(event);
  if (!vk || !selected) { return; }
  event.preventDefault();
  await api('/api/client/' + encodeURIComponent(selected) + '/command', { method: 'POST', body: JSON.stringify({ command: 'input.key', payload: { vk, down } }) });
}

document.getElementById('screen').addEventListener('keydown', event => sendKey(event, true));
document.getElementById('screen').addEventListener('keyup', event => sendKey(event, false));

function startLive() {
  if (liveTimer) { clearInterval(liveTimer); liveTimer = null; return; }
  refreshScreen();
  liveTimer = setInterval(refreshScreen, 2000);
}

function logout() { token = ''; localStorage.removeItem('argusToken'); showLogin(); }

if ('serviceWorker' in navigator) {
  navigator.serviceWorker.register('/sw.js').catch(() => {});
}

async function downloadFile() {
  const path = document.getElementById('downloadPath').value.trim();
  if (!selected || !path) { alert('Choisis un client et un chemin'); return; }
  const response = await fetch('/api/client/' + encodeURIComponent(selected) + '/download?path=' + encodeURIComponent(path), { headers: { 'Authorization': 'Bearer ' + token } });
  if (!response.ok) { alert(await response.text()); return; }
  const blob = await response.blob();
  const link = document.createElement('a');
  link.href = URL.createObjectURL(blob);
  link.download = path.split('\\').pop();
  link.click();
}

async function uploadFile() {
  const file = document.getElementById('uploadFile').files[0];
  const path = document.getElementById('uploadPath').value.trim();
  if (!selected || !file || !path) { alert('Client, fichier et chemin requis'); return; }
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/upload?path=' + encodeURIComponent(path), { method: 'POST', body: await file.arrayBuffer() });
  document.getElementById('result').textContent = await response.text();
}

let shellId = null;
let shellCursor = 0;
let shellTimer = null;

async function browseFiles() {
  if (!selected) { alert('Choisis un client'); return; }
  const input = document.getElementById('browsePath');
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/command', { method: 'POST', body: JSON.stringify({ command: 'fs.list', payload: { path: input.value } }) });
  const list = await response.json();
  const body = document.getElementById('fileRows');
  body.innerHTML = '';
  if (!list || !list.entries) {
    const row = document.createElement('tr');
    const cell = document.createElement('td');
    cell.colSpan = 3;
    cell.textContent = (list && (list.error || list.message)) || 'erreur de listing';
    row.appendChild(cell);
    body.appendChild(row);
    return;
  }

  list.entries.forEach(entry => {
    const row = document.createElement('tr');
    const nameCell = document.createElement('td');
    nameCell.textContent = (entry.isDirectory ? '📁 ' : '📄 ') + entry.name;
    nameCell.onclick = () => {
      const base = input.value.endsWith('\\') ? input.value : input.value + '\\';
      const full = base + entry.name;
      if (entry.isDirectory) { input.value = full; browseFiles(); }
      else { document.getElementById('downloadPath').value = full; downloadFile(); }
    };
    const sizeCell = document.createElement('td');
    sizeCell.textContent = entry.isDirectory ? '' : (entry.size >= 1048576 ? (entry.size / 1048576).toFixed(1) + ' Mo' : Math.max(0, Math.round(entry.size / 1024)) + ' Ko');
    const dateCell = document.createElement('td');
    dateCell.textContent = entry.modified ? new Date(entry.modified).toLocaleString() : '';
    row.append(nameCell, sizeCell, dateCell);
    body.appendChild(row);
  });
}

async function startShell() {
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/shell/start', { method: 'POST', body: JSON.stringify({ shellType: 'cmd' }) });
  if (!response.ok) { alert(await response.text()); return; }
  shellId = (await response.json()).shellId;
  shellCursor = 0;
  document.getElementById('shellOutput').textContent = '';
  if (!shellTimer) { shellTimer = setInterval(pollShell, 1000); }
}

async function pollShell() {
  if (!selected) { return; }
  const response = await api('/api/client/' + encodeURIComponent(selected) + '/shell/output?after=' + shellCursor);
  if (!response.ok) { return; }
  const data = await response.json();
  shellCursor = data.cursor;
  if (data.lines.length) {
    const output = document.getElementById('shellOutput');
    output.textContent += data.lines.join('');
    output.scrollTop = output.scrollHeight;
  }
}

async function sendShell() {
  if (!selected) { alert('Choisis un client'); return; }
  if (!shellId) { await startShell(); }
  const input = document.getElementById('shellLine');
  const line = input.value;
  input.value = '';
  await api('/api/client/' + encodeURIComponent(selected) + '/shell/write', { method: 'POST', body: JSON.stringify({ shellId, line }) });
}

async function buildClient() {
  const hosts = document.getElementById('buildHosts').value.split(',').map(h => h.trim()).filter(h => h);
  const response = await api('/api/build-client', {
    method: 'POST',
    body: JSON.stringify({
      hosts,
      name: document.getElementById('buildName').value.trim(),
      psk: document.getElementById('buildPsk').value.trim()
    })
  });
  if (!response.ok) {
    document.getElementById('buildResult').textContent = await response.text();
    return;
  }

  const link = document.createElement('a');
  link.href = URL.createObjectURL(await response.blob());
  link.download = 'Argus.Client.zip';
  link.click();
  document.getElementById('buildResult').textContent = 'Paquet généré et téléchargé.';
}

async function stopShell() {
  if (!shellId) { return; }
  await api('/api/client/' + encodeURIComponent(selected) + '/shell/stop', { method: 'POST', body: JSON.stringify({ shellId }) });
  shellId = null;
}
function b64urlToBuffer(value) {
  const padding = '='.repeat((4 - value.length % 4) % 4);
  const normalized = (value + padding).replace(/-/g, '+').replace(/_/g, '/');
  const raw = atob(normalized);
  const bytes = new Uint8Array(raw.length);
  for (let index = 0; index < raw.length; index++) bytes[index] = raw.charCodeAt(index);
  return bytes.buffer;
}

function bufferToB64url(buffer) {
  const bytes = new Uint8Array(buffer);
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

async function loginPasskey() {
  if (!window.PublicKeyCredential) { document.getElementById('loginError').textContent = "Clés d'accès non prises en charge"; return; }
  try {
    const optionsResponse = await fetch('/api/passkey/login/options', { method: 'POST' });
    if (!optionsResponse.ok) { document.getElementById('loginError').textContent = 'Aucune clé enregistrée'; return; }
    const options = await optionsResponse.json();
    const credential = await navigator.credentials.get({ publicKey: {
      challenge: b64urlToBuffer(options.challenge),
      rpId: options.rpId,
      allowCredentials: (options.allowCredentials || []).map(item => ({ type: item.type, id: b64urlToBuffer(item.id) })),
      userVerification: 'required',
      timeout: 60000
    } });
    const verify = await fetch('/api/passkey/login/verify', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        id: bufferToB64url(credential.rawId),
        clientDataJSON: bufferToB64url(credential.response.clientDataJSON),
        authenticatorData: bufferToB64url(credential.response.authenticatorData),
        signature: bufferToB64url(credential.response.signature)
      })
    });
    if (!verify.ok) { document.getElementById('loginError').textContent = 'Clé refusée'; return; }
    token = (await verify.json()).token;
    localStorage.setItem('argusToken', token);
    loadClients();
  } catch (error) {
    if (error.name !== 'NotAllowedError') document.getElementById('loginError').textContent = 'Clé : ' + error.message;
  }
}

async function addPasskey() {
  if (!window.PublicKeyCredential) { alert("Clés d'accès non prises en charge"); return; }
  try {
    const optionsResponse = await api('/api/passkey/register/options', { method: 'POST' });
    if (!optionsResponse.ok) { alert('Erreur ' + optionsResponse.status); return; }
    const options = await optionsResponse.json();
    const credential = await navigator.credentials.create({ publicKey: {
      challenge: b64urlToBuffer(options.challenge),
      rp: options.rp,
      user: { id: b64urlToBuffer(options.user.id), name: options.user.name, displayName: options.user.displayName },
      pubKeyCredParams: options.pubKeyCredParams,
      timeout: options.timeout,
      attestation: options.attestation,
      authenticatorSelection: options.authenticatorSelection,
      excludeCredentials: (options.excludeCredentials || []).map(item => ({ type: item.type, id: b64urlToBuffer(item.id) }))
    } });
    const name = prompt('Nom de la clé', 'Clé') || 'Clé';
    const verify = await api('/api/passkey/register/verify', {
      method: 'POST',
      body: JSON.stringify({
        name,
        clientDataJSON: bufferToB64url(credential.response.clientDataJSON),
        attestationObject: bufferToB64url(credential.response.attestationObject)
      })
    });
    if (!verify.ok) { alert('Enregistrement refusé'); return; }
    loadPasskeys();
  } catch (error) {
    if (error.name !== 'NotAllowedError') alert('Clé : ' + error.message);
  }
}

async function loadPasskeys() {
  const list = document.getElementById('passkeyList');
  if (!list) return;
  try {
    const response = await api('/api/passkeys');
    if (!response.ok) return;
    const passkeys = await response.json();
    list.innerHTML = '';
    if (!passkeys.length) { list.innerHTML = '<li>Aucune clé enregistrée.</li>'; return; }
    for (const passkey of passkeys) {
      const item = document.createElement('li');
      item.textContent = passkey.name + ' - ' + new Date(passkey.created).toLocaleString() + ' ';
      const remove = document.createElement('button');
      remove.className = 'secondary';
      remove.textContent = 'Supprimer';
      remove.onclick = async () => {
        if (!confirm('Supprimer cette clé ?')) return;
        await api('/api/passkey/delete', { method: 'POST', body: JSON.stringify({ id: passkey.id }) });
        loadPasskeys();
      };
      item.appendChild(remove);
      list.appendChild(item);
    }
  } catch { }
}

if (token) { loadClients(); } else { showLogin(); }
</script>
</body>
</html>
""";

    private static readonly Lazy<string> MobilePageLazy = new(() => LoadEmbeddedText("mobile.html"));
    private static string MobilePage => MobilePageLazy.Value;

    private static string LoadEmbeddedText(string name)
    {
        using var stream = typeof(WebDashboard).Assembly.GetManifestResourceStream($"RemoteAdmin.Server.Resources.{name}")
            ?? throw new InvalidOperationException($"Embedded resource {name} not found");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
