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
    private TcpListener? _listener;
    private Task? _acceptLoop;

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

            _ = HandleClientAsync(tcp, cancellationToken);
        }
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
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch
            {
                // Listener already stopped.
            }
        }

        _cts.Dispose();
    }
}
