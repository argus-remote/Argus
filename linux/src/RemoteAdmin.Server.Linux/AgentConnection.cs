using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>The dashboard's handle on one connected client agent: request/response, events and binary streams.</summary>
public sealed class AgentConnection : IAsyncDisposable
{
    private readonly TcpClient? _tcp;
    private readonly FrameChannel _channel;
    private readonly Func<ClientHello, bool> _authenticate;
    private readonly string _remoteAddress;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message>> _pending = new();
    private readonly Dictionary<int, Action<byte[]?>> _binaryHandlers = new();
    private readonly object _handlerLock = new();
    private int _nextChannel = Commands.FirstFileChannel - 1;
    private Task? _receiveLoop;
    private int _closed;

    public AgentConnection(TcpClient tcp, SslStream ssl, Func<ClientHello, bool> authenticate)
        : this(ssl, DescribeRemoteEndPoint(tcp), authenticate)
    {
        _tcp = tcp;
        SocketTuning.EnableKeepAlive(tcp.Client);
    }

    /// <summary>Connection over any stream (e.g. WebSocket through an HTTP tunnel).</summary>
    public AgentConnection(Stream stream, string remoteAddress, Func<ClientHello, bool> authenticate)
    {
        _channel = new FrameChannel(stream);
        _authenticate = authenticate;
        _remoteAddress = remoteAddress;
    }

    public ClientHello? Hello { get; private set; }

    public string RemoteAddress => _remoteAddress;

    private static string DescribeRemoteEndPoint(TcpClient tcp)
    {
        if (tcp.Client.RemoteEndPoint is not IPEndPoint endpoint)
        {
            return "unknown";
        }

        var address = endpoint.Address;
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return new IPEndPoint(address, endpoint.Port).ToString();
    }

    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    /// <summary>Bytes sent to this agent so far.</summary>
    public long BytesSent => _channel.BytesWritten;

    /// <summary>Bytes received from this agent so far.</summary>
    public long BytesReceived => _channel.BytesRead;

    /// <summary>Binary bytes per channel for this agent.</summary>
    public IReadOnlyDictionary<int, long> ChannelBytes => _channel.ChannelBytes;

    public event Action<AgentConnection>? Closed;
    public event Action<int, byte[]>? BinaryReceived;
    public event Action<Message>? EventReceived;

    public async Task HandshakeAsync(CancellationToken cancellationToken = default)
    {
        var frame = await _channel.ReadAsync(cancellationToken)
                    ?? throw new IOException("Connection closed during handshake");
        var message = frame.Json ?? throw new InvalidDataException("Expected a hello message");
        if (message.Command != Commands.Hello)
        {
            throw new InvalidDataException("Expected a hello message");
        }

        Hello = message.As<ClientHello>() ?? throw new InvalidDataException("Invalid hello payload");
        if (!_authenticate(Hello))
        {
            await _channel.WriteJsonAsync(Messages.Error(message.Id, "Authentication failed"), cancellationToken);
            throw new UnauthorizedAccessException("Client failed authentication");
        }

        await _channel.WriteJsonAsync(Messages.Response(message.Id, new { server = Environment.MachineName }), cancellationToken);
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token), CancellationToken.None);
    }

    public async Task<Message> RequestAsync(
        string command,
        object? payload = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (IsClosed)
        {
            throw new IOException("Connection is closed");
        }

        var id = Guid.NewGuid().ToString("N");
        if (_pending.Count >= 64)
        {
            throw new InvalidOperationException("Too many pending requests for this agent");
        }

        var completion = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await _channel.WriteJsonAsync(Messages.Request(id, command, payload), cancellationToken);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
            using var registration = timeoutSource.Token.Register(() => completion.TrySetCanceled());
            var response = await completion.Task;
            if (response.Kind == "error")
            {
                throw new RemoteException(response.GetError());
            }

            return response;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public Task SendJsonAsync(Message message, CancellationToken cancellationToken = default) =>
        _channel.WriteJsonAsync(message, cancellationToken);

    public Task SendBinaryAsync(int channel, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
        _channel.WriteBinaryAsync(channel, data, cancellationToken);

    public int AllocateChannel() => Interlocked.Increment(ref _nextChannel);

    /// <summary>
    /// Registers a handler for one binary channel. An empty binary frame marks the end of the
    /// stream and invokes <paramref name="onEnd"/>.
    /// </summary>
    public void RegisterChannel(int channel, Action<byte[]> onData, Action? onEnd = null)
    {
        lock (_handlerLock)
        {
            _binaryHandlers[channel] = data =>
            {
                if (data is null || data.Length == 0)
                {
                    lock (_handlerLock)
                    {
                        _binaryHandlers.Remove(channel);
                    }

                    onEnd?.Invoke();
                    return;
                }

                onData(data);
            };
        }
    }

    public void UnregisterChannel(int channel)
    {
        lock (_handlerLock)
        {
            _binaryHandlers.Remove(channel);
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await _channel.ReadAsync(cancellationToken);
                if (frame is null)
                {
                    break;
                }

                if (frame.Json is { } message)
                {
                    switch (message.Kind)
                    {
                        case "response":
                        case "error":
                            if (_pending.TryGetValue(message.Id, out var completion))
                            {
                                completion.TrySetResult(message);
                            }

                            break;
                        case "event":
                            EventReceived?.Invoke(message);
                            break;
                    }
                }
                else if (frame.Data is { } data)
                {
                    Action<byte[]?>? handler;
                    lock (_handlerLock)
                    {
                        _binaryHandlers.TryGetValue(frame.Channel, out handler);
                    }

                    if (handler is not null)
                    {
                        try
                        {
                            handler(data);
                        }
                        catch
                        {
                            UnregisterChannel(frame.Channel);
                        }
                    }
                    else if (data.Length > 0)
                    {
                        BinaryReceived?.Invoke(frame.Channel, data);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch
        {
            // Connection dropped.
        }
        finally
        {
            Close();
        }
    }

    private void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }

        foreach (var completion in _pending.Values)
        {
            completion.TrySetException(new IOException("Connection closed"));
        }

        _pending.Clear();

        // End every open binary stream so receivers (e.g. file downloads) release their resources.
        Action<byte[]?>[] handlers;
        lock (_handlerLock)
        {
            handlers = _binaryHandlers.Values.ToArray();
            _binaryHandlers.Clear();
        }

        foreach (var handler in handlers)
        {
            try
            {
                handler(Array.Empty<byte>());
            }
            catch
            {
                // A receiver failed while cleaning up; nothing more to do.
            }
        }

        Closed?.Invoke(this);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_tcp is not null)
        {
            try
            {
                _tcp.Close();
            }
            catch
            {
                // Already closed.
            }
        }

        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Loop did not stop in time; the socket is already closed.
            }
        }

        try
        {
            await _channel.DisposeAsync();
        }
        catch
        {
            // Already closed.
        }

        _cts.Dispose();
    }
}
