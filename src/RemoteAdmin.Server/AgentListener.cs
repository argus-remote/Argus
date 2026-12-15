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
    private const int MaxAttemptsPerMinute = 20;
    private TcpListener? _listener;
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

    public event Action<AgentConnection>? AgentConnected;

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
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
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

        AgentConnection? connection = null;
        var handedOff = false;
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var wsContext = await context.AcceptWebSocketAsync(null);
            var stream = new WebSocketStream(wsContext.WebSocket);
            connection = new AgentConnection(stream, "websocket:" + context.Request.RemoteEndPoint, _authenticate);
            await connection.HandshakeAsync(handshakeTimeout.Token);
            AgentConnected?.Invoke(connection);
            handedOff = true;
        }
        catch
        {
            // Rejected client or failed handshake; cleaned up below.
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
                tcp.Dispose();
                continue;
            }

            _ = HandleClientAsync(tcp, cancellationToken);
        }
    }

    /// <summary>Simple per-address throttle so a flood cannot keep the handshake path busy.</summary>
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
        var entry = _attempts.AddOrUpdate(
            address,
            _ => (1, now),
            (_, existing) => now - existing.WindowStart > 60_000 ? (1, now) : (existing.Count + 1, existing.WindowStart));

        if (_attempts.Count > 10_000)
        {
            _attempts.Clear();
        }

        return entry.Count > MaxAttemptsPerMinute;
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        AgentConnection? connection = null;
        var handedOff = false;
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(15));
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
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, handshakeTimeout.Token);

            connection = new AgentConnection(tcp, ssl, _authenticate);
            await connection.HandshakeAsync(handshakeTimeout.Token);
            AgentConnected?.Invoke(connection);
            handedOff = true;
        }
        catch
        {
            // Rejected client or failed handshake; the connection is cleaned up below.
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
