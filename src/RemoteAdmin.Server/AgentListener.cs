using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>Accepts TLS connections from client agents and hands them to the dashboard.</summary>
public sealed class AgentListener : IAsyncDisposable
{
    private readonly X509Certificate2 _certificate;
    private readonly Func<ClientHello, bool> _authenticate;
    private readonly Func<X509Certificate2, bool>? _authenticateClient;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<IPAddress, (int Count, long WindowStart)> _attempts = new();
    private readonly ConcurrentDictionary<IPAddress, int> _active = new();
    private readonly ConcurrentDictionary<IPAddress, long> _banned = new();
    private TcpListener? _listener;

    /// <summary>Connection attempts per address per minute before it is banned.</summary>
    public int MaxAttemptsPerMinute { get; set; } = 20;

    /// <summary>Simultaneous connections accepted from one address.</summary>
    public int MaxConcurrentPerAddress { get; set; } = 20;

    /// <summary>How long a flooded address stays banned, in milliseconds.</summary>
    public long BanMilliseconds { get; set; } = 15 * 60_000;

    /// <summary>Time allowed for the TLS + hello handshake.</summary>
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(15);
    private HttpListener? _httpListener;
    private Task? _acceptLoop;
    private Task? _webSocketLoop;

    public AgentListener(
        X509Certificate2 certificate,
        Func<ClientHello, bool> authenticate,
        Func<X509Certificate2, bool>? authenticateClient = null)
    {
        _certificate = certificate;
        _authenticate = authenticate;
        _authenticateClient = authenticateClient;
    }

    /// <summary>Restrict the TLS version to 1.3.</summary>
    public bool Tls13Only { get; set; }

    /// <summary>Optional CIDR allow-list for incoming connections; empty accepts every address.</summary>
    public IReadOnlyList<string> AllowedNetworks { get; set; } = Array.Empty<string>();

    /// <summary>Maximum number of simultaneously connected agents (0 = unlimited).</summary>
    public int MaxConnections { get; set; }

    private int _activeConnections;

    public event Action<AgentConnection>? AgentConnected;

    /// <summary>Raised when a connection fails during the TLS or hello handshake.</summary>
    public event Action<string>? HandshakeFailed;

    public void Start(int port)
    {
        // Listen on IPv6 in dual-stack mode so IPv4 clients keep working too.
        try
        {
            var listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
            listener.Start();
            _listener = listener;
        }
        catch (SocketException)
        {
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
        }

        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>
    /// Also accepts agents over WebSocket on an HTTP port, so an HTTP tunnel
    /// (ngrok, Cloudflare…) can carry the protocol. No TLS here: the tunnel does it.
    /// </summary>
    public void StartWebSocket(int port)
    {
        var listener = new HttpListener();
        // A wildcard prefix accepts requests whose Host header is the tunnel domain
        // (ngrok, Cloudflare…). It needs a URL ACL, so fall back to localhost.
        try
        {
            listener.Prefixes.Add($"http://+:{port}/");
            listener.Start();
        }
        catch (HttpListenerException)
        {
            listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
        }

        _httpListener = listener;
        _webSocketLoop = Task.Run(() => WebSocketLoopAsync(_cts.Token));
    }

    private async Task WebSocketLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _httpListener!.GetContextAsync();
            }
            catch (Exception exception) when (exception is not (ObjectDisposedException or HttpListenerException))
            {
                // Transient failure: report it and keep draining the queue instead of dying.
                HandshakeFailed?.Invoke("WebSocket listener error: " + exception.Message);
                try
                {
                    await Task.Delay(250, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }
            catch
            {
                break;
            }

            _ = HandleWebSocketAsync(context, cancellationToken);
        }
    }

    private async Task HandleWebSocketAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        if (!context.Request.IsWebSocketRequest)
        {
            context.Response.StatusCode = 400;
            context.Response.Close();
            return;
        }

        if (IsRateLimited(context.Request.RemoteEndPoint.Address))
        {
            context.Response.StatusCode = 429;
            context.Response.Close();
            return;
        }

        if (!NetworkAllowList.IsAllowed(context.Request.RemoteEndPoint.Address, AllowedNetworks))
        {
            context.Response.StatusCode = 403;
            context.Response.Close();
            return;
        }

        AgentConnection? connection = null;
        var handedOff = false;
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(HandshakeTimeout);
        try
        {
            var wsContext = await context.AcceptWebSocketAsync(null);
            var stream = new WebSocketStream(wsContext.WebSocket);
            connection = new AgentConnection(stream, "websocket:" + context.Request.RemoteEndPoint, _authenticate);
            await connection.HandshakeAsync(handshakeTimeout.Token);
            AgentConnected?.Invoke(connection);
            handedOff = true;
        }
        catch (Exception exception)
        {
            HandshakeFailed?.Invoke($"WebSocket handshake failed from {context.Request.RemoteEndPoint}: {exception.Message}");
        }
        finally
        {
            if (!handedOff)
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
                else
                {
                    try
                    {
                        context.Response.Abort();
                    }
                    catch
                    {
                        // Already closed.
                    }
                }
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener!.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }

            if (IsRateLimited((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address))
            {
                HandshakeFailed?.Invoke($"Connection refused (rate limited) from {tcp.Client.RemoteEndPoint}");
                tcp.Dispose();
                continue;
            }

            if (IsTooManyConnections((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address))
            {
                HandshakeFailed?.Invoke($"Connection refused (too many connections) from {tcp.Client.RemoteEndPoint}");
                tcp.Dispose();
                continue;
            }

            if (!NetworkAllowList.IsAllowed((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address, AllowedNetworks))
            {
                HandshakeFailed?.Invoke($"Connection refused (not in the allowed networks) from {tcp.Client.RemoteEndPoint}");
                tcp.Dispose();
                continue;
            }

            if (MaxConnections > 0 && Volatile.Read(ref _activeConnections) >= MaxConnections)
            {
                tcp.Dispose();
                continue;
            }

            Interlocked.Increment(ref _activeConnections);
            _ = HandleClientAsync(tcp, cancellationToken)
                .ContinueWith(_ => Interlocked.Decrement(ref _activeConnections), TaskScheduler.Default);
        }
    }

    /// <summary>Simple per-address throttle: bans an address for 15 minutes after a flood.</summary>
    private bool IsRateLimited(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var now = Environment.TickCount64;
        if (_banned.TryGetValue(address, out var bannedUntil))
        {
            if (bannedUntil > now)
            {
                return true;
            }

            _banned.TryRemove(address, out _);
        }

        var entry = _attempts.AddOrUpdate(
            address,
            _ => (1, now),
            (_, existing) => now - existing.WindowStart > 60_000 ? (1, now) : (existing.Count + 1, existing.WindowStart));

        if (_attempts.Count > 10_000)
        {
            _attempts.Clear();
        }

        if (entry.Count > MaxAttemptsPerMinute)
        {
            _banned[address] = now + BanMilliseconds;
            return true;
        }

        return false;
    }

    private bool IsTooManyConnections(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return _active.AddOrUpdate(address, 1, (_, count) => count + 1) > MaxConcurrentPerAddress;
    }

    private void ReleaseConnection(IPAddress? address)
    {
        if (address is null)
        {
            return;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        _active.AddOrUpdate(address, 0, (_, count) => Math.Max(0, count - 1));
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        AgentConnection? connection = null;
        var handedOff = false;
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(HandshakeTimeout);
        try
        {
            tcp.NoDelay = true;
            var ssl = new SslStream(tcp.GetStream(), false);
            var authenticateClient = _authenticateClient;
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                ClientCertificateRequired = authenticateClient is not null,
                RemoteCertificateValidationCallback = authenticateClient is null
                    ? null
                    : (_, certificate, _, _) => ValidateClientCertificate(certificate, authenticateClient),
                EnabledSslProtocols = Tls13Only ? SslProtocols.Tls13 : SslProtocols.Tls12 | SslProtocols.Tls13
            }, handshakeTimeout.Token);

            connection = new AgentConnection(tcp, ssl, _authenticate);
            await connection.HandshakeAsync(handshakeTimeout.Token);
            AgentConnected?.Invoke(connection);
            handedOff = true;
        }
        catch (Exception exception)
        {
            HandshakeFailed?.Invoke($"Agent handshake failed from {(tcp.Client.RemoteEndPoint as IPEndPoint)?.Address}: {exception.Message}");
        }
        finally
        {
            ReleaseConnection((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address);
            if (!handedOff)
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
                else
                {
                    tcp.Dispose();
                }
            }
        }
    }

    private static bool ValidateClientCertificate(X509Certificate? certificate, Func<X509Certificate2, bool> authenticate)
    {
        if (certificate is null)
        {
            return false;
        }

        if (certificate is X509Certificate2 typed)
        {
            return authenticate(typed);
        }

        using var copy = new X509Certificate2(certificate);
        return authenticate(copy);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener?.Stop();
        try
        {
            _httpListener?.Stop();
        }
        catch
        {
            // Already stopped.
        }

        foreach (var loop in new[] { _acceptLoop, _webSocketLoop })
        {
            if (loop is null)
            {
                continue;
            }

            try
            {
                await loop;
            }
            catch
            {
                // Loop already stopped.
            }
        }

        _cts.Dispose();
    }
}
