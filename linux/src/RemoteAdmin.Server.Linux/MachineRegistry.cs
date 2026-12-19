using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Keeps every connected agent with its metadata and fans the live streams
/// (screen, audio, shell events) out to the browser sessions watching it.
/// </summary>
public sealed class MachineRegistry
{
    private readonly ConcurrentDictionary<string, Machine> _machines = new();
    private readonly MachineMetaStore _meta;

    public MachineRegistry(MachineMetaStore meta) => _meta = meta;

    public event Action? MachinesChanged;

    public IReadOnlyCollection<Machine> Machines => _machines.Values.ToArray();

    public Machine? Find(string id) => _machines.TryGetValue(id, out var machine) ? machine : null;

    public Machine OnAgentConnected(AgentConnection connection)
    {
        // A reconnecting agent (same name and same certificate) replaces its stale entry.
        foreach (var existing in _machines.Values)
        {
            if (existing.Connection.IsClosed)
            {
                _machines.TryRemove(existing.Id, out var removed);
            }
        }

        var machine = new Machine(connection, _meta);
        _machines[machine.Id] = machine;

        connection.EventReceived += message => machine.BroadcastJson(new
        {
            type = message.Command,
            payload = message.Payload
        });

        connection.BinaryReceived += (channel, data) => machine.BroadcastBinary(channel, data);

        connection.Closed += closedConnection =>
        {
            _machines.TryRemove(machine.Id, out var removedMachine);
            machine.BroadcastJson(new { type = "agent.closed" });
            machine.CloseStreams();
            MachinesChanged?.Invoke();
        };

        MachinesChanged?.Invoke();
        return machine;
    }

    public sealed class Machine
    {
        private readonly List<MachineStream> _streams = new();
        private readonly object _lock = new();
        private readonly MachineMetaStore _meta;
        private int _screenRefs;

        public Machine(AgentConnection connection, MachineMetaStore meta)
        {
            Connection = connection;
            _meta = meta;
            Id = Guid.NewGuid().ToString("N")[..12];
            ConnectedAt = DateTimeOffset.Now;
        }

        public string Id { get; }

        public AgentConnection Connection { get; }

        public DateTimeOffset ConnectedAt { get; }

        /// <summary>True when quarantine mode holds this agent until an operator approves it.</summary>
        public bool Pending { get; set; }

        public ClientHello Hello => Connection.Hello ?? throw new InvalidOperationException("Agent not registered.");

        public MachineMetaStore.Entry Meta => _meta.Get(Hello.Name);

        public object Summary => new
        {
            id = Id,
            name = Hello.Name,
            user = Hello.User,
            os = Hello.Os,
            arch = Hello.Arch,
            version = Hello.Version,
            elevated = Hello.Elevated,
            address = Connection.RemoteAddress,
            connectedAt = ConnectedAt,
            bytesSent = Connection.BytesSent,
            bytesReceived = Connection.BytesReceived,
            channels = Connection.ChannelBytes,
            online = !Connection.IsClosed,
            pending = Pending,
            favorite = Meta.Favorite,
            tags = Meta.Tags,
            notes = Meta.Notes
        };

        /// <summary>Adds a browser WebSocket to the broadcast list of this machine.</summary>
        public MachineStream AddStream(WebSocket socket)
        {
            var stream = new MachineStream(socket);
            lock (_lock)
            {
                _streams.Add(stream);
            }

            return stream;
        }

        public void RemoveStream(MachineStream stream)
        {
            lock (_lock)
            {
                _streams.Remove(stream);
            }

            stream.Complete();
        }

        public void BroadcastJson(object message)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Options);
            MachineStream[] streams;
            lock (_lock)
            {
                streams = _streams.ToArray();
            }

            foreach (var stream in streams)
            {
                stream.Queue(false, bytes);
            }
        }

        public void BroadcastBinary(int channel, byte[] data)
        {
            var frame = new byte[4 + data.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame, channel);
            data.CopyTo(frame.AsSpan(4));

            MachineStream[] streams;
            lock (_lock)
            {
                streams = _streams.ToArray();
            }

            foreach (var stream in streams)
            {
                stream.Queue(true, frame);
            }
        }

        public int AddScreenRef() => Interlocked.Increment(ref _screenRefs);

        public int RemoveScreenRef() => Math.Max(0, Interlocked.Decrement(ref _screenRefs));

        public void CloseStreams()
        {
            MachineStream[] streams;
            lock (_lock)
            {
                streams = _streams.ToArray();
                _streams.Clear();
            }

            foreach (var stream in streams)
            {
                stream.Complete();
            }
        }
    }

    /// <summary>One browser WebSocket watching a machine, with a bounded outbound queue.</summary>
    public sealed class MachineStream
    {
        private readonly WebSocket _socket;
        private readonly Channel<(bool Binary, byte[] Data)> _outbound =
            Channel.CreateBounded<(bool, byte[])>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
        private readonly Task _writer;

        public MachineStream(WebSocket socket)
        {
            _socket = socket;
            _writer = Task.Run(WriteLoopAsync);
        }

        public void Queue(bool binary, byte[] data)
        {
            // Binary frames are lossy under pressure (screen); JSON control frames must not be dropped silently.
            _outbound.Writer.TryWrite((binary, data));
        }

        private async Task WriteLoopAsync()
        {
            await foreach (var (binary, data) in _outbound.Reader.ReadAllAsync())
            {
                try
                {
                    await _socket.SendAsync(
                        data,
                        binary ? WebSocketMessageType.Binary : WebSocketMessageType.Text,
                        true,
                        CancellationToken.None);
                }
                catch
                {
                    break;
                }
            }

            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                }
            }
            catch
            {
                // Already closed.
            }
        }

        public void Complete()
        {
            _outbound.Writer.TryComplete();
            try
            {
                _socket.Abort();
            }
            catch
            {
                // Already gone.
            }
        }
    }
}
