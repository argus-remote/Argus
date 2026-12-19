using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>Accepts TLS connections from agents and hands them to the machine registry.</summary>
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
    private Task? _acceptLoop;

    /// <summary>Connection attempts per address per minute before it is banned.</summary>
    public int MaxAttemptsPerMinute { get; set; } = 20;

    /// <summary>Simultaneous connections accepted from one address.</summary>
    public int MaxConcurrentPerAddress { get; set; } = 20;

    /// <summary>How long a flooded address stays banned, in milliseconds.</summary>
    public long BanMilliseconds { get; set; } = 15 * 60_000;

    /// <summary>Time allowed for the TLS + hello handshake.</summary>
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(15);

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

    /// <summary>
    /// When set, TLS clients that negotiate HTTP (browsers) are proxied to this
    /// local HTTP endpoint (the dashboard), while Argus agents keep using the
    /// agent protocol - one public port for everything.
    /// </summary>
    public int? HttpProxyPort { get; set; }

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
    /// WebSocket entry point used by the web host (/agent-ws): the HTTP tunnel
    /// (ngrok, Cloudflare…) carries the protocol and the PSK/mTLS still gate access.
    /// </summary>
    public async Task<AgentConnection> AcceptWebSocketAsync(WebSocket socket, string remoteAddress, CancellationToken cancellationToken)
    {
        if (IsRateLimited(IPAddress.TryParse(remoteAddress.Split(':')[0], out var address) ? address : null))
        {
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "rate limited", cancellationToken);
            throw new InvalidOperationException("Rate limited.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HandshakeTimeout);
        var connection = new AgentConnection(new WebSocketStream(socket), "websocket:" + remoteAddress, _authenticate);
        try
        {
            await connection.HandshakeAsync(timeout.Token);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        AgentConnected?.Invoke(connection);
        return connection;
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
                HandshakeFailed?.Invoke($"Connection refused (rate limited): {DescribeRemote(tcp)}");
                tcp.Dispose();
                continue;
            }

            if (IsTooManyConnections((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address))
            {
                HandshakeFailed?.Invoke($"Connection refused (too many connections): {DescribeRemote(tcp)}");
                tcp.Dispose();
                continue;
            }

            if (!NetworkAllowList.IsAllowed((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address, AllowedNetworks))
            {
                HandshakeFailed?.Invoke($"Connection refused (not in the allowed networks): {DescribeRemote(tcp)}");
                tcp.Dispose();
                continue;
            }

            _ = HandleClientAsync(tcp, cancellationToken);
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
            var unifiedPort = HttpProxyPort is not null;
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                ClientCertificateRequired = authenticateClient is not null,
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    // On the unified port, browsers present no client certificate. Agents are
                    // validated after ALPN routing instead, so the web dashboard stays reachable.
                    if (unifiedPort)
                    {
                        return true;
                    }

                    if (certificate is null)
                    {
                        return authenticateClient is null;
                    }

                    return authenticateClient is null || ValidateClientCertificate(certificate, authenticateClient);
                },
                EnabledSslProtocols = Tls13Only ? SslProtocols.Tls13 : SslProtocols.Tls12 | SslProtocols.Tls13,
                ApplicationProtocols = HttpProxyPort is null
                    ? null
                    : new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 }
            }, handshakeTimeout.Token);

            // A browser negotiated HTTP: relay the decrypted stream to the web dashboard.
            if (HttpProxyPort is int webPort)
            {
                // Recognize HTTP even without ALPN (curl, HTTP/1.0 clients): peek at the first bytes.
                var prefix = await PeekAsync(ssl, 5, handshakeTimeout.Token);
                if (ssl.NegotiatedApplicationProtocol == SslApplicationProtocol.Http11 || LooksLikeHttp(prefix))
                {
                    await ProxyToWebAsync(tcp, new PrefixedStream(prefix, ssl), webPort, handshakeTimeout.Token);
                    handedOff = true;
                    return;
                }

                if (authenticateClient is not null && !ValidateClientCertificate(ssl.RemoteCertificate, authenticateClient))
                {
                    throw new UnauthorizedAccessException("Client certificate rejected");
                }

                connection = new AgentConnection(new PrefixedStream(prefix, ssl), DescribeRemote(tcp), _authenticate);
            }
            else
            {
                if (authenticateClient is not null && !ValidateClientCertificate(ssl.RemoteCertificate, authenticateClient))
                {
                    throw new UnauthorizedAccessException("Client certificate rejected");
                }

                connection = new AgentConnection(tcp, ssl, _authenticate);
            }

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

    /// <summary>Reads up to <paramref name="count"/> bytes without losing them (replayed by PrefixedStream).</summary>
    private static async Task<byte[]> PeekAsync(Stream stream, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var got = await stream.ReadAsync(buffer.AsMemory(read, count - read), cancellationToken);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read == count ? buffer : buffer[..read];
    }

    private static bool LooksLikeHttp(byte[] prefix)
    {
        if (prefix.Length < 4)
        {
            return false;
        }

        var text = System.Text.Encoding.ASCII.GetString(prefix, 0, 4);
        return text is "GET " or "POST" or "HEAD" or "PUT " or "OPTI" or "CONN" or "DELE" or "PATC";
    }

    private static string DescribeRemote(TcpClient tcp)
    {
        if (tcp.Client.RemoteEndPoint is not IPEndPoint endpoint)
        {
            return "unknown";
        }

        var address = endpoint.Address.IsIPv4MappedToIPv6 ? endpoint.Address.MapToIPv4() : endpoint.Address;
        return new IPEndPoint(address, endpoint.Port).ToString();
    }

    /// <summary>Stream that replays already-read bytes before continuing on the inner stream.</summary>
    private sealed class PrefixedStream : Stream
    {
        private readonly byte[] _prefix;
        private readonly Stream _inner;
        private int _position;

        public PrefixedStream(byte[] prefix, Stream inner)
        {
            _prefix = prefix;
            _inner = inner;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position < _prefix.Length)
            {
                var available = Math.Min(buffer.Length, _prefix.Length - _position);
                _prefix.AsMemory(_position, available).CopyTo(buffer);
                _position += available;
                return available;
            }

            return await _inner.ReadAsync(buffer, cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>Pipes the decrypted HTTPS stream to the local Kestrel instance (plain HTTP).</summary>
    private static async Task ProxyToWebAsync(TcpClient tcp, Stream clientStream, int webPort, CancellationToken cancellationToken)
    {
        using var inner = new TcpClient();
        await inner.ConnectAsync(IPAddress.Loopback, webPort, cancellationToken);
        var innerStream = inner.GetStream();
        var up = clientStream.CopyToAsync(innerStream, cancellationToken);
        var down = innerStream.CopyToAsync(clientStream, cancellationToken);
        try
        {
            await Task.WhenAny(up, down);
        }
        catch
        {
            // Either side closed.
        }
        finally
        {
            try
            {
                tcp.Close();
            }
            catch
            {
                // Already closed.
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
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch
            {
                // Loop already stopped.
            }
        }

        _cts.Dispose();
    }
}
