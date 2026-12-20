using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Encrypted connection to the management server plus the handlers for every command.</summary>
internal sealed class ClientConnection : IAsyncDisposable
{
    private const string Version = Versions.Agent;

    /// <summary>Set when the pinned server certificate does not match: the agent must not keep retrying.</summary>
    public static bool ServerCertificateMismatch { get; private set; }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IPAddress[] Addresses, long Timestamp)> ResolvedHosts = new();

    private readonly TcpClient? _tcp;
    private readonly FrameChannel _channel;
    private readonly AgentConfig _config;
    private readonly CancellationTokenSource _cts;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message>> _pending = new();
    private readonly Dictionary<int, Action<byte[]?>> _binaryHandlers = new();
    private readonly object _handlerLock = new();
    private readonly List<IDisposable> _resources = new();
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _transferCancels = new();
    private readonly Dictionary<int, ShellSession> _shells = new();
    private int _nextShellId;
    private ScreenStreamer? _screen;
    private ConsentBanner? _consent;
    private ChatWindow? _chat;
    private LatencyClockWindow? _clock;
    private MonitorDto? _activeMonitor;
    private AudioStreamer? _audio;
    private MediaPlayerHost? _media;
    private X509Certificate2? _clientCertificate;
    private bool _disposed;

    private ClientConnection(Stream stream, TcpClient? tcp, AgentConfig config, CancellationToken cancellationToken)
    {
        _tcp = tcp;
        _config = config;
        _channel = new FrameChannel(stream);
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    public static async Task<ClientConnection> ConnectAsync(AgentConfig config, string host, int port, CancellationToken cancellationToken)
    {
        if (host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            return await ConnectWebSocketAsync(config, host, cancellationToken);
        }

        host = host.Trim();
        if (host.Length > 1 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        TcpClient tcp;
        Stream networkStream;
        var dohAddresses = string.IsNullOrWhiteSpace(config.DohServer) || IPAddress.TryParse(host, out _)
            ? null
            : await ResolveCachedAsync(host, () => ResolveWithDohAsync(config.DohServer, host, cancellationToken));
        if (!string.IsNullOrWhiteSpace(config.Proxy))
        {
            // Outbound HTTP proxy: open a CONNECT tunnel, then run TLS inside it.
            var proxy = new Uri(config.Proxy);
            tcp = new TcpClient();
            await tcp.ConnectAsync(proxy.Host, proxy.Port, cancellationToken);
            networkStream = tcp.GetStream();
            await NegotiateProxyTunnelAsync(networkStream, host, port, proxy, cancellationToken);
        }
        else if (config.Ipv6Only)
        {
            var addresses = await ResolveCachedAsync(host, async () => await Dns.GetHostAddressesAsync(host, cancellationToken));
            var ipv6 = addresses.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetworkV6)
                       ?? throw new InvalidOperationException($"No IPv6 address for {host}");
            tcp = new TcpClient(AddressFamily.InterNetworkV6);
            await tcp.ConnectAsync(new IPEndPoint(ipv6, port), cancellationToken);
            networkStream = tcp.GetStream();
        }
        else
        {
            tcp = host.Contains(':')
                ? new TcpClient(AddressFamily.InterNetworkV6)
                : new TcpClient();
            if (dohAddresses is { Length: > 0 })
            {
                Exception? lastError = null;
                foreach (var address in dohAddresses)
                {
                    try
                    {
                        await tcp.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
                        lastError = null;
                        break;
                    }
                    catch (Exception exception)
                    {
                        lastError = exception;
                    }
                }

                if (lastError is not null)
                {
                    throw lastError;
                }
            }
            else
            {
                await tcp.ConnectAsync(host, port, cancellationToken);
            }

            networkStream = tcp.GetStream();
        }

        tcp.NoDelay = true;
        SocketTuning.EnableKeepAlive(tcp.Client);
        var ssl = new SslStream(networkStream, false);
        var connection = new ClientConnection(ssl, tcp, config, cancellationToken);
        try
        {
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = "RemoteAdmin",
                EnabledSslProtocols = config.Tls13Only ? SslProtocols.Tls13 : SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = connection.ValidateServerCertificate
            };

            // mTLS: each agent presents its own certificate so the server can identify and revoke it.
            var clientCertificate = config.LoadClientCertificate();
            if (clientCertificate is not null)
            {
                options.ClientCertificates = new X509CertificateCollection { clientCertificate };
                connection._clientCertificate = clientCertificate;
            }

            await ssl.AuthenticateAsClientAsync(options, cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        return connection;
    }

    /// <summary>Resolves a host once and keeps the result for 5 minutes.</summary>
    private static async Task<IPAddress[]> ResolveCachedAsync(string host, Func<Task<IPAddress[]>> resolve)
    {
        if (ResolvedHosts.TryGetValue(host, out var cached) && Environment.TickCount64 - cached.Timestamp < 300_000)
        {
            return cached.Addresses;
        }

        var addresses = await resolve();
        ResolvedHosts[host] = (addresses, Environment.TickCount64);
        return addresses;
    }

    /// <summary>Resolves A and AAAA records through a DNS-over-HTTPS JSON endpoint.</summary>
    private static async Task<IPAddress[]> ResolveWithDohAsync(string dohServer, string host, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Add("accept", "application/dns-json");
        var addresses = new List<IPAddress>();
        foreach (var type in new[] { "A", "AAAA" })
        {
            var url = $"{dohServer.TrimEnd('/')}?name={Uri.EscapeDataString(host)}&type={type}";
            using var response = await http.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = System.Text.Json.JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("Answer", out var answers))
            {
                continue;
            }

            foreach (var answer in answers.EnumerateArray())
            {
                if (answer.TryGetProperty("data", out var data) && IPAddress.TryParse(data.GetString(), out var address))
                {
                    addresses.Add(address);
                }
            }
        }

        return addresses.ToArray();
    }

    /// <summary>Opens an HTTP CONNECT tunnel through an outbound proxy.</summary>
    private static async Task NegotiateProxyTunnelAsync(Stream stream, string host, int port, Uri proxy, CancellationToken cancellationToken)
    {
        var request = new System.Text.StringBuilder();
        request.Append($"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\n");
        if (!string.IsNullOrEmpty(proxy.UserInfo))
        {
            var credentials = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(proxy.UserInfo)));
            request.Append($"Proxy-Authorization: Basic {credentials}\r\n");
        }

        request.Append("\r\n");
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(request.ToString()), cancellationToken);

        var response = new System.Text.StringBuilder();
        var single = new byte[1];
        while (!response.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(single, cancellationToken) == 0)
            {
                throw new IOException("The proxy closed the connection.");
            }

            response.Append((char)single[0]);
            if (response.Length > 8192)
            {
                throw new IOException("Proxy response too large.");
            }
        }

        var statusLine = response.ToString().Split('\r')[0];
        if (!statusLine.Contains(" 200", StringComparison.Ordinal))
        {
            throw new IOException("Proxy refused the tunnel: " + statusLine);
        }
    }

    /// <summary>
    /// Connects over a WebSocket URL (ws/wss): used through HTTP tunnels such as ngrok.
    /// The tunnel provides the transport encryption for wss; the PSK/mTLS still gate access.
    /// </summary>
    private static async Task<ClientConnection> ConnectWebSocketAsync(AgentConfig config, string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new UriFormatException($"Invalid WebSocket address: {url}");
        }

        var socket = new System.Net.WebSockets.ClientWebSocket();
        if (!string.IsNullOrWhiteSpace(config.Proxy))
        {
            socket.Options.Proxy = new WebProxy(config.Proxy);
        }

        try
        {
            await socket.ConnectAsync(uri, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new ClientConnection(new WebSocketStream(socket), null, config, cancellationToken);
    }

    /// <summary>
    /// Compares the running executable with the agent.sha256 record next to it
    /// (written on first run or by an update). Detects a modified or corrupted binary.
    /// </summary>
    private static bool VerifyBinary()
    {
        try
        {
            var executable = Environment.ProcessPath;
            if (executable is null)
            {
                return false;
            }

            string hash;
            using (var stream = File.OpenRead(executable))
            {
                hash = Convert.ToHexString(SHA256.HashData(stream));
            }

            var record = Path.Combine(AppContext.BaseDirectory, "agent.sha256");
            if (!File.Exists(record))
            {
                File.WriteAllText(record, hash);
                return true;
            }

            return string.Equals(File.ReadAllText(record).Trim(), hash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Certificate pinning: trust the pinned SHA-256 fingerprint, or pin on first use.</summary>
    private bool ValidateServerCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return false;
        }

        // Behind a TLS-terminating tunnel the exact certificate cannot be pinned:
        // fall back to the OS trust store (no invalid certificate is accepted).
        if (_config.TrustSystemCertificates)
        {
            return errors == SslPolicyErrors.None;
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
        if (string.IsNullOrWhiteSpace(_config.PinnedFingerprint))
        {
            _config.PinnedFingerprint = fingerprint;
            _config.Save();
            Console.WriteLine($"[*] Pinned server certificate on first use: {fingerprint}");
            return true;
        }

        if (string.Equals(fingerprint, _config.PinnedFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        Console.WriteLine($"[!] Server certificate mismatch (expected {_config.PinnedFingerprint}, got {fingerprint})");
        ServerCertificateMismatch = true;
        return false;
    }

    public async Task RunAsync()
    {
        var receiveLoop = ReceiveLoopAsync(_cts.Token);

        var hello = Messages.Request(
            Guid.NewGuid().ToString("N"),
            Commands.Hello,
            new ClientHello(
                _config.Name,
                Environment.UserName,
                RuntimeInformation.OSDescription,
                RuntimeInformation.ProcessArchitecture.ToString(),
                Version,
                _config.Psk,
                AdminTools.IsElevated,
                Guid.NewGuid().ToString("N"),
                VerifyBinary(),
                _clientCertificate is null ? "" : Certificates.Fingerprint(_clientCertificate)));

        var acknowledgement = await SendAndWaitAsync(hello, TimeSpan.FromSeconds(10), _cts.Token);
        if (acknowledgement.Kind == "error")
        {
            throw new RemoteException(acknowledgement.GetError());
        }

        Console.WriteLine($"[+] Registered as {_config.Name} ({Environment.UserName})");
        await receiveLoop;
    }

    private async Task<Message> SendAndWaitAsync(Message message, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[message.Id] = completion;
        try
        {
            await _channel.WriteJsonAsync(message, cancellationToken);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            using var registration = timeoutSource.Token.Register(() => completion.TrySetCanceled());
            return await completion.Task;
        }
        finally
        {
            _pending.TryRemove(message.Id, out _);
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
                        case "request":
                            _ = Task.Run(() => HandleRequestAsync(message), CancellationToken.None);
                            break;
                        case "response":
                        case "error":
                            if (_pending.TryGetValue(message.Id, out var completion))
                            {
                                completion.TrySetResult(message);
                            }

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

                    handler?.Invoke(data.Length == 0 ? null : data);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception exception)
        {
            Console.WriteLine($"[-] Connection error: {exception.Message}");
        }
        finally
        {
            foreach (var completion in _pending.Values)
            {
                completion.TrySetException(new IOException("Connection closed"));
            }

            _pending.Clear();
        }
    }

    private async Task HandleRequestAsync(Message request)
    {
        try
        {
            if (_config.GuestMode && !IsGuestAllowed(request.Command))
            {
                throw new UnauthorizedAccessException("Guest mode: command not allowed.");
            }

            switch (request.Command)
            {
                case Commands.FileDownload:
                    await DownloadAsync(request);
                    return;
                case Commands.FileDownloadZip:
                    await DownloadZipAsync(request);
                    return;
                case Commands.FileUpload:
                    await PrepareUploadAsync(request);
                    return;
                case Commands.SelfUpdate:
                    await PrepareUpdateAsync(request);
                    return;
            }

            var result = Dispatch(request);
            await _channel.WriteJsonAsync(Messages.Response(request.Id, result), _cts.Token);
        }
        catch (Exception exception)
        {
            try
            {
                await _channel.WriteJsonAsync(Messages.Error(request.Id, exception.Message), _cts.Token);
            }
            catch
            {
                // The connection is gone.
            }
        }
    }

    /// <summary>Commands a guest agent still answers: read-only system information.</summary>
    private static readonly HashSet<string> GuestCommands = new(StringComparer.Ordinal)
    {
        Commands.SystemInfo,
        Commands.SystemHardware,
        Commands.SystemPing,
        Commands.MonitorsList,
        Commands.SoftwareList
    };

    private static bool IsGuestAllowed(string command) => GuestCommands.Contains(command);

    private object? Dispatch(Message request) => request.Command switch
    {
        Commands.SystemInfo => GetSystemInfo(),
        Commands.SystemHardware => HardwareInfo.Get(),
        Commands.SystemPing => new { },
        Commands.SystemEnvironment => SystemTools.Environment(),
        Commands.SystemSessions => SystemTools.Sessions(),
        Commands.SystemCursor => new CursorDto(Cursor.Position.X, Cursor.Position.Y),
        Commands.Power => PowerAction(request),
        Commands.MessageShow => ShowMessage(request),
        Commands.ClipboardGet => GetClipboard(),
        Commands.ClipboardSet => SetClipboard(request),
        Commands.MonitorsList => new MonitorListDto(
            HardwareInfo.GetMonitors(),
            ActiveMonitorIndex(HardwareInfo.GetMonitors())),
        Commands.ScreenStart => StartScreen(request),
        Commands.ScreenStop => StopScreen(),
        Commands.ScreenKeyframe => RequestScreenKeyframe(),
        Commands.AudioStart => StartAudio(request),
        Commands.AudioStop => StopAudio(),
        Commands.AudioDevices => AudioStreamer.ListDevices(),
        Commands.MediaPlay => PlayMedia(request),
        Commands.MediaStop => StopMedia(),
        Commands.SocksConnect => ConnectSocks(request),
        Commands.SelfUninstall => UninstallSelf(),
        Commands.AgentReconnect => ReconnectAgent(request),
        Commands.InputMouse => HandleMouse(request),
        Commands.InputTouch => HandleTouch(request),
        Commands.InputConsent => RequestConsent(),
        Commands.InputControl => UpdateControlState(request),
        Commands.InputKey => HandleKey(request),
        Commands.InputText => HandleText(request),
        Commands.ChatMessage => ShowChat(request),
        Commands.ChatClose => CloseChat(),
        Commands.ScreenClock => ShowLatencyClock(),
        Commands.ScreenClockClose => CloseLatencyClock(),
        Commands.FileCancel => CancelTransfer(request),
        Commands.FileDrives => new DriveListDto(FileTools.GetDrives()),
        Commands.FileList => FileTools.List(GetPath(request)),
        Commands.FileDelete => DeleteFile(request),
        Commands.FileExtract => ExtractArchive(request),
        Commands.FileAttributes => AttributesAction(request),
        Commands.FileTouch => TouchAction(request),
        Commands.FileConcat => ConcatAction(request),
        Commands.FileSplit => SplitAction(request),
        Commands.FileManifest => FileTools.CreateManifest(GetPath(request)),
        Commands.FileVerifyManifest => FileTools.VerifyManifest(GetPath(request)),
        Commands.FileReplace => ReplaceAction(request),
        Commands.FileLocks => LockingProcesses(request),
        Commands.FileAcl => FileTools.Acl(GetPath(request)),
        Commands.FileAclTakeOwnership => FileTools.TakeOwnership(GetPath(request)),
        Commands.FileMkdir => MakeDirectory(request),
        Commands.FileRename => RenamePath(request),
        Commands.FileSearch => SearchFiles(request),
        Commands.FileCopy => CopyPath(request),
        Commands.FileProperties => FileTools.Properties(GetPath(request)),
        Commands.FileReadText => ReadText(request),
        Commands.FileWriteText => WriteText(request),
        Commands.FileHash => HashFile(request),
        Commands.FileGrep => GrepFiles(request),
        Commands.FileZipList => FileTools.ZipEntries(GetPath(request)),
        Commands.FileSignatureSearch => SignatureSearch(request),
        Commands.FileCompare => CompareFiles(request),
        Commands.FileDuplicates => FileTools.Duplicates(GetPath(request)),
        Commands.FileMetadata => FileTools.Metadata(GetPath(request)),
        Commands.FileConvertImages => FileTools.ConvertImages(request.As<ImageConvertRequest>() ?? throw new InvalidDataException("Invalid convert payload")),
        Commands.FileFolderSizes => FileTools.FolderSizes(GetPath(request)),
        Commands.ProcessList => ProcessTools.List(),
        Commands.ProcessKill => KillProcess(request),
        Commands.ProcessPriority => SetPriority(request),
        Commands.ProcessSuspend => ToggleSuspend(request, true),
        Commands.ProcessResume => ToggleSuspend(request, false),
        Commands.ProcessModules => ProcessTools.Modules(PidOf(request)),
        Commands.ProcessMemoryMap => ProcessTools.MemoryMap(PidOf(request)),
        Commands.ProcessWindow => WindowAction(request),
        Commands.ProcessThreads => ProcessTools.Threads(PidOf(request)),
        Commands.ProcessSignature => ProcessTools.Signature(PidOf(request)),
        Commands.ProcessOwner => ProcessTools.Owner(PidOf(request)),
        Commands.ProcessWindows => ProcessTools.ListWindows(),
        Commands.ProcessWindowActivate => ProcessTools.ActivateWindow(request.As<WindowActivateRequest>()?.Handle ?? throw new InvalidDataException("Invalid window payload")),
        Commands.ProcessAffinity => AffinityAction(request),
        Commands.ProcessIoPriority => IoPriorityAction(request),
        Commands.ProcessSuspendUser => SuspendUserAction(request),
        Commands.ServicesList => new ServiceListDto(ServiceManager.List()),
        Commands.ServicesControl => ControlService(request),
        Commands.ServicesDetails => ShowServiceDetails(request),
        Commands.ServicesCreate => CreateService(request),
        Commands.ServicesDelete => DeleteService(request),
        Commands.StartupList => StartupManager.List(),
        Commands.StartupDelete => DeleteStartup(request),
        Commands.SoftwareList => SoftwareInventory.List(),
        Commands.NetworkConnections => NetworkTools.Connections(),
        Commands.NetworkPing => PingHost(request),
        Commands.NetworkResolve => ResolveHost(request),
        Commands.NetworkTrace => TraceHost(request),
        Commands.NetworkTestPort => TestPort(request),
        Commands.ShellStart => StartShell(request),
        Commands.ShellWrite => WriteShell(request),
        Commands.ShellStop => StopShell(request),
        Commands.RegistryQuery => QueryRegistry(request),
        Commands.RegistryWrite => WriteRegistry(request),
        Commands.RegistryDeleteValue => DeleteRegistryValue(request),
        Commands.RegistryCreateKey => CreateRegistryKey(request),
        Commands.RegistryDeleteKey => DeleteRegistryKey(request),
        Commands.RegistrySearch => SearchRegistry(request),
        Commands.AdminUsersList => AdminTools.ListUsers(),
        Commands.AdminUserCreate => AdminTools.CreateUser(request.As<UserCreateRequest>() ?? throw new InvalidDataException("Invalid user payload")),
        Commands.AdminUserDelete => AdminTools.DeleteUser(request.As<UserNameRequest>() ?? throw new InvalidDataException("Invalid user payload")),
        Commands.AdminUserActive => AdminTools.SetUserActive(request.As<UserActiveRequest>() ?? throw new InvalidDataException("Invalid user payload")),
        Commands.AdminUserPassword => AdminTools.SetUserPassword(request.As<UserPasswordRequest>() ?? throw new InvalidDataException("Invalid user payload")),
        Commands.AdminUserAdmin => AdminTools.SetUserAdmin(request.As<UserAdminRequest>() ?? throw new InvalidDataException("Invalid user payload")),
        Commands.AdminUserRename => AdminTools.RenameUser(request.As<UserRenameRequest>() ?? throw new InvalidDataException("Invalid user payload")),
        Commands.AdminTasksList => AdminTools.ListTasks(),
        Commands.AdminTaskDelete => AdminTools.DeleteTask(request.As<UserNameRequest>() ?? throw new InvalidDataException("Invalid task payload")),
        Commands.AdminTaskCreate => AdminTools.CreateTask(request.As<ScheduledTaskCreateRequest>() ?? throw new InvalidDataException("Invalid task payload")),
        Commands.AdminEventsList => AdminTools.ListEvents(request.As<EventLogRequest>() ?? new EventLogRequest("System", 100)),
        Commands.AdminShell => AdminTools.RunPowerShell(request.As<AdminShellRequest>() ?? throw new InvalidDataException("Invalid shell payload")),
        Commands.AdminElevatedCommand => AdminTools.StartElevated(request.As<AdminShellRequest>() ?? throw new InvalidDataException("Invalid shell payload")),
        Commands.AdminElevate => AdminTools.RequestElevation(),
        Commands.AdminCmd => AdminTools.RunCmd(request.As<AdminShellRequest>() ?? throw new InvalidDataException("Invalid shell payload")),
        Commands.AdminGroupsList => AdminTools.ListGroups(),
        Commands.AdminGroupMember => AdminTools.ChangeGroupMember(request.As<GroupMemberRequest>() ?? throw new InvalidDataException("Invalid group payload")),
        Commands.AdminDriversList => AdminTools.ListDrivers(),
        Commands.AdminFirewallState => AdminTools.FirewallState(),
        Commands.AdminFirewallSet => AdminTools.SetFirewallState(request.As<FirewallSetRequest>() ?? throw new InvalidDataException("Invalid firewall payload")),
        Commands.AdminFirewallRules => AdminTools.FirewallRules(),
        Commands.AdminFirewallRuleSet => AdminTools.SetFirewallRule(request.As<FirewallRuleSetRequest>() ?? throw new InvalidDataException("Invalid firewall payload")),
        Commands.AdminFirewallRuleCreate => AdminTools.CreateFirewallRule(request.As<FirewallRuleCreateRequest>() ?? throw new InvalidDataException("Invalid firewall payload")),
        Commands.AdminRdpState => AdminTools.RdpState(),
        Commands.AdminRdpSet => AdminTools.SetRdpState(request.As<RdpStateDto>() ?? throw new InvalidDataException("Invalid RDP payload")),
        Commands.AdminPrintersList => AdminTools.ListPrinters(),
        Commands.AdminPrinterDefault => AdminTools.SetDefaultPrinter(request.As<PrinterDefaultRequest>() ?? throw new InvalidDataException("Invalid printer payload")),
        Commands.AdminPrintQueue => AdminTools.ListPrintJobs(),
        Commands.AdminPrintCancel => AdminTools.CancelPrintJob(request.As<PrintJobCancelRequest>() ?? throw new InvalidDataException("Invalid print payload")),
        Commands.AdminDiskSpeed => AdminTools.DiskSpeed(),
        Commands.AdminDisksList => AdminTools.ListDisks(),
        Commands.AdminPartitionsList => AdminTools.ListPartitions(),
        Commands.AdminSmartList => AdminTools.ListSmart(),
        Commands.AdminSmartAttributes => AdminTools.SmartAttributes(),
        Commands.AdminVolumesList => AdminTools.ListVolumes(),
        Commands.AdminVolumeAssign => AdminTools.AssignDriveLetter(request.As<AssignLetterRequest>() ?? throw new InvalidDataException("Invalid volume payload")),
        Commands.AdminDevicesList => AdminTools.ListDevices(),
        Commands.AdminDriverSet => AdminTools.SetDriverStart(request.As<DriverStartRequest>() ?? throw new InvalidDataException("Invalid driver payload")),
        Commands.AdminCleanup => AdminTools.Cleanup(),
        Commands.AdminSessionLogoff => AdminTools.LogoffSession(request.As<SessionIdRequest>() ?? throw new InvalidDataException("Invalid session payload")),
        Commands.AdminSessionDisconnect => AdminTools.DisconnectSession(request.As<SessionIdRequest>() ?? throw new InvalidDataException("Invalid session payload")),
        Commands.AdminLicense => AdminTools.LicenseInfo(),
        Commands.AdminProductKey => AdminTools.ProductKey(),
        Commands.AdminProductKeySet => AdminTools.ProductKeySet(request.As<ProductKeyRequest>() ?? throw new InvalidDataException("Invalid product key payload")),
        Commands.AdminProductKeyClear => AdminTools.ProductKeyClear(),
        Commands.AdminMsiInstall => AdminTools.InstallMsi(request.As<MsiInstallRequest>() ?? throw new InvalidDataException("Invalid MSI payload")),
        Commands.AdminEnvSet => AdminTools.SetEnvironment(request.As<EnvSetRequest>() ?? throw new InvalidDataException("Invalid environment payload")),
        Commands.AdminEnvDelete => AdminTools.DeleteEnvironment(request.As<EnvDeleteRequest>() ?? throw new InvalidDataException("Invalid environment payload")),
        Commands.AdminPageFileList => AdminTools.ListPageFiles(),
        Commands.AdminPageFileSet => AdminTools.SetPageFile(request.As<PageFileSetRequest>() ?? throw new InvalidDataException("Invalid pagefile payload")),
        Commands.AdminRestorePoint => AdminTools.CreateRestorePoint(request.As<RestorePointRequest>() ?? throw new InvalidDataException("Invalid restore payload")),
        Commands.AdminStartProcess => AdminTools.StartProcess(request.As<StartProcessRequest>() ?? throw new InvalidDataException("Invalid start payload")),
        Commands.AdminRunAsSystem => AdminTools.RunAsSystem(request.As<StartProcessRequest>() ?? throw new InvalidDataException("Invalid start payload")),
        Commands.AdminNetworkRenew => AdminTools.RenewNetwork(),
        Commands.AdminTaskChange => AdminTools.ChangeTask(request.As<TaskChangeRequest>() ?? throw new InvalidDataException("Invalid task payload")),
        Commands.AdminUpdatesHistory => AdminTools.UpdatesHistory(),
        Commands.AdminSoftwareUninstall => AdminTools.UninstallSoftware(request.As<SoftwareUninstallRequest>() ?? throw new InvalidDataException("Invalid uninstall payload")),
        Commands.AdminRunAs => AdminTools.RunAs(request.As<RunAsRequest>() ?? throw new InvalidDataException("Invalid run-as payload")),
        Commands.AdminJobRun => AdminTools.RunInJob(request.As<JobRunRequest>() ?? throw new InvalidDataException("Invalid job payload")),
        Commands.AdminJobStart => AdminTools.StartBackgroundJob(request.As<JobStartRequest>() ?? throw new InvalidDataException("Invalid job payload")),
        Commands.AdminJobList => AdminTools.ListBackgroundJobs(),
        Commands.AdminJobOutput => AdminTools.ReadJobOutput(request.As<JobIdRequest>() ?? throw new InvalidDataException("Invalid job payload")),
        Commands.AdminJobStop => AdminTools.StopBackgroundJob(request.As<JobIdRequest>() ?? throw new InvalidDataException("Invalid job payload")),
        Commands.AdminWslList => AdminTools.WslList(),
        Commands.AdminWslShutdown => AdminTools.WslShutdown(),
        Commands.AdminUpdatesList => AdminTools.ListUpdates(),
        Commands.AdminServiceSchedule => AdminTools.ScheduleServiceRestart(request.As<ServiceScheduleRequest>() ?? throw new InvalidDataException("Invalid schedule payload")),
        Commands.AdminBattery => AdminTools.Battery(),
        Commands.AdminPendingReboot => AdminTools.PendingReboot(),
        Commands.AdminCrashes => AdminTools.Crashes(),
        Commands.AdminFonts => AdminTools.Fonts(),
        Commands.AdminAssociations => AdminTools.Associations(),
        Commands.AdminCertificates => AdminTools.Certificates(),
        Commands.AdminSmb => AdminTools.Smb(),
        Commands.AdminNfsShares => AdminTools.NfsShares(),
        Commands.AdminAntivirus => AdminTools.Antivirus(),
        Commands.AdminMemoryModules => AdminTools.MemoryModules(),
        Commands.AdminProcessIo => AdminTools.ProcessIo(),
        Commands.AdminEol => AdminTools.Eol(),
        Commands.AdminStorageSpaces => AdminTools.StorageSpaces(),
        Commands.AdminCleanupEstimate => AdminTools.CleanupEstimate(),
        Commands.AdminSummary => AdminTools.Summary(),
        Commands.AdminEnvironmentDiff => AdminTools.EnvironmentDiff(),
        Commands.AdminUsbDevices => AdminTools.UsbDevices(),
        Commands.AdminPowerProfiles => AdminTools.PowerProfiles(),
        Commands.AdminSecureBoot => AdminTools.SecureBoot(),
        Commands.AdminBitLocker => AdminTools.BitLocker(),
        Commands.AdminHardwareErrors => AdminTools.HardwareErrors(),
        Commands.AdminThirdPartyServices => AdminTools.ThirdPartyServices(),
        Commands.AdminActivation => AdminTools.Activation(),
        Commands.AdminSessionResources => AdminTools.SessionResources(),
        _ => throw new NotSupportedException($"Unknown command '{request.Command}'")
    };

    // ---------------------------------------------------------------- system

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    private static SystemInfoDto GetSystemInfo() => new(
        Environment.MachineName,
        Environment.UserName,
        RuntimeInformation.OSDescription,
        RuntimeInformation.ProcessArchitecture.ToString(),
        Environment.ProcessorCount,
        GetSystemMetrics(SmCxScreen),
        GetSystemMetrics(SmCyScreen),
        TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds,
        Version);

    private static int ActiveMonitorIndex(MonitorDto[] monitors)
    {
        var cursor = Cursor.Position;
        for (var index = 0; index < monitors.Length; index++)
        {
            var monitor = monitors[index];
            if (new Rectangle(monitor.X, monitor.Y, monitor.Width, monitor.Height).Contains(cursor))
            {
                return index;
            }
        }

        return 0;
    }

    private static object ShowMessage(Message request)
    {
        var payload = request.As<MessageRequest>() ?? throw new InvalidDataException("Invalid message payload");
        var text = payload.Text ?? "";
        var title = string.IsNullOrWhiteSpace(payload.Title) ? "Message from the administrator" : payload.Title;
        _ = Task.Run(() => MessageBox.Show(text, title, MessageBoxButtons.OK, MessageBoxIcon.Information));
        return new { };
    }

    /// <summary>Shows (or updates) the chat window and displays the operator's line.</summary>
    private object ShowChat(Message request)
    {
        var line = request.As<ChatLineDto>() ?? throw new InvalidDataException("Invalid chat payload");
        if (_chat is null)
        {
            _chat = new ChatWindow(
                "Chat with the administrator",
                text => _ = SendChatEventAsync(Commands.ChatReply, new ChatLineDto(Environment.UserName, text, DateTime.Now.ToString("HH:mm:ss"))),
                () =>
                {
                    _ = SendChatEventAsync(Commands.ChatClosed, null);
                    _chat = null;
                });
        }

        _chat.Append(line);
        _chat.FocusWindow();
        return new { };
    }

    private object CloseChat()
    {
        _chat?.CloseFromRemote();
        _chat = null;
        return new { };
    }

    /// <summary>Opens (or refreshes) the animated clock used for the visual latency test.</summary>
    private object ShowLatencyClock()
    {
        _clock?.Dispose();
        _clock = new LatencyClockWindow();
        return new { };
    }

    private object CloseLatencyClock()
    {
        _clock?.Dispose();
        _clock = null;
        return new { };
    }

    /// <summary>Sends an event to the server (chat replies, chat closed).</summary>
    private async Task SendChatEventAsync(string command, ChatLineDto? line)
    {
        try
        {
            await _channel.WriteJsonAsync(Messages.Event(command, line), _cts.Token);
        }
        catch
        {
            // The connection is gone: nothing left to notify.
        }
    }

    /// <summary>Repoints the agent to another server; the previous endpoints stay as fallback.</summary>
    private object ReconnectAgent(Message request)
    {
        var payload = request.As<ReconnectRequest>() ?? throw new InvalidDataException("Invalid reconnect payload");
        var target = payload.Host.Trim();
        if (target.Length == 0
            || (!target.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
                && !target.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
                && !AgentConfig.TryParseEndpoint(target, out _, out _)))
        {
            throw new ArgumentException($"Invalid server endpoint '{payload.Host}'.");
        }

        var previous = _config.GetEndpoints()
            .Select(endpoint => endpoint.Host.StartsWith("ws", StringComparison.OrdinalIgnoreCase)
                ? endpoint.Host
                : $"{endpoint.Host}:{endpoint.Port}")
            .Where(entry => !string.Equals(entry, target, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        _config.Hosts = new[] { target }.Concat(previous).ToArray();
        _config.Save();

        // Let the response reach the server before the connection goes away.
        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            _cts.Cancel();
        });
        return new ReconnectDto(_config.Hosts);
    }

    private static object GetClipboard()
    {
        var (text, image) = ClipboardTools.Get();
        return new ClipboardDto(text, image);
    }

    private static object SetClipboard(Message request)    {
        var payload = request.As<ClipboardSetRequest>() ?? throw new InvalidDataException("Invalid clipboard payload");
        ClipboardTools.Set(payload.Text, payload.Image);
        return new { };
    }

    private static object PowerAction(Message request)
    {
        var payload = request.As<PowerRequest>() ?? throw new InvalidDataException("Invalid power payload");
        var seconds = Math.Clamp(payload.DelaySeconds, 0, 86400);
        switch (payload.Action)
        {
            case "lock":
                RunProcess("rundll32.exe", "user32.dll,LockWorkStation");
                return new { };

            case "sleep":
                RunProcess("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0");
                return new { };

            case "hibernate":
                RunProcess("shutdown.exe", "/h");
                return new { };

            case "cancel":
                if (!NativePower.AbortShutdown())
                {
                    throw new InvalidOperationException("No shutdown is pending.");
                }

                return new { };

            case "logoff":
                NativePower.LogOff();
                return new { };

            case "shutdown":
            case "restart":
                var reboot = payload.Action == "restart";
                if (seconds == 0)
                {
                    // Short delay so the response reaches the server before the machine goes down.
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(2000);
                        try
                        {
                            NativePower.Shutdown(reboot, 0);
                        }
                        catch
                        {
                            // Nobody is left to report to once the reply was sent.
                        }
                    });
                }
                else
                {
                    NativePower.Shutdown(reboot, (uint)seconds);
                }

                return new { };

            default:
                throw new ArgumentException($"Unknown power action '{payload.Action}'");
        }
    }

    private static void RunProcess(string fileName, string arguments) =>
        Process.Start(new ProcessStartInfo(fileName, arguments) { CreateNoWindow = true, UseShellExecute = false });

    // ---------------------------------------------------------------- screen / input

    private object StartScreen(Message request)
    {
        var options = request.As<ScreenStartRequest>() ?? new ScreenStartRequest(0, 1600, 55, 10);
        var monitor = options.Width > 0
            ? new MonitorDto(0, "Region", options.X, options.Y, options.Width, options.Height, false)
            : HardwareInfo.GetMonitor(options.Monitor);
        _screen?.Dispose();
        _activeMonitor = monitor;
        _screen = new ScreenStreamer(this, monitor, options.MaxWidth, options.Quality, options.Fps, options.MaxKbps, options.Codec);
        _consent?.Dispose();
        _consent = new ConsentBanner("Remote administration session in progress");
        return _screen.Info;
    }

    private object StopScreen()
    {
        _screen?.Dispose();
        _screen = null;
        _activeMonitor = null;
        _consent?.Dispose();
        _consent = null;
        return new { };
    }

    private object RequestScreenKeyframe()
    {
        _screen?.RequestKeyframe();
        return new { };
    }

    // ---------------------------------------------------------------- audio

    private object StartAudio(Message request)
    {
        var payload = request.As<AudioStartRequest>() ?? new AudioStartRequest(false, false);
        _audio?.Dispose();
        _audio = new AudioStreamer(this);
        var (system, microphone, codec, systemChannels, microphoneChannels) = _audio.Configure(payload.System, payload.Microphone, payload.Codec, payload.SystemDevice, payload.MicrophoneDevice, payload.GateThreshold);
        return new AudioFormatDto(AudioStreamer.SampleRate, AudioStreamer.BitsPerSample, systemChannels, system, microphone, codec, microphoneChannels);
    }

    private object StopAudio()
    {
        _audio?.Dispose();
        _audio = null;
        return new { };
    }

    public Task SendAudioFrameAsync(int channel, byte[] data, CancellationToken cancellationToken) =>
        _channel.WriteBinaryAsync(channel, data, cancellationToken);

    /// <summary>Sends an event (no reply expected) to the server, e.g. the high-frequency cursor.</summary>
    public Task SendEventAsync(string command, object? payload = null) =>
        _channel.WriteJsonAsync(Messages.Event(command, payload), _cts.Token);

    // ---------------------------------------------------------------- media

    private object PlayMedia(Message request)
    {
        var payload = request.As<MediaPlayRequest>() ?? throw new InvalidDataException("Invalid media payload");
        _media ??= new MediaPlayerHost();
        return _media.Play(payload.Path);
    }

    private object StopMedia()
    {
        _media?.Stop();
        return new { };
    }

    // ---------------------------------------------------------------- socks relay

    /// <summary>Dials a remote host for the dashboard's SOCKS5 proxy and relays bytes on the channel.</summary>
    private object ConnectSocks(Message request)
    {
        var payload = request.As<SocksConnectRequest>() ?? throw new InvalidDataException("Invalid socks payload");
        var tcp = new TcpClient();
        tcp.ConnectAsync(payload.Host, payload.Port, _cts.Token).GetAwaiter().GetResult();
        var stream = tcp.GetStream();

        lock (_handlerLock)
        {
            _binaryHandlers[payload.Channel] = data =>
            {
                if (data is null || data.Length == 0)
                {
                    lock (_handlerLock)
                    {
                        _binaryHandlers.Remove(payload.Channel);
                    }

                    try
                    {
                        tcp.Close();
                    }
                    catch
                    {
                        // Already closed.
                    }

                    return;
                }

                try
                {
                    stream.Write(data, 0, data.Length);
                }
                catch
                {
                    tcp.Close();
                }
            };
        }
        _ = Task.Run(async () =>
        {
            var buffer = new byte[16 * 1024];
            try
            {
                int read;
                while ((read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false)) > 0)
                {
                    await _channel.WriteBinaryAsync(payload.Channel, buffer.AsMemory(0, read), _cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Socket closed.
            }
            finally
            {
                lock (_handlerLock)
                {
                    _binaryHandlers.Remove(payload.Channel);
                }

                try
                {
                    await _channel.WriteBinaryAsync(payload.Channel, ReadOnlyMemory<byte>.Empty, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Connection already gone.
                }

                tcp.Dispose();
            }
        });

        return new { };
    }

    // ---------------------------------------------------------------- self update

    /// <summary>Receives a new agent executable on a binary channel, then swaps it in and restarts.</summary>
    private async Task PrepareUpdateAsync(Message request)
    {
        var payload = request.As<UpdateRequest>() ?? throw new InvalidDataException("Invalid update payload");
        var pendingHash = payload.Hash ?? "";
        var updatePath = Path.Combine(Path.GetTempPath(), $"argus-update-{Guid.NewGuid():N}.exe");
        var stream = new FileStream(updatePath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);

        lock (_handlerLock)
        {
            _binaryHandlers[payload.Channel] = data =>
            {
                if (data is null || data.Length == 0)
                {
                    lock (_handlerLock)
                    {
                        _binaryHandlers.Remove(payload.Channel);
                    }

                    try
                    {
                        stream.Dispose();
                        if (LooksLikeExecutable(updatePath) && HashMatches(updatePath, pendingHash))
                        {
                            if (!string.IsNullOrEmpty(pendingHash))
                            {
                                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "agent.sha256"), pendingHash);
                            }

                            LaunchUpdater(updatePath);
                        }
                        else
                        {
                            File.Delete(updatePath);
                        }
                    }
                    catch
                    {
                        // Keep the current agent if the update cannot be applied.
                    }

                    return;
                }

                try
                {
                    stream.Write(data, 0, data.Length);
                }
                catch
                {
                    // Disk error: the handler is cleaned up on the end frame.
                }
            };
        }

        lock (_resources)
        {
            _resources.Add(stream);
        }

        await _channel.WriteJsonAsync(Messages.Response(request.Id, new { }), _cts.Token);
    }

    private static bool LooksLikeExecutable(string path)
    {
        try
        {
            if (new FileInfo(path).Length < 1024 * 1024)
            {
                return false;
            }

            using var stream = File.OpenRead(path);
            return stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
        }
        catch
        {
            return false;
        }
    }

    private static bool HashMatches(string path, string expected)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return true; // older server without a hash
        }

        try
        {
            using var stream = File.OpenRead(path);
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Detached cmd that replaces the running exe (old one kept as *.previous) and restarts the keepalive.</summary>
    private static void LaunchUpdater(string updatePath)
    {
        var folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var exe = Environment.ProcessPath ?? Path.Combine(folder, "RemoteAdmin.Client.exe");
        var exeName = Path.GetFileName(exe);
        StopKeepAlive();
        var command =
            "ping -n 4 127.0.0.1 >nul & " +
            $"move /y \"{exe}\" \"{folder}\\{exeName}.previous\" & " +
            $"taskkill /PID {Environment.ProcessId} /F & " +
            $"move /y \"{updatePath}\" \"{exe}\" & " +
            $"if exist \"{folder}\\keepalive.vbs\" start \"\" wscript.exe \"{folder}\\keepalive.vbs\"";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c " + command)
        {
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    /// <summary>Stops keepalive.vbs processes so they do not restart the old agent during the swap.</summary>
    private static void StopKeepAlive()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'wscript.exe'");
            foreach (System.Management.ManagementObject process in searcher.Get())
            {
                using (process)
                {
                    var commandLine = process["CommandLine"]?.ToString() ?? "";
                    if (commandLine.Contains("keepalive.vbs", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            process.InvokeMethod("Terminate", null);
                        }
                        catch
                        {
                            // Already gone.
                        }
                    }
                }
            }
        }
        catch
        {
            // Keepalive is best effort.
        }
    }

    // ---------------------------------------------------------------- uninstall
    /// <summary>
    /// Schedules the removal of the agent on this machine: the shipped uninstall script stops
    /// the keepalive, removes autostart and deletes the installation folder.
    /// </summary>
    private static object UninstallSelf()
    {
        var folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var uninstallScript = Path.Combine(folder, "uninstall-client.vbs");

        // Detached, delayed command so this response reaches the server before the agent dies.
        // The fallback kills only THIS process (other agents may share the executable name).
        var command = File.Exists(uninstallScript)
            ? $"ping -n 5 127.0.0.1 >nul & cscript //nologo \"{uninstallScript}\""
            : $"ping -n 5 127.0.0.1 >nul & taskkill /PID {Environment.ProcessId} /F & rmdir /s /q \"{folder}\"";

        Process.Start(new ProcessStartInfo("cmd.exe", "/c " + command)
        {
            CreateNoWindow = true,
            UseShellExecute = false
        });
        return new { };
    }

    private object HandleMouse(Message request)
    {
        var payload = request.As<MouseInputRequest>() ?? throw new InvalidDataException("Invalid mouse payload");
        switch (payload.Action)
        {
            case "move":
                MoveMouse(payload.X, payload.Y);
                break;
            case "down":
                InputSender.MouseButton(payload.Button ?? "left", true);
                break;
            case "up":
                InputSender.MouseButton(payload.Button ?? "left", false);
                break;
            case "wheel":
                InputSender.Wheel(payload.Delta);
                break;
            default:
                throw new ArgumentException($"Unknown mouse action '{payload.Action}'");
        }

        return new { };
    }

    private void MoveMouse(double x, double y)
    {
        var monitors = HardwareInfo.GetMonitors();
        var monitor = _activeMonitor ?? monitors.FirstOrDefault(candidate => candidate.Primary) ?? monitors[0];
        InputSender.MoveMouse(
            x,
            y,
            new Rectangle(monitor.X, monitor.Y, monitor.Width, monitor.Height),
            SystemInformation.VirtualScreen);
    }

    private object HandleTouch(Message request)
    {
        var payload = request.As<TouchInputRequest>() ?? throw new InvalidDataException("Invalid touch payload");
        var monitors = HardwareInfo.GetMonitors();
        var monitor = _activeMonitor ?? monitors.FirstOrDefault(candidate => candidate.Primary) ?? monitors[0];
        var x = monitor.X + (int)(Math.Clamp(payload.X, 0, 1) * monitor.Width);
        var y = monitor.Y + (int)(Math.Clamp(payload.Y, 0, 1) * monitor.Height);
        InputSender.Touch(x, y, payload.Action);
        return new { };
    }

    /// <summary>Asks the user in front of the target machine to accept remote control.</summary>
    private object RequestConsent()
    {
        if (_config.AutoConsentControl)
        {
            // Unattended mode: the operator already owns the machine, no prompt on the target.
            return new ConsentResultDto(true);
        }

        var answer = Task.Run(() => MessageBox.Show(
            "An administrator is asking for remote control of this computer.\n\nAllow mouse and keyboard control?",
            "Argus - remote control request",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2));
        if (!answer.Wait(TimeSpan.FromSeconds(90)))
        {
            return new ConsentResultDto(false);
        }

        return new ConsentResultDto(answer.Result == DialogResult.Yes);
    }

    /// <summary>Mirrors the dashboard's control state on the consent banner.</summary>
    private object UpdateControlState(Message request)
    {
        var payload = request.As<ControlStateRequest>() ?? throw new InvalidDataException("Invalid control payload");
        _consent?.Update(payload.Active
            ? "Remote administration session - an administrator has mouse/keyboard control"
            : "Remote administration session in progress");
        return new { };
    }

    private static object HandleKey(Message request)    {        var payload = request.As<KeyInputRequest>() ?? throw new InvalidDataException("Invalid key payload");
        InputSender.Key(payload.Vk, payload.Down);
        return new { };
    }

    private static object HandleText(Message request)
    {
        var payload = request.As<TextInputRequest>() ?? throw new InvalidDataException("Invalid text payload");
        InputSender.Text(payload.Text);
        return new { };
    }

    public async Task SendScreenFrameAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        await _channel.WriteBinaryAsync(Commands.ScreenChannel, jpeg, cancellationToken);
    }

    // ---------------------------------------------------------------- files

    private static string GetPath(Message request) =>
        request.As<PathRequest>()?.Path ?? throw new InvalidDataException("Invalid path payload");

    private static object DeleteFile(Message request)
    {
        var payload = request.As<DeleteRequest>() ?? throw new InvalidDataException("Invalid delete payload");
        FileTools.Delete(payload.Path, payload.Permanent);
        return new { };
    }

    private static object ExtractArchive(Message request)
    {
        var payload = request.As<ExtractRequest>() ?? throw new InvalidDataException("Invalid extract payload");
        FileTools.Extract(payload.Path, payload.Destination);
        return new { };
    }

    private static object AttributesAction(Message request)
    {
        var payload = request.As<AttributesRequest>() ?? throw new InvalidDataException("Invalid attributes payload");
        FileTools.SetAttributes(payload.Path, payload.Attributes);
        return new { };
    }

    private static object TouchAction(Message request)
    {
        var payload = request.As<TouchRequest>() ?? throw new InvalidDataException("Invalid touch payload");
        FileTools.Touch(payload.Path, payload.Modified);
        return new { };
    }

    private static object ConcatAction(Message request)
    {
        var payload = request.As<ConcatRequest>() ?? throw new InvalidDataException("Invalid concat payload");
        FileTools.Concat(payload.Paths, payload.Output);
        return new { };
    }

    private static object SplitAction(Message request)
    {
        var payload = request.As<SplitRequest>() ?? throw new InvalidDataException("Invalid split payload");
        return FileTools.Split(payload.Path, payload.PartSizeMb);
    }

    private static object ReplaceAction(Message request)
    {
        var payload = request.As<ReplaceRequest>() ?? throw new InvalidDataException("Invalid replace payload");
        return FileTools.ReplaceInFiles(payload.Paths, payload.Search, payload.Replacement);
    }

    private static object LockingProcesses(Message request)
    {
        var path = GetPath(request);
        return new FileLockListDto(path, FileLockTools.WhoLocks(path));
    }

    private static object HashFile(Message request)
    {
        var payload = request.As<HashRequest>() ?? throw new InvalidDataException("Invalid hash payload");
        return FileTools.Hash(payload.Path, payload.Algorithm);
    }

    private static object GrepFiles(Message request)
    {
        var payload = request.As<GrepRequest>() ?? throw new InvalidDataException("Invalid grep payload");
        return FileTools.Grep(payload.Path, payload.Pattern, payload.MaxResults);
    }

    private static object MakeDirectory(Message request)
    {
        FileTools.MakeDirectory(GetPath(request));
        return new { };
    }

    private static object RenamePath(Message request)
    {
        var payload = request.As<RenameRequest>() ?? throw new InvalidDataException("Invalid rename payload");
        FileTools.Rename(payload.Path, payload.NewPath);
        return new { };
    }

    private static object CopyPath(Message request)
    {
        var payload = request.As<CopyRequest>() ?? throw new InvalidDataException("Invalid copy payload");
        FileTools.Copy(payload.Path, payload.NewPath, payload.Overwrite, payload.PreserveMetadata);
        return new { };
    }

    private static object SearchFiles(Message request)
    {
        var payload = request.As<SearchRequest>() ?? throw new InvalidDataException("Invalid search payload");
        return FileTools.Search(payload.Path, payload.Pattern, payload.MaxResults, payload.MinSize, payload.ModifiedWithinDays, payload.Attributes);
    }

    private static object SignatureSearch(Message request)
    {
        var payload = request.As<SignatureSearchRequest>() ?? throw new InvalidDataException("Invalid signature search payload");
        return FileTools.SignatureSearch(payload.Path, payload.Signature, payload.MaxResults);
    }

    private static object CompareFiles(Message request)
    {
        var payload = request.As<CompareRequest>() ?? throw new InvalidDataException("Invalid compare payload");
        return FileTools.Compare(payload.Path, payload.OtherPath);
    }

    private async Task DownloadAsync(Message request)
    {
        var payload = request.As<DownloadRequest>() ?? throw new InvalidDataException("Invalid download payload");
        await StreamFileAsync(payload.Path, request.Id, payload.Channel, payload.Compress, payload.Offset, payload.Length);
    }

    private async Task DownloadZipAsync(Message request)
    {
        var payload = request.As<DownloadRequest>() ?? throw new InvalidDataException("Invalid download payload");
        if (!Directory.Exists(payload.Path))
        {
            throw new DirectoryNotFoundException($"Directory not found: {payload.Path}");
        }

        var temporary = Path.Combine(Path.GetTempPath(), $"RemoteAdmin-{Guid.NewGuid():N}.zip");
        try
        {
            ZipFile.CreateFromDirectory(payload.Path, temporary, CompressionLevel.Fastest, true);
            await StreamFileAsync(temporary, request.Id, payload.Channel);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch
            {
                // Temp file cleanup is best effort.
            }
        }
    }

    private async Task StreamFileAsync(string path, string requestId, int channel, bool compress = false, long offset = 0, long length = 0)
    {
        Stream stream;
        ZipArchive? archive = null;
        string name;
        long size;
        if (FileTools.TrySplitArchivePath(path, out var archivePath, out var entryPrefix) && entryPrefix.Length > 0)
        {
            // Entry inside a zip: stream it directly (the archive stays open meanwhile).
            archive = ZipFile.OpenRead(archivePath);
            var entry = FileTools.FindArchiveEntry(archive, entryPrefix)
                        ?? throw new FileNotFoundException($"Archive entry not found: '{entryPrefix}' in {archivePath}");
            stream = entry.Open();
            name = Path.GetFileName(entry.FullName);
            size = entry.Length;
        }
        else
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                throw new FileNotFoundException($"File not found: {path}");
            }

            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.Asynchronous);
            name = file.Name;
            size = file.Length;
        }

        try
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _transferCancels[channel] = cancel;
            var token = cancel.Token;

            // Optional range (HTTP streaming: skip the start, cap the length).
            offset = Math.Clamp(offset, 0, size);
            if (offset > 0)
            {
                if (stream.CanSeek)
                {
                    stream.Seek(offset, SeekOrigin.Begin);
                }
                else
                {
                    var skipped = 0L;
                    var skipBuffer = new byte[64 * 1024];
                    while (skipped < offset)
                    {
                        var read = await stream.ReadAsync(
                            skipBuffer.AsMemory(0, (int)Math.Min(skipBuffer.Length, offset - skipped)),
                            token);
                        if (read == 0)
                        {
                            break;
                        }

                        skipped += read;
                    }
                }
            }

            var remaining = length > 0 ? Math.Min(length, size - offset) : size - offset;
            await _channel.WriteJsonAsync(Messages.Response(requestId, new FileStreamDto(name, remaining)), CancellationToken.None);

            var buffer = new byte[64 * 1024];
            while (remaining > 0)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
                if (read == 0)
                {
                    break;
                }

                remaining -= read;
                var chunk = compress ? TransferCompression.Compress(buffer[..read]) : buffer[..read];
                // Never cancel a TLS write midway: it would corrupt the record stream.
                await _channel.WriteBinaryAsync(channel, chunk, CancellationToken.None);
            }
        }
        finally
        {
            _transferCancels.TryRemove(channel, out _);
            await stream.DisposeAsync();
            archive?.Dispose();
            try
            {
                await _channel.WriteBinaryAsync(channel, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
            }
            catch
            {
                // Connection closed mid-transfer.
            }
        }
    }

    /// <summary>Stops one file stream (fs.cancel): the download loop ends at the next chunk.</summary>
    private object CancelTransfer(Message request)
    {
        var payload = request.As<ChannelRequest>() ?? throw new InvalidDataException("Invalid cancel payload");
        if (_transferCancels.TryRemove(payload.Channel, out var source))
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The stream just ended.
            }
        }

        return new { };
    }

    private static object ReadText(Message request)
    {
        var payload = request.As<ReadTextRequest>() ?? throw new InvalidDataException("Invalid read payload");
        return FileTools.ReadText(payload.Path, payload.MaxBytes, payload.Offset);
    }

    private static object WriteText(Message request)
    {
        var payload = request.As<WriteTextRequest>() ?? throw new InvalidDataException("Invalid write payload");
        FileTools.WriteText(payload.Path, payload.Text);
        return new { };
    }

    private async Task PrepareUploadAsync(Message request)
    {
        var payload = request.As<UploadRequest>() ?? throw new InvalidDataException("Invalid upload payload");
        var stream = new FileStream(
            payload.Path,
            payload.Offset > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.Asynchronous);
        lock (_handlerLock)
        {
            _binaryHandlers[payload.Channel] = data =>
            {
                if (data is null)
                {
                    lock (_handlerLock)
                    {
                        _binaryHandlers.Remove(payload.Channel);
                    }

                    stream.Dispose();
                    return;
                }

                try
                {
                    var chunk = payload.Compress ? TransferCompression.Decompress(data) : data;
                    stream.Write(chunk, 0, chunk.Length);
                }
                catch
                {
                    lock (_handlerLock)
                    {
                        _binaryHandlers.Remove(payload.Channel);
                    }

                    stream.Dispose();
                }
            };
        }

        lock (_resources)
        {
            _resources.Add(stream);
        }

        await _channel.WriteJsonAsync(Messages.Response(request.Id, new { }), _cts.Token);
    }

    // ---------------------------------------------------------------- processes

    private static object KillProcess(Message request)
    {
        var payload = request.As<KillRequest>() ?? throw new InvalidDataException("Invalid kill payload");
        ProcessTools.Kill(payload.Pid, payload.Tree);
        return new { };
    }

    private static object SetPriority(Message request)
    {
        var payload = request.As<PriorityRequest>() ?? throw new InvalidDataException("Invalid priority payload");
        ProcessTools.SetPriority(payload.Pid, payload.Priority);
        return new { };
    }

    private static object ToggleSuspend(Message request, bool suspend)
    {
        var payload = request.As<PidRequest>() ?? throw new InvalidDataException("Invalid pid payload");
        if (suspend)
        {
            ProcessTools.Suspend(payload.Pid);
        }
        else
        {
            ProcessTools.Resume(payload.Pid);
        }

        return new { };
    }

    private static int PidOf(Message request) =>
        (request.As<PidRequest>() ?? throw new InvalidDataException("Invalid pid payload")).Pid;

    private static object WindowAction(Message request)
    {
        var payload = request.As<WindowActionRequest>() ?? throw new InvalidDataException("Invalid window payload");
        return ProcessTools.Window(payload.Pid, payload.Action);
    }

    private static object AffinityAction(Message request)
    {
        var payload = request.As<AffinityRequest>() ?? throw new InvalidDataException("Invalid affinity payload");
        return ProcessTools.Affinity(payload.Pid, payload.Mask);
    }

    private static object IoPriorityAction(Message request)
    {
        var payload = request.As<IoPriorityRequest>() ?? throw new InvalidDataException("Invalid I/O priority payload");
        ProcessTools.SetIoPriority(payload.Pid, payload.Priority);
        return new { };
    }

    private static object SuspendUserAction(Message request)
    {
        var payload = request.As<SuspendUserRequest>() ?? throw new InvalidDataException("Invalid suspend payload");
        return ProcessTools.SuspendUserProcesses(payload.User, payload.Suspend);
    }

    // ---------------------------------------------------------------- services / startup

    private static object ControlService(Message request)
    {
        var payload = request.As<ServiceControlRequest>() ?? throw new InvalidDataException("Invalid service payload");
        ServiceManager.Control(payload.Name, payload.Action, payload.StartupType);
        return new { };
    }

    private static object ShowServiceDetails(Message request)
    {
        var payload = request.As<ServiceDetailsRequest>() ?? throw new InvalidDataException("Invalid service payload");
        return ServiceManager.Details(payload.Name);
    }

    private static object CreateService(Message request)
    {
        var payload = request.As<ServiceCreateRequest>() ?? throw new InvalidDataException("Invalid service payload");
        ServiceManager.Create(payload.Name, payload.DisplayName, payload.BinaryPath, payload.StartupType);
        return new { };
    }

    private static object DeleteService(Message request)
    {
        var payload = request.As<UserNameRequest>() ?? throw new InvalidDataException("Invalid service payload");
        ServiceManager.Delete(payload.Name);
        return new { };
    }

    private static object DeleteStartup(Message request)
    {
        var payload = request.As<StartupDeleteRequest>() ?? throw new InvalidDataException("Invalid startup payload");
        StartupManager.Delete(payload.Location, payload.Name, payload.Command);
        return new { };
    }

    // ---------------------------------------------------------------- network

    private static object PingHost(Message request)
    {
        var payload = request.As<PingRequest>() ?? throw new InvalidDataException("Invalid ping payload");
        return NetworkTools.Ping(payload.Host, payload.Count);
    }

    private static object ResolveHost(Message request)
    {
        var payload = request.As<HostRequest>() ?? throw new InvalidDataException("Invalid resolve payload");
        return NetworkTools.Resolve(payload.Host);
    }

    private static object TraceHost(Message request)
    {
        var payload = request.As<HostRequest>() ?? throw new InvalidDataException("Invalid trace payload");
        return NetworkTools.Trace(payload.Host);
    }

    private static object TestPort(Message request)
    {
        var payload = request.As<TestPortRequest>() ?? throw new InvalidDataException("Invalid port test payload");
        return NetworkTools.TestPort(payload.Host, payload.Port, payload.TimeoutMs);
    }

    // ---------------------------------------------------------------- shell

    private object StartShell(Message request)
    {
        var payload = request.As<ShellStartRequest>() ?? new ShellStartRequest("cmd");
        var shellType = string.Equals(payload.ShellType, "powershell", StringComparison.OrdinalIgnoreCase)
            ? "powershell"
            : "cmd";
        var id = ++_nextShellId;
        _shells[id] = new ShellSession(id, this, shellType, payload.Environment);
        return new ShellStartDto(id, shellType);
    }

    private object WriteShell(Message request)
    {
        var payload = request.As<ShellWriteRequest>() ?? throw new InvalidDataException("Invalid shell payload");
        if (!_shells.TryGetValue(payload.ShellId, out var shell))
        {
            throw new InvalidOperationException("Shell is not running");
        }

        shell.Write(payload.Line, payload.Raw);
        return new { };
    }

    private object StopShell(Message request)
    {
        var payload = request.As<ShellStopRequest>() ?? throw new InvalidDataException("Invalid shell payload");
        if (_shells.Remove(payload.ShellId, out var shell))
        {
            shell.Dispose();
        }

        return new { };
    }

    public async Task SendShellOutputAsync(int shellId, string text, bool isError)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _channel.WriteJsonAsync(Messages.Event(Commands.ShellOutput, new ShellOutputDto(shellId, text, isError)), _cts.Token);
        }
        catch
        {
            // Connection closed.
        }
    }

    public async Task SendShellExitAsync(int shellId, int exitCode)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _channel.WriteJsonAsync(Messages.Event(Commands.ShellExit, new ShellExitDto(shellId, exitCode)), _cts.Token);
        }
        catch
        {
            // Connection closed.
        }
    }

    // ---------------------------------------------------------------- registry

    private static RegistryKey ResolveKey(RegistryKey baseKey, string path, bool writable) =>
        string.IsNullOrEmpty(path)
            ? baseKey
            : baseKey.OpenSubKey(path, writable)
              ?? throw new DirectoryNotFoundException($"Registry key not found: {baseKey.Name}\\{path}");

    private static object SearchRegistry(Message request)
    {
        var payload = request.As<RegistrySearchRequest>() ?? throw new InvalidDataException("Invalid search payload");
        return RegistryHelper.Search(payload);
    }

    private static object QueryRegistry(Message request)    {
        var payload = request.As<RegistryRequest>() ?? throw new InvalidDataException("Invalid registry payload");
        using var baseKey = RegistryHelper.OpenBase(payload.Hive);
        using var key = ResolveKey(baseKey, payload.Path, false);

        var values = key.GetValueNames()
            .Select(name =>
            {
                var kind = key.GetValueKind(name);
                return new RegistryValueDto(name, kind.ToString(), RegistryHelper.Format(kind, key.GetValue(name)));
            })
            .ToArray();

        return new RegistryKeyDto(
            payload.Path,
            key.GetSubKeyNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
            values);
    }

    private static object WriteRegistry(Message request)
    {
        var payload = request.As<RegistryWriteRequest>() ?? throw new InvalidDataException("Invalid registry payload");
        using var baseKey = RegistryHelper.OpenBase(payload.Hive);
        using var key = string.IsNullOrEmpty(payload.Path)
            ? baseKey
            : baseKey.CreateSubKey(payload.Path, true)
              ?? throw new InvalidOperationException($"Could not open registry key: {payload.Hive}\\{payload.Path}");
        var kind = Enum.TryParse<RegistryValueKind>(payload.Type, out var parsed) ? parsed : RegistryValueKind.String;
        key.SetValue(payload.Name, RegistryHelper.Parse(kind, payload.Data), kind);
        return new { };
    }

    private static object DeleteRegistryValue(Message request)
    {
        var payload = request.As<RegistryValueRequest>() ?? throw new InvalidDataException("Invalid registry payload");
        using var baseKey = RegistryHelper.OpenBase(payload.Hive);
        using var key = ResolveKey(baseKey, payload.Path, true);
        key.DeleteValue(payload.Name, false);
        return new { };
    }

    private static object CreateRegistryKey(Message request)
    {
        var payload = request.As<RegistryRequest>() ?? throw new InvalidDataException("Invalid registry payload");
        using var baseKey = RegistryHelper.OpenBase(payload.Hive);
        using var key = baseKey.CreateSubKey(payload.Path, true);
        return new { };
    }

    private static object DeleteRegistryKey(Message request)
    {
        var payload = request.As<RegistryRequest>() ?? throw new InvalidDataException("Invalid registry payload");
        if (string.IsNullOrEmpty(payload.Path))
        {
            throw new InvalidOperationException("A hive root cannot be deleted");
        }

        using var baseKey = RegistryHelper.OpenBase(payload.Hive);
        baseKey.DeleteSubKeyTree(payload.Path, false);
        return new { };
    }

    // ---------------------------------------------------------------- lifecycle

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();

        _screen?.Dispose();
        _screen = null;
        _consent?.Dispose();
        _consent = null;
        _chat?.Dispose();
        _chat = null;
        _clock?.Dispose();
        _clock = null;
        _audio?.Dispose();
        _audio = null;
        _media?.Dispose();
        _media = null;
        _clientCertificate?.Dispose();
        _clientCertificate = null;

        foreach (var shell in _shells.Values)
        {
            shell.Dispose();
        }

        _shells.Clear();

        lock (_resources)
        {
            foreach (var resource in _resources)
            {
                resource.Dispose();
            }

            _resources.Clear();
        }

        try
        {
            if (_tcp is not null)
            {
                _tcp.Close();
            }
        }
        catch
        {
            // Already closed.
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
