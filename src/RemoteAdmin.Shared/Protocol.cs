using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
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
    public const string SystemCursor = "sys.cursor";
    public const string Power = "power";
    public const string MessageShow = "message.show";
    public const string ClipboardGet = "clipboard.get";
    public const string ClipboardSet = "clipboard.set";

    public const string MonitorsList = "monitors.list";

    public const string ServicesList = "services.list";
    public const string ServicesControl = "services.control";
    public const string ServicesDetails = "services.details";
    public const string ServicesCreate = "services.create";
    public const string ServicesDelete = "services.delete";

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

    /// <summary>Event: cursor position (and shape when it changes) sent independently of the frames.</summary>
    public const string ScreenCursor = "screen.cursor";

    /// <summary>Shows the animated latency clock on the target (compare it with the dashboard's).</summary>
    public const string ScreenClock = "screen.clock";

    /// <summary>Closes the latency clock window on the target.</summary>
    public const string ScreenClockClose = "screen.clock.close";

    /// <summary>Asks the agent for an I-frame on the running screen stream (JPEG fallback ignores it).</summary>
    public const string ScreenKeyframe = "screen.keyframe";
    public const string InputMouse = "input.mouse";
    public const string InputKey = "input.key";
    public const string InputText = "input.text";
    public const string InputTouch = "input.touch";

    /// <summary>Asks the remote user to accept mouse/keyboard control (returns ConsentResultDto).</summary>
    public const string InputConsent = "input.consent";

    /// <summary>Notifies the target that the operator took or released control (updates the consent banner).</summary>
    public const string InputControl = "input.control";

    public const string AudioStart = "audio.start";
    public const string AudioStop = "audio.stop";
    public const string AudioDevices = "audio.devices";

    public const string MediaPlay = "media.play";
    public const string MediaStop = "media.stop";

    /// <summary>Opens a TCP connection to the target's network and relays it on a binary channel.</summary>
    public const string SocksConnect = "socks.connect";

    /// <summary>Chat line from the operator to the target user (payload: ChatLineDto).</summary>
    public const string ChatMessage = "chat.message";

    /// <summary>Closes the chat window on the target.</summary>
    public const string ChatClose = "chat.close";

    /// <summary>Event: the target user answered in the chat (payload: ChatLineDto).</summary>
    public const string ChatReply = "chat.reply";

    /// <summary>Event: the target user closed the chat window.</summary>
    public const string ChatClosed = "chat.closed";

    /// <summary>Asks the agent to uninstall itself from the target machine (stops keepalive, removes autostart and files).</summary>
    public const string SelfUninstall = "self.uninstall";

    /// <summary>Replaces the agent executable with a new build sent by the server, keeping the previous one.</summary>
    public const string SelfUpdate = "self.update";

    /// <summary>Tells the agent to reconnect to another server (kept as fallback: agent.reconnect).</summary>
    public const string AgentReconnect = "agent.reconnect";

    public const string FileDrives = "fs.drives";
    public const string FileList = "fs.list";
    public const string FileDownload = "fs.download";

    /// <summary>Stops an in-flight file stream (channel number) so pausing/cancelling is immediate.</summary>
    public const string FileCancel = "fs.cancel";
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
    public const string FileExtract = "fs.extract";
    public const string FileAttributes = "fs.attributes";
    public const string FileTouch = "fs.touch";
    public const string FileConcat = "fs.concat";
    public const string FileSplit = "fs.split";
    public const string FileReplace = "fs.replace";
    public const string FileManifest = "fs.manifest";
    public const string FileVerifyManifest = "fs.verifyManifest";
    public const string FileLocks = "fs.locks";
    public const string FileAcl = "fs.acl";
    public const string FileAclTakeOwnership = "fs.acl.takeOwnership";
    public const string FileGrep = "fs.grep";
    public const string FileZipList = "fs.zipList";
    public const string FileSignatureSearch = "fs.signatureSearch";
    public const string FileCompare = "fs.compare";
    public const string FileDuplicates = "fs.duplicates";
    public const string FileMetadata = "fs.metadata";
    public const string FileConvertImages = "fs.convertImages";

    public const string ProcessList = "proc.list";
    public const string ProcessKill = "proc.kill";
    public const string ProcessPriority = "proc.priority";
    public const string ProcessSuspend = "proc.suspend";
    public const string ProcessResume = "proc.resume";
    public const string ProcessModules = "proc.modules";
    public const string ProcessMemoryMap = "proc.memoryMap";
    public const string ProcessWindow = "proc.window";
    public const string ProcessThreads = "proc.threads";
    public const string ProcessSignature = "proc.signature";
    public const string ProcessOwner = "proc.owner";
    public const string ProcessWindows = "proc.windows";
    public const string ProcessWindowActivate = "proc.windowActivate";
    public const string ProcessAffinity = "proc.affinity";
    public const string ProcessIoPriority = "proc.ioPriority";
    public const string ProcessSuspendUser = "proc.suspendUser";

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
    public const string RegistrySearch = "reg.search";

    public const string AdminUsersList = "admin.users.list";
    public const string AdminUserCreate = "admin.users.create";
    public const string AdminUserDelete = "admin.users.delete";
    public const string AdminUserActive = "admin.users.active";
    public const string AdminUserPassword = "admin.users.password";
    public const string AdminUserAdmin = "admin.users.admin";
    public const string AdminUserRename = "admin.users.rename";
    public const string AdminTasksList = "admin.tasks.list";
    public const string AdminTaskDelete = "admin.tasks.delete";
    public const string AdminTaskCreate = "admin.tasks.create";
    public const string AdminEventsList = "admin.events.list";
    public const string AdminShell = "admin.shell";

    /// <summary>Runs one PowerShell command elevated through a UAC prompt on the target.</summary>
    public const string AdminElevatedCommand = "admin.elevatedCommand";

    /// <summary>Restarts the agent elevated through the standard Windows UAC consent on the target.</summary>
    public const string AdminElevate = "admin.elevate";

    /// <summary>Runs one cmd.exe command with the agent's rights.</summary>
    public const string AdminCmd = "admin.cmd";
    public const string AdminGroupsList = "admin.groups.list";
    public const string AdminGroupMember = "admin.groups.member";
    public const string AdminDriversList = "admin.drivers.list";
    public const string AdminFirewallState = "admin.firewall.state";
    public const string AdminFirewallSet = "admin.firewall.set";
    public const string AdminFirewallRules = "admin.firewall.rules";
    public const string AdminFirewallRuleSet = "admin.firewall.ruleSet";
    public const string AdminFirewallRuleCreate = "admin.firewall.ruleCreate";
    public const string AdminRdpState = "admin.rdp.state";
    public const string AdminRdpSet = "admin.rdp.set";
    public const string AdminPrintersList = "admin.printers.list";
    public const string AdminPrinterDefault = "admin.printers.default";
    public const string AdminPrintQueue = "admin.printers.queue";
    public const string AdminPrintCancel = "admin.printers.cancel";
    public const string AdminDiskSpeed = "admin.disks.speed";
    public const string AdminDisksList = "admin.disks.list";
    public const string AdminPartitionsList = "admin.disks.partitions";
    public const string AdminSmartList = "admin.disks.smart";
    public const string AdminSmartAttributes = "admin.disks.smartAttributes";    public const string AdminVolumesList = "admin.volumes.list";
    public const string AdminVolumeAssign = "admin.volumes.assign";
    public const string AdminDevicesList = "admin.devices.list";
    public const string AdminDriverSet = "admin.driver.set";
    public const string AdminCleanup = "admin.cleanup";
    public const string AdminSessionLogoff = "admin.session.logoff";
    public const string AdminSessionDisconnect = "admin.session.disconnect";
    public const string AdminLicense = "admin.license";
    public const string AdminProductKey = "admin.productKey";
    public const string AdminProductKeySet = "admin.productKeySet";
    public const string AdminProductKeyClear = "admin.productKeyClear";
    public const string AdminMsiInstall = "admin.msi.install";
    public const string AdminEnvSet = "admin.env.set";
    public const string AdminEnvDelete = "admin.env.delete";
    public const string AdminPageFileList = "admin.pagefile.list";
    public const string AdminPageFileSet = "admin.pagefile.set";
    public const string AdminRestorePoint = "admin.restore.create";
    public const string AdminStartProcess = "admin.start";
    public const string AdminRunAsSystem = "admin.runAsSystem";
    public const string AdminNetworkRenew = "admin.network.renew";
    public const string AdminTaskChange = "admin.task.change";
    public const string AdminUpdatesHistory = "admin.updates.history";
    public const string AdminSoftwareUninstall = "admin.software.uninstall";
    public const string AdminRunAs = "admin.runAs";
    public const string AdminJobRun = "admin.job.run";
    public const string AdminJobStart = "admin.job.start";
    public const string AdminJobList = "admin.job.list";
    public const string AdminJobOutput = "admin.job.output";
    public const string AdminJobStop = "admin.job.stop";
    public const string AdminWslList = "admin.wsl.list";
    public const string AdminWslShutdown = "admin.wsl.shutdown";
    public const string AdminUpdatesList = "admin.updates.list";
    public const string AdminServiceSchedule = "admin.service.schedule";

    public const string AdminBattery = "admin.battery";
    public const string AdminPendingReboot = "admin.reboot";
    public const string AdminCrashes = "admin.crashes";
    public const string AdminFonts = "admin.fonts";
    public const string AdminAssociations = "admin.associations";
    public const string AdminCertificates = "admin.certificates";
    public const string AdminSmb = "admin.smb";
    public const string AdminNfsShares = "admin.nfs.shares";
    public const string AdminAntivirus = "admin.antivirus";
    public const string AdminMemoryModules = "admin.memory";
    public const string AdminProcessIo = "admin.processIo";
    public const string AdminEol = "admin.eol";
    public const string AdminStorageSpaces = "admin.storageSpaces";
    public const string AdminCleanupEstimate = "admin.cleanupEstimate";
    public const string AdminSummary = "admin.summary";
    public const string AdminEnvironmentDiff = "admin.envDiff";
    public const string AdminUsbDevices = "admin.usb";
    public const string AdminPowerProfiles = "admin.powerProfiles";
    public const string AdminSecureBoot = "admin.secureBoot";
    public const string AdminBitLocker = "admin.bitlocker";
    public const string AdminHardwareErrors = "admin.hardwareErrors";
    public const string AdminThirdPartyServices = "admin.thirdPartyServices";
    public const string AdminActivation = "admin.activation";
    public const string AdminSessionResources = "admin.sessionResources";

    /// <summary>Binary channel used for screen frames.</summary>
    public const int ScreenChannel = 1;

    /// <summary>Binary channels used for audio streams (16 kHz mono PCM).</summary>
    public const int AudioSystemChannel = 2;
    public const int AudioMicrophoneChannel = 3;

    /// <summary>First binary channel number handed out for file transfers.</summary>
    public const int FirstFileChannel = 100;
}

/// <summary>Chunk compression for file transfers (each chunk is an independent gzip blob).</summary>
public static class TransferCompression
{
    public static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Fastest, true))
        {
            gzip.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }

    public static byte[] Decompress(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>Versions of the current release, compared by the dashboard to flag outdated agents.</summary>
public static class Versions
{
    public const string Agent = "2.0.0";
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

    /// <summary>Total bytes written on the wire (header included).</summary>
    public long BytesWritten { get; private set; }

    /// <summary>Total bytes read from the wire (header included).</summary>
    public long BytesRead { get; private set; }

    private readonly ConcurrentDictionary<int, long> _channelBytes = new();

    /// <summary>Binary bytes per channel (screen, audio, file transfers…).</summary>
    public IReadOnlyDictionary<int, long> ChannelBytes => _channelBytes;

    /// <summary>Optional debug sink receiving one line per frame (packet tracing).</summary>
    public static Action<string>? TraceSink { get; set; }

    public async Task<Frame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var frame = await FrameCodec.ReadAsync(_stream, cancellationToken).ConfigureAwait(false);
        if (frame is not null)
        {
            BytesRead += 5 + (frame.Json is not null
                ? ApproximateSize(frame.Json)
                : 4 + (frame.Data?.Length ?? 0));
            if (frame.Data is { Length: > 0 } binary)
            {
                _channelBytes.AddOrUpdate(frame.Channel, binary.Length, (_, existing) => existing + binary.Length);
            }

            TraceSink?.Invoke(frame.Json is not null
                ? $"<- {frame.Json.Kind} {frame.Json.Command}"
                : $"<- binary #{frame.Channel} {frame.Data?.Length ?? 0} B");
        }

        return frame;
    }

    public async Task WriteJsonAsync(Message message, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var before = _stream.CanSeek ? _stream.Position : 0;
            await FrameCodec.WriteJsonAsync(_stream, message, cancellationToken).ConfigureAwait(false);
            BytesWritten += _stream.CanSeek ? _stream.Position - before : ApproximateSize(message);
            TraceSink?.Invoke($"-> {message.Kind} {message.Command}");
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
            BytesWritten += 5 + 4 + data.Length;
            _channelBytes.AddOrUpdate(channel, data.Length, (_, existing) => existing + data.Length);
            TraceSink?.Invoke($"-> binary #{channel} {data.Length} B");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static long ApproximateSize(Message message) =>
        5 + (message.Command?.Length ?? 0) + (message.Payload?.GetRawText().Length ?? 0) + 64;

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
    private const byte KindJsonBrotli = 3;
    private const int MaxFrameLength = 64 * 1024 * 1024;
    private const int MinCompressLength = 512;

    public static async Task WriteJsonAsync(Stream stream, Message message, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Options);
        if (payload.Length >= MinCompressLength)
        {
            using var compressed = new MemoryStream();
            await using (var brotli = new BrotliStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                await brotli.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            }

            var result = compressed.ToArray();
            if (result.Length < payload.Length)
            {
                await WriteAsync(stream, KindJsonBrotli, result, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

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

            case KindJsonBrotli:
                using (var compressed = new MemoryStream(payload))
                using (var brotli = new BrotliStream(compressed, CompressionMode.Decompress))
                using (var decompressed = new MemoryStream())
                {
                    await brotli.CopyToAsync(decompressed, cancellationToken).ConfigureAwait(false);
                    var brotliMessage = JsonSerializer.Deserialize<Message>(decompressed.ToArray(), ProtocolJson.Options)
                                        ?? throw new InvalidDataException("Invalid JSON frame");
                    return new Frame { Json = brotliMessage };
                }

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
