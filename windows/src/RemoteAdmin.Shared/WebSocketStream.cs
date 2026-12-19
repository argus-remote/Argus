using System.Net.WebSockets;

namespace RemoteAdmin.Shared;

/// <summary>
/// Exposes a WebSocket as a byte stream so the framed protocol works unchanged
/// over HTTP tunnels (ngrok, Cloudflare, reverse proxies…).
/// </summary>
public sealed class WebSocketStream : Stream
{
    private readonly WebSocket _socket;
    private readonly bool _ownsSocket;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _receiveBuffer = new byte[64 * 1024];
    private int _receiveOffset;
    private int _receiveCount;
    private bool _closed;

    public WebSocketStream(WebSocket socket, bool ownsSocket = true)
    {
        _socket = socket;
        _ownsSocket = ownsSocket;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_receiveCount > 0)
        {
            return CopyFromBuffer(buffer.Span);
        }

        while (true)
        {
            var result = await _socket.ReceiveAsync(_receiveBuffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                _closed = true;
                return 0;
            }

            _receiveOffset = 0;
            _receiveCount = result.Count;
            if (_receiveCount > 0)
            {
                return CopyFromBuffer(buffer.Span);
            }
        }
    }

    private int CopyFromBuffer(Span<byte> destination)
    {
        var count = Math.Min(destination.Length, _receiveCount);
        _receiveBuffer.AsSpan(_receiveOffset, count).CopyTo(destination);
        _receiveOffset += count;
        _receiveCount -= count;
        return count;
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(buffer, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public override void Flush()
    {
        // WebSocket sends are already flushed per message.
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_ownsSocket)
            {
                try
                {
                    if (!_closed && _socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None)
                            .Wait(TimeSpan.FromSeconds(2));
                    }
                }
                catch
                {
                    // Already closed.
                }

                _socket.Dispose();
                _closed = true;
            }

            _writeLock.Dispose();
        }

        base.Dispose(disposing);
    }
}
