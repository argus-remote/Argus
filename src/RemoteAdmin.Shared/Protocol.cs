using System.Buffers.Binary;
using System.Text.Json;

namespace RemoteAdmin.Shared;

/// <summary>Names of every command exchanged between the server and the client agent.</summary>
public static class Commands
{
    public const string Hello = "hello";

    public const string SystemInfo = "sys.info";
    public const string SystemHardware = "sys.hardware";
    public const string SystemPing = "sys.ping";
    public const string SystemEnvironment = "sys.environment";
    public const string SystemSessions = "sys.sessions";
    public const string Power = "power";
    public const string MessageShow = "message.show";
    public const string ClipboardGet = "clipboard.get";
    public const string ClipboardSet = "clipboard.set";

    public const string MonitorsList = "monitors.list";

    public const string ServicesList = "services.list";
    public const string ServicesControl = "services.control";
    public const string ServicesDetails = "services.details";

    public const string StartupList = "startup.list";
    public const string StartupDelete = "startup.delete";

    public const string SoftwareList = "software.list";

    public const string NetworkConnections = "net.connections";
    public const string NetworkPing = "net.ping";
    public const string NetworkResolve = "net.resolve";
    public const string NetworkTestPort = "net.testPort";
    public const string NetworkTrace = "net.trace";

    public const string ScreenStart = "screen.start";
    public const string ScreenStop = "screen.stop";
    public const string InputMouse = "input.mouse";
    public const string InputKey = "input.key";
    public const string InputText = "input.text";

    public const string AudioStart = "audio.start";
    public const string AudioStop = "audio.stop";

    public const string MediaPlay = "media.play";
    public const string MediaStop = "media.stop";

    /// <summary>Asks the agent to uninstall itself from the target machine (stops keepalive, removes autostart and files).</summary>
    public const string SelfUninstall = "self.uninstall";

    public const string FileDrives = "fs.drives";
    public const string FileList = "fs.list";
    public const string FileDownload = "fs.download";
    public const string FileUpload = "fs.upload";
    public const string FileDelete = "fs.delete";
    public const string FileMkdir = "fs.mkdir";
    public const string FileRename = "fs.rename";
    public const string FileSearch = "fs.search";
    public const string FileCopy = "fs.copy";
    public const string FileProperties = "fs.properties";
    public const string FileReadText = "fs.readText";
    public const string FileWriteText = "fs.writeText";
    public const string FileDownloadZip = "fs.downloadZip";
    public const string FileHash = "fs.hash";
    public const string FileFolderSizes = "fs.folderSizes";

    public const string ProcessList = "proc.list";
    public const string ProcessKill = "proc.kill";
    public const string ProcessPriority = "proc.priority";
    public const string ProcessSuspend = "proc.suspend";
    public const string ProcessResume = "proc.resume";

    public const string ShellStart = "shell.start";
    public const string ShellWrite = "shell.write";
    public const string ShellStop = "shell.stop";
    public const string ShellOutput = "shell.output";
    public const string ShellExit = "shell.exit";

    public const string RegistryQuery = "reg.query";
    public const string RegistryWrite = "reg.write";
    public const string RegistryDeleteValue = "reg.deleteValue";
    public const string RegistryCreateKey = "reg.createKey";
    public const string RegistryDeleteKey = "reg.deleteKey";

    public const string AdminUsersList = "admin.users.list";
    public const string AdminUserCreate = "admin.users.create";
    public const string AdminUserDelete = "admin.users.delete";
    public const string AdminUserActive = "admin.users.active";
    public const string AdminUserPassword = "admin.users.password";
    public const string AdminUserAdmin = "admin.users.admin";
    public const string AdminTasksList = "admin.tasks.list";
    public const string AdminTaskDelete = "admin.tasks.delete";
    public const string AdminTaskCreate = "admin.tasks.create";
    public const string AdminEventsList = "admin.events.list";
    public const string AdminShell = "admin.shell";

    /// <summary>Binary channel used for screen frames.</summary>
    public const int ScreenChannel = 1;

    /// <summary>Binary channels used for audio streams (16 kHz mono PCM).</summary>
    public const int AudioSystemChannel = 2;
    public const int AudioMicrophoneChannel = 3;

    /// <summary>First binary channel number handed out for file transfers.</summary>
    public const int FirstFileChannel = 100;
}

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>Envelope for every JSON message. Binary data travels in its own frame kind.</summary>
public sealed class Message
{
    public string Id { get; set; } = "";

    /// <summary>request | response | error | event</summary>
    public string Kind { get; set; } = "request";

    public string Command { get; set; } = "";

    public JsonElement? Payload { get; set; }
}

public static class Messages
{
    public static Message Request(string id, string command, object? payload = null) =>
        new() { Id = id, Kind = "request", Command = command, Payload = ToElement(payload) };

    public static Message Response(string id, object? payload = null) =>
        new() { Id = id, Kind = "response", Command = "", Payload = ToElement(payload) };

    public static Message Error(string id, string error) =>
        new() { Id = id, Kind = "error", Command = "", Payload = ToElement(new ErrorDto(error)) };

    public static Message Event(string command, object? payload = null) =>
        new() { Id = "", Kind = "event", Command = command, Payload = ToElement(payload) };

    public static JsonElement? ToElement(object? value) => value switch
    {
        null => null,
        JsonElement element => element,
        _ => JsonSerializer.SerializeToElement(value, ProtocolJson.Options)
    };

    public static T? As<T>(this Message message) =>
        message.Payload is { } payload ? payload.Deserialize<T>(ProtocolJson.Options) : default;

    public static string GetError(this Message message) =>
        message.Payload is { } payload && payload.TryGetProperty("error", out var error)
            ? error.GetString() ?? "Unknown server error"
            : "Unknown server error";
}

public sealed class RemoteException : Exception
{
    public RemoteException(string message) : base(message)
    {
    }
}

/// <summary>A decoded wire frame: either a JSON message or a binary channel chunk.</summary>
public sealed class Frame
{
    public Message? Json { get; init; }
    public int Channel { get; init; }
    public byte[]? Data { get; init; }
}

/// <summary>Thread-safe framed reader/writer on top of a stream (normally an SslStream).</summary>
public sealed class FrameChannel : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public FrameChannel(Stream stream) => _stream = stream;

    public Task<Frame?> ReadAsync(CancellationToken cancellationToken = default) =>
        FrameCodec.ReadAsync(_stream, cancellationToken);

    public async Task WriteJsonAsync(Message message, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await FrameCodec.WriteJsonAsync(_stream, message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task WriteBinaryAsync(int channel, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await FrameCodec.WriteBinaryAsync(_stream, channel, data, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _writeLock.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}

internal static class FrameCodec
{
    private const byte KindJson = 1;
    private const byte KindBinary = 2;
    private const int MaxFrameLength = 64 * 1024 * 1024;

    public static async Task WriteJsonAsync(Stream stream, Message message, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Options);
        await WriteAsync(stream, KindJson, payload, cancellationToken).ConfigureAwait(false);
    }

    public static async Task WriteBinaryAsync(Stream stream, int channel, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var payload = new byte[4 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(payload, channel);
        data.CopyTo(payload.AsMemory(4));
        await WriteAsync(stream, KindBinary, payload, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAsync(Stream stream, byte kind, byte[] payload, CancellationToken cancellationToken)
    {
        var header = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length + 1);
        header[4] = kind;
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Frame?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[5];
        if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length < 1 || length > MaxFrameLength)
        {
            throw new InvalidDataException($"Invalid frame length: {length}");
        }

        var payload = new byte[length - 1];
        if (!await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        switch (header[4])
        {
            case KindJson:
                var message = JsonSerializer.Deserialize<Message>(payload, ProtocolJson.Options)
                              ?? throw new InvalidDataException("Invalid JSON frame");
                return new Frame { Json = message };

            case KindBinary:
                if (payload.Length < 4)
                {
                    throw new InvalidDataException("Invalid binary frame");
                }

                return new Frame
                {
                    Channel = BinaryPrimitives.ReadInt32BigEndian(payload),
                    Data = payload[4..]
                };

            default:
                throw new InvalidDataException($"Unknown frame kind: {header[4]}");
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }
}
