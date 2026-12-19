using System.Net;
using System.Net.Sockets;
using System.Text;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Local SOCKS5 proxy whose TCP connections are tunnelled through one agent:
/// point any tool at 127.0.0.1:port and it reaches the target's network.
/// </summary>
public sealed class SocksProxy : IDisposable
{
    private readonly AgentConnection _connection;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    public SocksProxy(AgentConnection connection, int port)
    {
        _connection = connection;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch
            {
                break;
            }

            _ = HandleAsync(client, cancellationToken);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var channel = _connection.AllocateChannel();
        try
        {
            var stream = client.GetStream();

            // Greeting: version 5, one method (no authentication).
            var header = new byte[2];
            await stream.ReadExactlyAsync(header, cancellationToken);
            if (header[0] != 5)
            {
                return;
            }

            var methods = new byte[header[1]];
            await stream.ReadExactlyAsync(methods, cancellationToken);
            await stream.WriteAsync(new byte[] { 5, 0 }, cancellationToken);

            // Request: CONNECT only.
            var request = new byte[4];
            await stream.ReadExactlyAsync(request, cancellationToken);
            if (request[0] != 5 || request[1] != 1)
            {
                return;
            }

            string host;
            switch (request[3])
            {
                case 1:
                    var v4 = new byte[4];
                    await stream.ReadExactlyAsync(v4, cancellationToken);
                    host = new IPAddress(v4).ToString();
                    break;
                case 3:
                    var length = new byte[1];
                    await stream.ReadExactlyAsync(length, cancellationToken);
                    var name = new byte[length[0]];
                    await stream.ReadExactlyAsync(name, cancellationToken);
                    host = Encoding.ASCII.GetString(name);
                    break;
                case 4:
                    var v6 = new byte[16];
                    await stream.ReadExactlyAsync(v6, cancellationToken);
                    host = new IPAddress(v6).ToString();
                    break;
                default:
                    return;
            }

            var portBytes = new byte[2];
            await stream.ReadExactlyAsync(portBytes, cancellationToken);
            var port = (portBytes[0] << 8) | portBytes[1];

            try
            {
                await _connection.RequestAsync(
                    Commands.SocksConnect,
                    new SocksConnectRequest(channel, host, port),
                    TimeSpan.FromSeconds(20));
                await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
            }
            catch
            {
                await stream.WriteAsync(new byte[] { 5, 5, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
                return;
            }

            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _connection.RegisterChannel(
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

            var buffer = new byte[16 * 1024];
            try
            {
                while (true)
                {
                    var read = await stream.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    await _connection.SendBinaryAsync(channel, buffer.AsMemory(0, read), cancellationToken);
                }
            }
            catch
            {
                // Client closed.
            }

            try
            {
                await _connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
            }
            catch
            {
                // Connection gone.
            }

            await Task.WhenAny(finished.Task, Task.Delay(2000, CancellationToken.None));
        }
        catch
        {
            // Handshake or relay failure: drop the connection.
        }
        finally
        {
            _connection.UnregisterChannel(channel);
            client.Dispose();
        }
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
    }
}
