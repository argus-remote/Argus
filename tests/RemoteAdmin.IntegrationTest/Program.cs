using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using RemoteAdmin.Server;
using RemoteAdmin.Shared;
using RemoteAdmin.Shared.MediaFoundation;

namespace RemoteAdmin.IntegrationTest;

/// <summary>
/// Starts the real server listener, launches the real client agent and exercises the protocol.
/// Only read-only or harmless operations are tested: no input injection, no clipboard changes,
/// no service control, no message boxes and no power actions.
/// </summary>
internal static class Program
{
    private static readonly List<string> Failures = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static async Task<int> Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "RemoteAdminTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        var certificate = Certificates.LoadOrCreate(Path.Combine(root, "server.pfx"));
        var fingerprint = Certificates.Fingerprint(certificate);
        var port = GetFreePort();
        var clientExe = FindClientExecutable();
        if (clientExe is null)
        {
            Console.WriteLine("RemoteAdmin.Client.exe was not found. Build the solution first.");
            certificate.Dispose();
            return 1;
        }

        await using var listener = new AgentListener(certificate, _ => true);
        var connected = new TaskCompletionSource<AgentConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.AgentConnected += connection => connected.TrySetResult(connection);
        listener.Start(port);

        using var client = Process.Start(new ProcessStartInfo(
            clientExe,
            $"--server 127.0.0.1:{port} --fingerprint {fingerprint}")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;

        client.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null) Console.WriteLine($"    [client] {eventArgs.Data}");
        };
        client.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null) Console.WriteLine($"    [client:err] {eventArgs.Data}");
        };
        client.BeginOutputReadLine();
        client.BeginErrorReadLine();

        AgentConnection? connection = null;
        try
        {
            connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Console.WriteLine($"Connected: {connection.Hello?.Name} from {connection.RemoteAddress}");
            await RunChecksAsync(connection, root, port, certificate);
            await CheckMtlsAsync(root, clientExe, certificate);
            await CheckWebSocketAsync(clientExe, certificate);
            await CheckSelfUpdateAsync(root, clientExe, certificate);
            await CheckGuestModeAsync(clientExe, certificate);
        }
        catch (Exception exception)
        {
            Failures.Add($"fatal: {exception.Message}");
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }

            try
            {
                if (!client.HasExited) client.Kill(true);
            }
            catch
            {
                // Already gone.
            }

            certificate.Dispose();
            try
            {
                Directory.Delete(root, true);
            }
            catch
            {
                // Temp leftovers are harmless.
            }
        }

        Console.WriteLine();
        if (Failures.Count == 0)
        {
            Console.WriteLine("ALL CHECKS PASSED");
            return 0;
        }

        Console.WriteLine($"{Failures.Count} CHECK(S) FAILED:");
        foreach (var failure in Failures)
        {
            Console.WriteLine("  - " + failure);
        }

        return 1;
    }

    private static async Task RunChecksAsync(AgentConnection connection, string root, int port, X509Certificate2 serverCertificate)
    {
        await CheckAsync("sys.info", async () =>
        {
            var response = await connection.RequestAsync(Commands.SystemInfo);
            var info = response.As<SystemInfoDto>() ?? throw new InvalidOperationException("no payload");
            Assert(info.MachineName.Length > 0, "machine name empty");
            Assert(info.ScreenWidth > 0 && info.ScreenHeight > 0, "screen size invalid");
            Console.WriteLine($"      {info.MachineName} / {info.UserName} / {info.Os} / {info.ScreenWidth}x{info.ScreenHeight}");
        });

        await CheckAsync("sys.hardware", async () =>
        {
            var response = await connection.RequestAsync(Commands.SystemHardware, timeout: TimeSpan.FromSeconds(60));
            var info = response.As<HardwareInfoDto>() ?? throw new InvalidOperationException("no payload");
            Assert(info.CpuName.Length > 0, "cpu name empty");
            Assert(info.ProcessorCount > 0, "processor count invalid");
            Assert(info.RamTotalBytes > 0, "ram size invalid");
            Assert(info.Monitors.Length > 0, "no monitors reported");
            Console.WriteLine($"      {info.CpuName} / {info.RamTotalBytes / (1024 * 1024)} MB RAM / elevated={info.IsElevated}");
        });

        await CheckAsync("sys.ping", async () =>
        {
            await connection.RequestAsync(Commands.SystemPing);
        });

        await CheckAsync("monitors.list", async () =>
        {
            var response = await connection.RequestAsync(Commands.MonitorsList);
            var monitors = response.As<MonitorListDto>() ?? throw new InvalidOperationException("no payload");
            Assert(monitors.Monitors.Length > 0, "no monitors reported");
        });

        await CheckAsync("fs.drives", async () =>
        {
            var response = await connection.RequestAsync(Commands.FileDrives);
            var drives = response.As<DriveListDto>() ?? throw new InvalidOperationException("no payload");
            Assert(drives.Drives.Length > 0, "no drives reported");
        });

        await CheckAsync("fs.list", async () =>
        {
            var response = await connection.RequestAsync(Commands.FileList, new { path = root });
            var listing = response.As<FileListDto>() ?? throw new InvalidOperationException("no payload");
            Assert(listing.Path.Length > 0, "path empty");
        });

        await CheckAsync("fs.mkdir/rename/delete", async () =>
        {
            var directory = Path.Combine(root, "folder");
            await connection.RequestAsync(Commands.FileMkdir, new { path = directory });
            Assert(Directory.Exists(directory), "mkdir failed");

            var file = Path.Combine(root, "to-rename.txt");
            await File.WriteAllTextAsync(file, "x");
            var renamed = Path.Combine(root, "renamed.txt");
            await connection.RequestAsync(Commands.FileRename, new { path = file, newPath = renamed });
            Assert(File.Exists(renamed), "rename failed");

            await connection.RequestAsync(Commands.FileDelete, new { path = directory });
            Assert(!Directory.Exists(directory), "delete failed");
        });

        await CheckAsync("fs.delete (recycle bin)", async () =>
        {
            var file = Path.Combine(root, "trash-me.txt");
            await File.WriteAllTextAsync(file, "x");
            await connection.RequestAsync(Commands.FileDelete, new { path = file, permanent = false });
            Assert(!File.Exists(file), "file still exists after recycle delete");
        });

        await CheckAsync("fs.extract", async () =>
        {
            var source = Path.Combine(root, "extract-src");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "a");
            var archive = Path.Combine(root, "extract.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(source, archive);
            var destination = Path.Combine(root, "extract-dst");
            await connection.RequestAsync(Commands.FileExtract, new { path = archive, destination });
            Assert(File.Exists(Path.Combine(destination, "a.txt")), "extracted file missing");
        });

        await CheckAsync("fs.locks", async () =>
        {
            var file = Path.Combine(root, "locked.bin");
            await File.WriteAllBytesAsync(file, new byte[10]);
            using var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var response = await connection.RequestAsync(Commands.FileLocks, new { path = file }, TimeSpan.FromSeconds(60));
            var locks = response.As<FileLockListDto>() ?? throw new InvalidOperationException("no locks payload");
            Assert(
                locks.Processes.Any(name => name.Contains("RemoteAdmin.IntegrationTest", StringComparison.OrdinalIgnoreCase)),
                $"test process not listed: {string.Join(", ", locks.Processes)}");
        });

        await CheckAsync("fs.acl", async () =>
        {
            var response = await connection.RequestAsync(Commands.FileAcl, new { path = root });
            var acl = response.As<FileAclDto>() ?? throw new InvalidOperationException("no ACL payload");
            Assert(acl.Entries.Length > 0, "no ACL entries");
            Assert(acl.Owner.Length > 0, "no owner");
        });

        await CheckAsync("fs.extract tar.gz", async () =>
        {
            var source = Path.Combine(root, "tar-src");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "b.txt"), "b");
            var archive = Path.Combine(root, "extract.tar.gz");
            await using (var file = File.Create(archive))
            await using (var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest))
            await using (var tar = new System.Formats.Tar.TarWriter(gzip, System.Formats.Tar.TarEntryFormat.Pax))
            {
                tar.WriteEntry(Path.Combine(source, "b.txt"), "b.txt");
            }

            var destination = Path.Combine(root, "tar-dst");
            await connection.RequestAsync(Commands.FileExtract, new { path = archive, destination });
            Assert(File.Exists(Path.Combine(destination, "b.txt")), "tar.gz extracted file missing");
        });

        await CheckAsync("fs.copy/properties/search", async () =>
        {
            var source = Path.Combine(root, "copy-source.txt");
            await File.WriteAllTextAsync(source, "copied content");
            var target = Path.Combine(root, "copy-target.txt");
            await connection.RequestAsync(Commands.FileCopy, new { path = source, newPath = target, overwrite = true });
            Assert(File.Exists(target), "copy failed");

            var response = await connection.RequestAsync(Commands.FileProperties, new { path = target });
            var properties = response.As<FilePropertiesDto>() ?? throw new InvalidOperationException("no payload");
            Assert(properties.Size == new FileInfo(target).Length, "properties size wrong");

            File.WriteAllText(Path.Combine(root, "needle.log"), "x");
            var searchResponse = await connection.RequestAsync(Commands.FileSearch, new { path = root, pattern = "*.log", maxResults = 100 });
            var search = searchResponse.As<FileSearchDto>() ?? throw new InvalidOperationException("no payload");
            Assert(search.Entries.Any(entry => entry.FullPath.EndsWith("needle.log", StringComparison.OrdinalIgnoreCase)), "search did not find the file");
        });

        await CheckAsync("fs.folderSizes", async () =>
        {
            var folder = Path.Combine(root, "sizes");
            Directory.CreateDirectory(Path.Combine(folder, "a"));
            Directory.CreateDirectory(Path.Combine(folder, "b"));
            await File.WriteAllBytesAsync(Path.Combine(folder, "a", "one.bin"), new byte[3000]);
            await File.WriteAllBytesAsync(Path.Combine(folder, "b", "two.bin"), new byte[5000]);
            var response = await connection.RequestAsync(Commands.FileFolderSizes, new { path = folder }, TimeSpan.FromSeconds(60));
            var sizes = response.As<FolderSizesDto>() ?? throw new InvalidOperationException("no sizes payload");
            var a = sizes.Folders.First(entry => entry.Name == "a");
            var b = sizes.Folders.First(entry => entry.Name == "b");
            Assert(a.Size == 3000 && b.Size == 5000, $"wrong folder sizes: a={a.Size} b={b.Size}");
        });

        await CheckAsync("fs.text/zip", async () =>
        {
            var file = Path.Combine(root, "text.txt");
            await connection.RequestAsync(Commands.FileWriteText, new { path = file, text = "héllo text" });
            var readResponse = await connection.RequestAsync(Commands.FileReadText, new { path = file, maxBytes = 1024 });
            var read = readResponse.As<TextFileDto>() ?? throw new InvalidOperationException("no payload");
            Assert(!read.IsBinary && read.Text == "héllo text", "text roundtrip failed");

            var folder = Path.Combine(root, "zipfolder");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "a");
            using var memory = new MemoryStream();
            var channel = connection.AllocateChannel();
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.RegisterChannel(
                channel,
                data => memory.Write(data, 0, data.Length),
                () => finished.TrySetResult(true));
            await connection.RequestAsync(Commands.FileDownloadZip, new { path = folder, channel });
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var bytes = memory.ToArray();
            Assert(bytes.Length > 2 && bytes[0] == 0x50 && bytes[1] == 0x4B, "zip download failed");
        });

        await CheckAsync("fs.readText paging", async () =>
        {
            var file = Path.Combine(root, "paging.txt");
            await File.WriteAllTextAsync(file, new string('A', 5000));
            var first = (await connection.RequestAsync(Commands.FileReadText, new { path = file, maxBytes = 2000, offset = 0 })).As<TextFileDto>()!;
            var second = (await connection.RequestAsync(Commands.FileReadText, new { path = file, maxBytes = 2000, offset = 2000 })).As<TextFileDto>()!;
            var last = (await connection.RequestAsync(Commands.FileReadText, new { path = file, maxBytes = 2000, offset = 4000 })).As<TextFileDto>()!;
            Assert(first.Text.Length == 2000 && first.Truncated, "first page wrong");
            Assert(second.Text.Length == 2000 && second.Truncated, "second page wrong");
            Assert(last.Text.Length == 1000 && !last.Truncated, "last page wrong");
        });

        await CheckAsync("fs.grep", async () =>
        {
            var folder = Path.Combine(root, "grep");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "hello\nneedle here\nbye");
            await File.WriteAllTextAsync(Path.Combine(folder, "b.txt"), "nothing");
            var response = await connection.RequestAsync(Commands.FileGrep, new { path = folder, pattern = "needle", maxResults = 10 });
            var result = response.As<GrepResultDto>() ?? throw new InvalidOperationException("no grep payload");
            Assert(result.Matches.Length == 1 && result.Matches[0].Line == 2, $"unexpected matches: {result.Matches.Length}");
        });

        await CheckAsync("fs.hash", async () =>
        {
            var file = Path.Combine(root, "hash.txt");
            await File.WriteAllTextAsync(file, "hash me");
            var response = await connection.RequestAsync(Commands.FileHash, new { path = file });
            var result = response.As<HashResultDto>() ?? throw new InvalidOperationException("no payload");
            Assert(result.Algorithm == "SHA-256" && result.Hash.Length == 64, "invalid hash");
        });

        await CheckAsync("proc.list", async () =>
        {
            var response = await connection.RequestAsync(Commands.ProcessList, timeout: TimeSpan.FromSeconds(60));
            var processes = response.As<ProcessListDto>() ?? throw new InvalidOperationException("no payload");
            Assert(processes.Processes.Length > 0, "no processes reported");
            Assert(processes.Processes.Any(process => process.Path.Length > 0), "no process paths reported");
        });

        await CheckAsync("services.list", async () =>
        {
            var response = await connection.RequestAsync(Commands.ServicesList, timeout: TimeSpan.FromSeconds(180));
            var services = response.As<ServiceListDto>() ?? throw new InvalidOperationException("no payload");
            Assert(services.Services.Length > 0, "no services reported");
            Assert(services.Services.Any(service => service.StartupType != "Unknown"), "no startup types resolved");
        });

        await CheckAsync("services.details", async () =>
        {
            var listResponse = await connection.RequestAsync(Commands.ServicesList, timeout: TimeSpan.FromSeconds(180));
            var list = listResponse.As<ServiceListDto>() ?? throw new InvalidOperationException("no service payload");
            var first = list.Services.FirstOrDefault(service => service.Status.Length > 0) ?? list.Services[0];
            var detailsResponse = await connection.RequestAsync(Commands.ServicesDetails, new { name = first.Name }, TimeSpan.FromSeconds(60));
            var details = detailsResponse.As<ServiceDetailsDto>() ?? throw new InvalidOperationException("no details payload");
            Assert(details.Name == first.Name, "details name mismatch");
        });

        await CheckAsync("startup.list", async () =>
        {
            var response = await connection.RequestAsync(Commands.StartupList);
            _ = response.As<StartupListDto>() ?? throw new InvalidOperationException("no payload");
        });

        await CheckAsync("net.connections/ping/resolve", async () =>
        {
            var connectionsResponse = await connection.RequestAsync(Commands.NetworkConnections, timeout: TimeSpan.FromSeconds(60));
            _ = connectionsResponse.As<NetworkConnectionListDto>() ?? throw new InvalidOperationException("no connections payload");

            var pingResponse = await connection.RequestAsync(Commands.NetworkPing, new { host = "127.0.0.1", count = 1 }, TimeSpan.FromSeconds(60));
            var ping = pingResponse.As<PingResultDto>() ?? throw new InvalidOperationException("no ping payload");
            Assert(ping.Output.Length > 0, "ping produced no output");

            var resolveResponse = await connection.RequestAsync(Commands.NetworkResolve, new { host = "localhost" });
            var resolve = resolveResponse.As<ResolveResultDto>() ?? throw new InvalidOperationException("no resolve payload");
            Assert(resolve.Addresses.Length > 0, "resolve produced no addresses");
        });

        await CheckAsync("net.testPort/trace", async () =>
        {
            var portResponse = await connection.RequestAsync(
                Commands.NetworkTestPort,
                new { host = "127.0.0.1", port, timeoutMs = 3000 },
                TimeSpan.FromSeconds(30));
            var portResult = portResponse.As<PortTestDto>() ?? throw new InvalidOperationException("no port payload");
            Assert(portResult.Reachable, $"listener port not reachable: {portResult.Error}");

            var traceResponse = await connection.RequestAsync(Commands.NetworkTrace, new { host = "127.0.0.1" }, TimeSpan.FromSeconds(120));
            var trace = traceResponse.As<PingResultDto>() ?? throw new InvalidOperationException("no trace payload");
            Assert(trace.Output.Length > 0, "trace produced no output");
        });

        await CheckAsync("sys.environment/sessions", async () =>
        {
            var environmentResponse = await connection.RequestAsync(Commands.SystemEnvironment);
            var environment = environmentResponse.As<EnvironmentDto>() ?? throw new InvalidOperationException("no environment payload");
            Assert(environment.Variables.Any(variable =>
                variable.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase)), "PATH missing");

            var sessionsResponse = await connection.RequestAsync(Commands.SystemSessions, timeout: TimeSpan.FromSeconds(30));
            var sessions = sessionsResponse.As<SessionListDto>() ?? throw new InvalidOperationException("no sessions payload");
            Assert(sessions.Sessions.Length > 0, "no sessions");
        });

        await CheckAsync("reg.query", async () =>
        {
            var response = await connection.RequestAsync(Commands.RegistryQuery, new { hive = "HKEY_CURRENT_USER", path = "Software" });
            _ = response.As<RegistryKeyDto>() ?? throw new InvalidOperationException("no payload");

            var rootResponse = await connection.RequestAsync(Commands.RegistryQuery, new { hive = "HKEY_CURRENT_USER", path = "" });
            _ = rootResponse.As<RegistryKeyDto>() ?? throw new InvalidOperationException("no root payload");
        });

        await CheckAsync("reg.write/delete", async () =>
        {
            const string path = @"Software\RemoteAdminIntegrationTest";
            await connection.RequestAsync(Commands.RegistryCreateKey, new { hive = "HKEY_CURRENT_USER", path });
            await connection.RequestAsync(Commands.RegistryWrite, new
            {
                hive = "HKEY_CURRENT_USER",
                path,
                name = "Check",
                type = "REG_DWORD",
                data = "42"
            });

            var query = await connection.RequestAsync(Commands.RegistryQuery, new { hive = "HKEY_CURRENT_USER", path });
            var key = query.As<RegistryKeyDto>() ?? throw new InvalidOperationException("no payload");
            Assert(key.Values.Any(value => value.Name == "Check" && value.Data == "42"), "written value not found");

            await connection.RequestAsync(Commands.RegistryDeleteValue, new { hive = "HKEY_CURRENT_USER", path, name = "Check" });
            await connection.RequestAsync(Commands.RegistryDeleteKey, new { hive = "HKEY_CURRENT_USER", path });
        });

        await CheckAsync("shell (cmd)", async () =>
        {
            var output = new StringBuilder();
            connection.EventReceived += message =>
            {
                if (message.Command != Commands.ShellOutput) return;
                var shellOutput = message.As<ShellOutputDto>();
                if (shellOutput is null) return;
                lock (output) output.Append(shellOutput.Text);
            };

            var response = await connection.RequestAsync(Commands.ShellStart, new { shellType = "cmd" });
            var started = response.As<ShellStartDto>() ?? throw new InvalidOperationException("no payload");
            Assert(started.ShellType == "cmd", "wrong shell type");
            await connection.RequestAsync(Commands.ShellWrite, new { shellId = started.ShellId, line = "echo remote-admin-shell-test" });
            await WaitForTextAsync(output, "remote-admin-shell-test");
            await connection.RequestAsync(Commands.ShellStop, new { shellId = started.ShellId });
        });

        await CheckAsync("shell (powershell)", async () =>
        {
            var output = new StringBuilder();
            connection.EventReceived += message =>
            {
                if (message.Command != Commands.ShellOutput) return;
                var shellOutput = message.As<ShellOutputDto>();
                if (shellOutput is null) return;
                lock (output) output.Append(shellOutput.Text);
            };

            var response = await connection.RequestAsync(Commands.ShellStart, new { shellType = "powershell" });
            var started = response.As<ShellStartDto>() ?? throw new InvalidOperationException("no payload");
            Assert(started.ShellType == "powershell", "wrong shell type");
            await connection.RequestAsync(Commands.ShellWrite, new { shellId = started.ShellId, line = "Write-Output powershell-test" });
            await WaitForTextAsync(output, "powershell-test");
            await connection.RequestAsync(Commands.ShellStop, new { shellId = started.ShellId });
        });

        await CheckAsync("shell exit code", async () =>
        {
            int? exitCode = null;
            Action<RemoteAdmin.Shared.Message> onEvent = message =>
            {
                if (message.Command == Commands.ShellExit && message.As<ShellExitDto>() is { } exit)
                {
                    exitCode = exit.ExitCode;
                }
            };

            connection.EventReceived += onEvent;
            try
            {
                var response = await connection.RequestAsync(Commands.ShellStart, new { shellType = "cmd" });
                var started = response.As<ShellStartDto>() ?? throw new InvalidOperationException("no payload");
                await connection.RequestAsync(Commands.ShellStop, new { shellId = started.ShellId });
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (exitCode is null && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(100);
                }

                Assert(exitCode is not null, "no shell exit event");
            }
            finally
            {
                connection.EventReceived -= onEvent;
            }
        });

        await CheckAsync("fs.download", async () =>
        {
            var source = Path.Combine(root, "download-source.txt");
            await File.WriteAllTextAsync(source, "remote-admin-download-test");

            using var memory = new MemoryStream();
            var channel = connection.AllocateChannel();
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.RegisterChannel(
                channel,
                data => { var chunk = TransferCompression.Decompress(data); memory.Write(chunk, 0, chunk.Length); },
                () => finished.TrySetResult(true));

            var response = await connection.RequestAsync(Commands.FileDownload, new { path = source, channel, compress = true });
            _ = response.As<FileStreamDto>() ?? throw new InvalidOperationException("no payload");
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(Encoding.UTF8.GetString(memory.ToArray()) == "remote-admin-download-test", "downloaded content differs");
        });

        await CheckAsync("fs.upload", async () =>
        {
            var target = Path.Combine(root, "upload-target.txt");
            var content = Encoding.UTF8.GetBytes("remote-admin-upload-test");
            var channel = connection.AllocateChannel();
            await connection.RequestAsync(Commands.FileUpload, new { path = target, channel, size = (long)content.Length, compress = true });
            await connection.SendBinaryAsync(channel, TransferCompression.Compress(content));
            await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(target) && new FileInfo(target).Length == content.Length) break;
                await Task.Delay(100);
            }

            Assert(File.Exists(target), "uploaded file missing");
            Assert((await File.ReadAllBytesAsync(target)).SequenceEqual(content), "uploaded content differs");
        });

        await CheckAsync("screen frames (auto codec)", async () =>
        {
            try
            {
                var (info, frames) = await CaptureScreenAsync(
                    connection,
                    new { monitor = 0, maxWidth = 800, quality = 40, fps = 10 },
                    5);
                Assert(info.Width > 0 && info.Height > 0, "screen size invalid");
                Assert(info.Codec is "h264" or "jpeg", $"unexpected codec '{info.Codec}'");
                if (info.Codec == "h264")
                {
                    Assert(info.KeyframeIntervalMs > 0, "H.264 stream without a keyframe interval");
                    using var decoder = new H264Decoder();
                    var decoded = 0;
                    foreach (var frame in frames)
                    {
                        Assert(frame.Length > 1 && frame[0] == 2, "H.264 frame without the H.264 header byte");
                        if (decoder.Decode(frame, 1, out _, out _, out _) == DecodeResult.Frame)
                        {
                            decoded++;
                        }
                    }

                    Assert(decoded > 0, "no H.264 frame could be decoded");
                    await connection.RequestAsync(Commands.ScreenKeyframe);
                }
                else
                {
                    foreach (var frame in frames)
                    {
                        AssertJpegFrame(frame);
                    }
                }
            }
            finally
            {
                await StopScreenQuietlyAsync(connection);
            }
        });

        await CheckAsync("screen fallback (jpeg)", async () =>
        {
            try
            {
                var (info, frames) = await CaptureScreenAsync(
                    connection,
                    new { monitor = 0, maxWidth = 640, quality = 30, fps = 5, codec = "jpeg" },
                    3);
                Assert(info.Codec == "jpeg", $"forced JPEG negotiated '{info.Codec}'");
                foreach (var frame in frames)
                {
                    AssertJpegFrame(frame);
                }

                var (allInfo, _) = await CaptureScreenAsync(
                    connection,
                    new { monitor = -1, maxWidth = 640, quality = 30, fps = 3, codec = "jpeg" },
                    1);
                Assert(allInfo.MonitorIndex == -1, "all-monitors mode not applied");
            }
            finally
            {
                await StopScreenQuietlyAsync(connection);
            }
        });

        await CheckAsync("screen bandwidth benchmark", async () =>
        {
            try
            {
                var window = TimeSpan.FromSeconds(3);
                var (h264Info, h264Frames) = await CaptureScreenForAsync(
                    connection,
                    new { monitor = 0, maxWidth = 1280, quality = 55, fps = 10 },
                    window);
                var (jpegInfo, jpegFrames) = await CaptureScreenForAsync(
                    connection,
                    new { monitor = 0, maxWidth = 1280, quality = 55, fps = 10, codec = "jpeg" },
                    window);
                var h264Bytes = h264Frames.Sum(frame => (long)frame.Length);
                var jpegBytes = jpegFrames.Sum(frame => (long)frame.Length);
                Console.WriteLine(
                    $"      {h264Info.Codec}: {h264Frames.Count} frames / {h264Bytes / 1024} KB"
                    + $" - {jpegInfo.Codec}: {jpegFrames.Count} frames / {jpegBytes / 1024} KB"
                    + $" over {window.TotalSeconds:0}s");
                Assert(h264Frames.Count > 0 && jpegFrames.Count > 0, "a codec sent no frame at all");
            }
            finally
            {
                await StopScreenQuietlyAsync(connection);
            }
        });

        await CheckAsync("h264 round trip (PSNR)", async () =>
        {
            await Task.Yield();
            RoundTripPsnr();
        });

        await CheckAsync("audio (system loopback)", async () =>
        {
            var received = 0;
            void OnBinary(int channel, byte[] data)
            {
                if (channel == Commands.AudioSystemChannel)
                {
                    Interlocked.Add(ref received, data.Length);
                }
            }

            // WASAPI loopback only delivers buffers while something renders audio,
            // so play a very quiet tone for the duration of the check.
            using var player = new WaveOutEvent();
            player.Init(new SignalGenerator { Gain = 0.03, Frequency = 440 }
                .Take(TimeSpan.FromSeconds(20))
                .ToWaveProvider16());
            player.Play();
            await Task.Delay(1000); // laisse le flux audio s'installer avant la capture

            connection.BinaryReceived += OnBinary;
            try
            {
                var response = await connection.RequestAsync(Commands.AudioStart, new { system = true, microphone = false });
                var format = response.As<AudioFormatDto>() ?? throw new InvalidOperationException("no audio format");
                Assert(format.SampleRate > 0 && format.Channels >= 1 && format.System, "system audio did not start");
                var deadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < deadline && Volatile.Read(ref received) < 16000)
                {
                    await Task.Delay(100);
                }

                Assert(Volatile.Read(ref received) > 0, "no audio frames received");
                Console.WriteLine($"      {Volatile.Read(ref received)} bytes of PCM received");
            }
            finally
            {
                connection.BinaryReceived -= OnBinary;
                await connection.RequestAsync(Commands.AudioStop);
                player.Stop();
            }
        });

        await CheckAsync("media play/stop", async () =>
        {
            var wav = Path.Combine(root, "play-test.wav");
            using (var writer = new WaveFileWriter(wav, new WaveFormat(8000, 16, 1)))
            {
                var silence = new byte[1600];
                for (var i = 0; i < 20; i++)
                {
                    writer.Write(silence, 0, silence.Length);
                }
            }

            var response = await connection.RequestAsync(Commands.MediaPlay, new { path = wav });
            var info = response.As<MediaInfoDto>() ?? throw new InvalidOperationException("no media info");
            Assert(info.Kind == "audio", $"unexpected media kind: {info.Kind}");
            await Task.Delay(500);
            await connection.RequestAsync(Commands.MediaStop);
        });

        await CheckAsync("admin users/tasks/events", async () =>
        {
            var usersResponse = await connection.RequestAsync(Commands.AdminUsersList);
            var users = usersResponse.As<LocalUserListDto>() ?? throw new InvalidOperationException("no users payload");
            Assert(users.Users.Length > 0, "no local users reported");

            var tasksResponse = await connection.RequestAsync(Commands.AdminTasksList, timeout: TimeSpan.FromSeconds(60));
            _ = tasksResponse.As<ScheduledTaskListDto>() ?? throw new InvalidOperationException("no tasks payload");

            var eventsResponse = await connection.RequestAsync(Commands.AdminEventsList, new { log = "System", count = 20 }, TimeSpan.FromSeconds(60));
            var events = eventsResponse.As<EventLogDto>() ?? throw new InvalidOperationException("no events payload");
            Assert(events.Entries.Length > 0, "no event entries");
            Console.WriteLine($"      {users.Users.Length} utilisateurs, {events.Entries.Length} evenements");
        });

        await CheckAsync("admin action error handling", async () =>
        {
            try
            {
                await connection.RequestAsync(Commands.AdminUserActive, new { name = "utilisateur-inexistant-remoteadmin", active = true });
                throw new InvalidOperationException("action unexpectedly succeeded");
            }
            catch (RemoteException exception)
            {
                Assert(exception.Message.Length > 0, "empty error message");
            }
        });

        await CheckAsync("admin shell", async () =>
        {
            var response = await connection.RequestAsync(Commands.AdminShell, new { command = "1 + 1" });
            var result = response.As<AdminShellResultDto>() ?? throw new InvalidOperationException("no shell result");
            Assert(result.Output.Contains('2'), $"unexpected output: {result.Output}");
            Assert(result.ExitCode == 0, $"unexpected exit code {result.ExitCode}");
        });

        await CheckAsync("admin firewall/rdp", async () =>
        {
            var stateResponse = await connection.RequestAsync(Commands.AdminFirewallState);
            _ = stateResponse.As<FirewallStateDto>() ?? throw new InvalidOperationException("no firewall state");
            var rulesResponse = await connection.RequestAsync(Commands.AdminFirewallRules, timeout: TimeSpan.FromSeconds(60));
            var rules = rulesResponse.As<FirewallRuleListDto>() ?? throw new InvalidOperationException("no firewall rules");
            Assert(rules.Rules.Length > 0, "no firewall rules");
            var rdpResponse = await connection.RequestAsync(Commands.AdminRdpState);
            _ = rdpResponse.As<RdpStateDto>() ?? throw new InvalidOperationException("no RDP state");
        });

        await CheckAsync("proc.modules/memoryMap", async () =>
        {
            var pid = Environment.ProcessId;
            var modulesResponse = await connection.RequestAsync(Commands.ProcessModules, new { pid }, timeout: TimeSpan.FromSeconds(60));
            var modules = modulesResponse.As<ProcessModuleListDto>() ?? throw new InvalidOperationException("no modules payload");
            Assert(modules.Modules.Length > 0, "no modules reported");
            var mapResponse = await connection.RequestAsync(Commands.ProcessMemoryMap, new { pid }, timeout: TimeSpan.FromSeconds(60));
            var map = mapResponse.As<MemoryMapDto>() ?? throw new InvalidOperationException("no memory map payload");
            Assert(map.Regions.Length > 0, "no memory regions reported");
        });

        await CheckAsync("admin job object", async () =>
        {
            var response = await connection.RequestAsync(
                Commands.AdminJobRun,
                new { fileName = "cmd.exe", arguments = "/c exit 0", memoryLimitMb = 256 },
                TimeSpan.FromSeconds(60));
            var result = response.As<ProcessRunDto>() ?? throw new InvalidOperationException("no process payload");
            Assert(result.Pid > 0, "no pid");
        });

        await CheckAsync("admin background job", async () =>
        {
            var startResponse = await connection.RequestAsync(
                Commands.AdminJobStart,
                new { command = "echo job-output-test", shellType = "cmd" });
            var started = startResponse.As<JobInfoDto>() ?? throw new InvalidOperationException("no job payload");
            JobOutputDto? output = null;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var outputResponse = await connection.RequestAsync(Commands.AdminJobOutput, new { id = started.Id });
                output = outputResponse.As<JobOutputDto>();
                if (output is { Running: false } && output.Output.Contains("job-output-test"))
                {
                    break;
                }

                await Task.Delay(250);
            }

            Assert(output is not null && output.Output.Contains("job-output-test"), $"job output missing: {output?.Output}");
            var listResponse = await connection.RequestAsync(Commands.AdminJobList);
            _ = listResponse.As<JobListDto>() ?? throw new InvalidOperationException("no job list");
        });

        await CheckAsync("mtls CA chain", () =>
        {
            using var authority = Certificates.CreateCertificateAuthority();
            using var signed = Certificates.CreateClientCertificateSignedBy(authority);
            using var other = Certificates.CreateClientCertificate();
            Assert(Certificates.ChainsTo(signed, authority), "signed certificate does not chain to its CA");
            Assert(!Certificates.ChainsTo(other, authority), "unrelated certificate chains to the CA");
            return Task.CompletedTask;
        });

        await CheckAsync("avi recorder", () =>
        {
            var path = Path.Combine(root, "record.avi");
            using (var recorder = new AviRecorder(path, 10, 320, 200))
            {
                var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
                recorder.WriteFrame(jpeg);
                recorder.WriteAudio(new byte[640], 1);
                recorder.WriteFrame(jpeg);
                recorder.WriteAudio(new byte[1280], 2);
            }

            var bytes = File.ReadAllBytes(path);
            Assert(bytes.Length > 200, "avi too small");
            Assert(bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F', "not a RIFF file");
            var text = System.Text.Encoding.ASCII.GetString(bytes);
            Assert(text.Contains("auds"), "audio stream missing");
            Assert(text.Contains("01wb"), "audio chunk missing");
            return Task.CompletedTask;
        });

        await CheckAsync("admin disks", async () =>
        {
            var response = await connection.RequestAsync(Commands.AdminDisksList, timeout: TimeSpan.FromSeconds(60));
            _ = response.As<DiskListDto>() ?? throw new InvalidOperationException("no disk payload");
        });

        await CheckAsync("socks5 proxy", async () =>
        {
            using var proxy = new SocksProxy(connection, GetFreePort());
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, proxy.Port);
            var stream = tcp.GetStream();

            await stream.WriteAsync(new byte[] { 5, 1, 0 });
            var greeting = new byte[2];
            await stream.ReadExactlyAsync(greeting);
            Assert(greeting[0] == 5 && greeting[1] == 0, "bad greeting reply");

            // CONNECT to the integration listener on this machine.
            await stream.WriteAsync(new byte[] { 5, 1, 0, 1, 127, 0, 0, 1, (byte)(port >> 8), (byte)(port & 0xFF) });
            var reply = new byte[10];
            await stream.ReadExactlyAsync(reply);
            Assert(reply[0] == 5 && reply[1] == 0, $"connect failed: code {reply[1]}");
        });

        await CheckAsync("opus codec", () =>
        {
            var encoder = Concentus.OpusCodecFactory.CreateEncoder(16000, 1, Concentus.Enums.OpusApplication.OPUS_APPLICATION_AUDIO, null!);
            var decoder = Concentus.OpusCodecFactory.CreateDecoder(16000, 1, null!);
            var pcm = new short[320];
            for (var i = 0; i < pcm.Length; i++)
            {
                pcm[i] = (short)(Math.Sin(i / 10.0) * 8000);
            }

            var encoded = new byte[1000];
            var written = encoder.Encode(pcm, pcm.Length, encoded, encoded.Length);
            Assert(written > 0, "nothing encoded");
            var decoded = new short[320];
            var samples = decoder.Decode(encoded.AsSpan(0, written), decoded.AsSpan(), decoded.Length, false);
            Assert(samples == 320, $"decoded {samples} samples");
            return Task.CompletedTask;
        });

        await CheckAsync("read-only role", () =>
        {
            Assert(RoleContext.IsWriteCommand(Commands.FileDelete), "fs.delete should be a write command");
            Assert(RoleContext.IsWriteCommand(Commands.ProcessKill), "proc.kill should be a write command");
            Assert(RoleContext.IsWriteCommand(Commands.SelfUninstall), "self.uninstall should be a write command");
            Assert(!RoleContext.IsWriteCommand(Commands.FileList), "fs.list must not be a write command");
            Assert(!RoleContext.IsWriteCommand(Commands.ScreenStart), "screen.start must not be a write command");
            return Task.CompletedTask;
        });

        await CheckAsync("totp", () =>
        {
            var secret = Totp.GenerateSecret();
            var code = Totp.Compute(secret);
            Assert(code.Length == 6, "code length");
            Assert(Totp.Validate(secret, code), "valid code rejected");
            Assert(!Totp.Validate(secret, "12"), "short code accepted");
            Assert(!Totp.Validate(Totp.GenerateSecret(), code), "code accepted for another secret");
            return Task.CompletedTask;
        });

        await CheckAsync("admin start process", async () =>
        {
            var response = await connection.RequestAsync(
                Commands.AdminStartProcess,
                new { path = "cmd.exe", arguments = "/c exit 0" },
                TimeSpan.FromSeconds(30));
            var result = response.As<ProcessRunDto>() ?? throw new InvalidOperationException("no process payload");
            Assert(result.Pid > 0, "no pid");
        });

        await CheckAsync("webdav server", async () =>
        {
            var folder = Path.Combine(root, "webdav");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "hello.txt"), "webdav-content");
            using var webDav = new WebDavServer(connection, GetFreePort(), folder);
            using var http = new HttpClient { BaseAddress = new Uri(webDav.Url) };

            var options = await http.SendAsync(new HttpRequestMessage(HttpMethod.Options, "/"));
            Assert(options.StatusCode == HttpStatusCode.OK, $"options: {options.StatusCode}");

            var propFindRequest = new HttpRequestMessage(new HttpMethod("PROPFIND"), "/");
            propFindRequest.Headers.Add("Depth", "1");
            var propFind = await http.SendAsync(propFindRequest);
            var xml = await propFind.Content.ReadAsStringAsync();
            Assert((int)propFind.StatusCode == 207, $"propfind: {propFind.StatusCode}");
            Assert(xml.Contains("hello.txt"), "file missing in propfind");

            var content = await http.GetStringAsync("/hello.txt");
            Assert(content == "webdav-content", $"get returned '{content}'");
        });

        await CheckAsync("frame codec roundtrip", async () =>
        {
            using var memory = new MemoryStream();
            var channel = new FrameChannel(memory);
            await channel.WriteJsonAsync(Messages.Request("id1", Commands.SystemInfo));
            await channel.WriteJsonAsync(Messages.Request("id2", Commands.SystemInfo, new { text = new string('x', 4000) }));
            await channel.WriteBinaryAsync(7, new byte[] { 1, 2, 3, 4 });
            memory.Position = 0;

            var first = await channel.ReadAsync();
            Assert(first?.Json?.Id == "id1" && first.Json.Command == Commands.SystemInfo, "json frame mismatch");
            var second = await channel.ReadAsync();
            Assert(second?.Json?.Id == "id2" && second.Json.Payload?.GetRawText().Length > 4000, "compressed json frame mismatch");
            var binary = await channel.ReadAsync();
            Assert(binary?.Channel == 7 && binary.Data!.SequenceEqual(new byte[] { 1, 2, 3, 4 }), "binary frame mismatch");
        });

        await CheckAsync("frame codec fuzz", async () =>
        {
            var random = new Random(42);
            for (var i = 0; i < 200; i++)
            {
                var data = new byte[random.Next(0, 300)];
                random.NextBytes(data);
                using var memory = new MemoryStream(data);
                var channel = new FrameChannel(memory);
                try
                {
                    await channel.ReadAsync();
                }
                catch (Exception exception) when (exception is InvalidDataException or System.Text.Json.JsonException or EndOfStreamException or IOException)
                {
                    // Expected for garbage input.
                }
            }
        });

        await CheckAsync("tls regression (TLS 1.1 refused)", async () =>
        {
            var tlsPort = GetFreePort();
            await using var tlsListener = new AgentListener(serverCertificate, _ => true);
            tlsListener.Start(tlsPort);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, tlsPort);
            using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            var rejected = false;
            try
            {
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "RemoteAdmin",
                    EnabledSslProtocols = SslProtocols.Tls11,
                    RemoteCertificateValidationCallback = (_, _, _, _) => true
                });
            }
            catch (Exception)
            {
                rejected = true;
            }

            Assert(rejected, "TLS 1.1 was accepted");
        });

        await CheckAsync("load (20 agents)", async () =>
        {
            var loadPort = GetFreePort();
            await using var loadListener = new AgentListener(serverCertificate, _ => true);
            var connectedCount = 0;
            loadListener.AgentConnected += _ => Interlocked.Increment(ref connectedCount);
            loadListener.Start(loadPort);

            var tasks = Enumerable.Range(0, 20).Select(async index =>
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, loadPort);
                using var ssl = new SslStream(tcp.GetStream(), false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "RemoteAdmin",
                    RemoteCertificateValidationCallback = (_, _, _, _) => true
                });
                await using var channel = new FrameChannel(ssl);
                await channel.WriteJsonAsync(Messages.Request(
                    Guid.NewGuid().ToString("N"),
                    Commands.Hello,
                    new { name = $"load{index}", user = "test", os = "test", arch = "x64", version = Versions.Agent }));
                var response = await channel.ReadAsync();
                Assert(response?.Json?.Kind == "response", $"agent {index} got no response");
            }).ToArray();
            await Task.WhenAll(tasks);
            Assert(Volatile.Read(ref connectedCount) >= 20, $"only {connectedCount} connections accepted");
        });

        await CheckAsync("benchmark (transfer throughput)", async () =>
        {
            var payload = new byte[10 * 1024 * 1024];
            Random.Shared.NextBytes(payload);
            var target = Path.Combine(root, "benchmark.bin");
            var channel = connection.AllocateChannel();
            var watch = Stopwatch.StartNew();
            await connection.RequestAsync(Commands.FileUpload, new { path = target, channel, size = (long)payload.Length, compress = false });
            await connection.SendBinaryAsync(channel, payload);
            await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline && (!File.Exists(target) || new FileInfo(target).Length < payload.Length))
            {
                await Task.Delay(50);
            }

            watch.Stop();
            Assert(File.Exists(target) && new FileInfo(target).Length == payload.Length, "benchmark file incomplete");
            var megabytesPerSecond = payload.Length / 1024.0 / 1024.0 / watch.Elapsed.TotalSeconds;
            Console.WriteLine($"      10 MB uploaded in {watch.ElapsedMilliseconds} ms ({megabytesPerSecond:0.0} MB/s)");
        });

        await CheckAsync("startup shortcut", () =>
        {
            var folder = Path.Combine(root, "startup");
            Directory.CreateDirectory(folder);
            ShortcutHelper.SetShortcut(folder, "RemoteAdmin Test", true, Application.ExecutablePath);
            Assert(File.Exists(Path.Combine(folder, "RemoteAdmin Test.lnk")), "shortcut not created");
            ShortcutHelper.SetShortcut(folder, "RemoteAdmin Test", false, Application.ExecutablePath);
            Assert(!File.Exists(Path.Combine(folder, "RemoteAdmin Test.lnk")), "shortcut not removed");
            return Task.CompletedTask;
        });

        await CheckAsync("ui construction", () =>
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.EnableVisualStyles();
                    using var mainForm = new MainForm();
                    _ = mainForm.Handle;
                    using var clientTab = new ClientTab(connection);
                    _ = clientTab.Handle;
                    using var builder = new ClientBuilderForm(4444, null, "ABCDEF0123456789");
                    _ = builder.Handle;

                    var scripts = Path.Combine(root, "builder-scripts");
                    Directory.CreateDirectory(scripts);
                    typeof(ClientBuilderForm)
                        .GetMethod("WriteInstallerScripts", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(builder, new object[] { scripts });
                    var installer = Path.Combine(scripts, "install-client.vbs");
                    Assert(File.Exists(installer), "install-client.vbs not generated");
                    Assert(File.ReadAllText(installer).Contains("%LOCALAPPDATA%"), "installer is not portable");
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(20));
            Assert(failure is null, failure?.Message ?? "UI thread did not finish");
            return Task.CompletedTask;
        });
    }

    private static async Task CheckMtlsAsync(string root, string clientExe, X509Certificate2 serverCertificate)
    {
        await CheckAsync("mtls", async () =>
        {
            var serverFingerprint = Certificates.Fingerprint(serverCertificate);
            using var clientCertificate = Certificates.CreateClientCertificate();
            var clientCertificatePath = Path.Combine(root, "client.pfx");
            await File.WriteAllBytesAsync(clientCertificatePath, clientCertificate.Export(X509ContentType.Pfx));
            var clientFingerprint = Certificates.Fingerprint(clientCertificate);

            var port = GetFreePort();
            await using var listener = new AgentListener(
                serverCertificate,
                _ => true,
                certificate => string.Equals(
                    Certificates.Fingerprint(certificate),
                    clientFingerprint,
                    StringComparison.OrdinalIgnoreCase));

            var connected = new TaskCompletionSource<AgentConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            listener.AgentConnected += connection => connected.TrySetResult(connection);
            listener.Start(port);

            // 1. Un agent SANS certificat doit etre rejete.
            using var rejected = StartClient(
                clientExe,
                $"--server 127.0.0.1:{port} --fingerprint {serverFingerprint} --reconnect-delay 500");
            var acceptedWithoutCertificate = await Task.WhenAny(connected.Task, Task.Delay(TimeSpan.FromSeconds(6))) == connected.Task;
            Assert(!acceptedWithoutCertificate, "client without certificate was accepted");
            Console.WriteLine("      client sans certificat rejete");
            rejected.Kill(true);

            // 2. Un agent AVEC le bon certificat doit etre accepte.
            using var accepted = StartClient(
                clientExe,
                $"--server 127.0.0.1:{port} --fingerprint {serverFingerprint} --client-cert \"{clientCertificatePath}\" --reconnect-delay 500");
            var connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Console.WriteLine($"      client avec certificat accepte ({connection.Hello?.Name})");
            await connection.DisposeAsync();
            accepted.Kill(true);
        });
    }

    private static async Task CheckWebSocketAsync(string clientExe, X509Certificate2 serverCertificate)
    {
        await CheckAsync("websocket transport", async () =>
        {
            var httpPort = GetFreePort();
            await using var listener = new AgentListener(serverCertificate, _ => true);
            var connected = new TaskCompletionSource<AgentConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            listener.AgentConnected += connection => connected.TrySetResult(connection);
            listener.Start(GetFreePort());
            listener.StartWebSocket(httpPort);

            using var client = StartClient(clientExe, $"--server ws://localhost:{httpPort}/");
            try
            {
                var connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Console.WriteLine($"      websocket connected: {connection.Hello?.Name}");
                await connection.DisposeAsync();
            }
            finally
            {
                client.Kill(true);
            }
        });
    }

    private static async Task CheckSelfUpdateAsync(string root, string clientExe, X509Certificate2 serverCertificate)
    {
        await CheckAsync("agent self update", async () =>
        {
            var folder = Path.Combine(root, "update-agent");
            Directory.CreateDirectory(folder);
            var sourceFolder = Path.GetDirectoryName(clientExe)!;
            foreach (var file in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceFolder, file);
                var destination = Path.Combine(folder, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, true);
            }

            var copyExe = Path.Combine(folder, "RemoteAdmin.Client.exe");

            var port = GetFreePort();
            await using var listener = new AgentListener(serverCertificate, _ => true);
            var connected = new TaskCompletionSource<AgentConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            listener.AgentConnected += connection => connected.TrySetResult(connection);
            listener.Start(port);

            using var client = StartClient(
                copyExe,
                $"--server 127.0.0.1:{port} --fingerprint {Certificates.Fingerprint(serverCertificate)}");
            var connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(20));

            // Fake new build: a valid PE signature and more than 1 MB.
            var payload = new byte[2 * 1024 * 1024];
            payload[0] = (byte)'M';
            payload[1] = (byte)'Z';

            var channel = connection.AllocateChannel();
            await connection.RequestAsync(Commands.SelfUpdate, new { channel, size = (long)payload.Length }, TimeSpan.FromSeconds(30));
            await connection.SendBinaryAsync(channel, payload);
            await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);

            // The updater waits ~4 s, swaps the exe and kills the agent.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            long length = 0;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500);
                try
                {
                    using var handle = File.Open(copyExe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    length = handle.Length;
                }
                catch
                {
                    continue;
                }

                if (length == payload.Length)
                {
                    break;
                }
            }

            Assert(length == payload.Length, $"agent not replaced (size {length}, expected {payload.Length})");
            client.Kill(true);
        });
    }

    private static async Task CheckGuestModeAsync(string clientExe, X509Certificate2 serverCertificate)
    {
        await CheckAsync("guest agent mode", async () =>
        {
            var port = GetFreePort();
            await using var listener = new AgentListener(serverCertificate, _ => true);
            var connected = new TaskCompletionSource<AgentConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            listener.AgentConnected += connection => connected.TrySetResult(connection);
            listener.Start(port);

            using var client = StartClient(
                clientExe,
                $"--server 127.0.0.1:{port} --fingerprint {Certificates.Fingerprint(serverCertificate)} --guest");
            try
            {
                var connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(20));
                try
                {
                    await connection.RequestAsync(Commands.SystemInfo);
                    var refused = false;
                    try
                    {
                        await connection.RequestAsync(Commands.ProcessList);
                    }
                    catch (RemoteException)
                    {
                        refused = true;
                    }

                    Assert(refused, "guest agent accepted a non-guest command");
                }
                finally
                {
                    await connection.DisposeAsync();
                }
            }
            finally
            {
                client.Kill(true);
            }
        });
    }

    private static Process StartClient(string clientExe, string arguments) =>        Process.Start(new ProcessStartInfo(clientExe, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;

    private static async Task WaitForTextAsync(StringBuilder output, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            lock (output)
            {
                if (output.ToString().Contains(expected, StringComparison.Ordinal)) return;
            }

            await Task.Delay(100);
        }

        lock (output)
        {
            Assert(output.ToString().Contains(expected, StringComparison.Ordinal), $"'{expected}' not received; got: {output}");
        }
    }

    /// <summary>Starts a screen stream and collects <paramref name="count"/> frames from the screen channel.</summary>
    private static async Task<(ScreenInfoDto Info, List<byte[]> Frames)> CaptureScreenAsync(
        AgentConnection connection,
        object payload,
        int count,
        TimeSpan? timeout = null)
    {
        var frames = new List<byte[]>();
        var gate = new object();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnBinary(int channel, byte[] data)
        {
            if (channel != Commands.ScreenChannel)
            {
                return;
            }

            lock (gate)
            {
                frames.Add(data);
                if (frames.Count >= count)
                {
                    done.TrySetResult(true);
                }
            }
        }

        connection.BinaryReceived += OnBinary;
        try
        {
            var response = await connection.RequestAsync(Commands.ScreenStart, payload);
            var info = response.As<ScreenInfoDto>() ?? throw new InvalidOperationException("no screen info payload");
            await done.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(15));
            lock (gate)
            {
                return (info, frames.Take(count).ToList());
            }
        }
        finally
        {
            connection.BinaryReceived -= OnBinary;
        }
    }

    /// <summary>Starts a screen stream and collects frames for a fixed duration.</summary>
    private static async Task<(ScreenInfoDto Info, List<byte[]> Frames)> CaptureScreenForAsync(
        AgentConnection connection,
        object payload,
        TimeSpan duration)
    {
        var frames = new List<byte[]>();
        var gate = new object();
        void OnBinary(int channel, byte[] data)
        {
            if (channel != Commands.ScreenChannel)
            {
                return;
            }

            lock (gate)
            {
                frames.Add(data);
            }
        }

        connection.BinaryReceived += OnBinary;
        try
        {
            var response = await connection.RequestAsync(Commands.ScreenStart, payload);
            var info = response.As<ScreenInfoDto>() ?? throw new InvalidOperationException("no screen info payload");
            await Task.Delay(duration);
            lock (gate)
            {
                return (info, frames.ToList());
            }
        }
        finally
        {
            connection.BinaryReceived -= OnBinary;
        }
    }

    private static async Task StopScreenQuietlyAsync(AgentConnection connection)
    {
        try
        {
            await connection.RequestAsync(Commands.ScreenStop);
        }
        catch
        {
            // The connection may be gone.
        }
    }

    private static void AssertJpegFrame(byte[] frame)
    {
        Assert(frame.Length > 3, "empty screen frame");
        Assert(frame[0] is 0 or 1, $"unexpected JPEG header byte {frame[0]}");
        var offset = frame[0] == 1 ? 17 : 1;
        Assert(frame.Length > offset + 2 && frame[offset] == 0xFF && frame[offset + 1] == 0xD8, "frame is not a JPEG");
    }

    /// <summary>Encodes and decodes a few known frames and checks the reconstruction quality.</summary>
    private static void RoundTripPsnr()
    {
        const int width = 640;
        const int height = 480;
        H264Encoder encoder;
        try
        {
            encoder = new H264Encoder(width, height, 10, 1_200_000);
        }
        catch (NotSupportedException)
        {
            Console.WriteLine("      skipped: no H.264 encoder MFT on this machine");
            return;
        }

        using (encoder)
        using (var decoder = new H264Decoder())
        {
            var source = BuildTestFrame(width, height, 0);
            var result = DecodeResult.NeedMoreInput;
            ReadOnlySpan<byte> bgra = default;
            for (var index = 0; index < 5; index++)
            {
                source = BuildTestFrame(width, height, index);
                var encoded = encoder.Encode(source, width * 3);
                if (encoded is null)
                {
                    continue;
                }

                result = decoder.Decode(encoded, 0, out _, out _, out bgra);
            }

            Assert(result == DecodeResult.Frame, $"decoder returned {result}");
            double mse = 0;
            var count = 0;
            for (var i = 0; i < width * height; i++)
            {
                for (var component = 0; component < 3; component++)
                {
                    var difference = bgra[i * 4 + component] - source[i * 3 + component];
                    mse += difference * difference;
                    count++;
                }
            }

            mse /= count;
            var psnr = mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
            Console.WriteLine($"      PSNR {psnr:0.0} dB");
            Assert(psnr > 30, $"PSNR {psnr:0.0} dB is below 30 dB");
        }
    }

    /// <summary>A screen-like BGR24 test frame that changes slightly from one index to the next.</summary>
    private static byte[] BuildTestFrame(int width, int height, int frame)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 3;
                var shade = 235 - x * 20 / width - y * 15 / height;
                int r = shade, g = shade, b = shade;
                if (y > 20 && y < 60 && x > 40 && x < width - 40)
                {
                    r = 40; g = 90; b = 160; // title bar
                }

                if (y > 80 && y < height - 80 && x > 60 && x < width - 60 && y / 12 % 3 == 0 && x / 6 % 5 == 0)
                {
                    r = 30; g = 30; b = 30; // text-like strokes
                }

                if (y > height - 100 && y < height - 40)
                {
                    if (x > 60 && x < 220) { r = 200; g = 60; b = 60; }
                    else if (x > 260 && x < 420) { r = 60; g = 160; b = 70; }
                    else if (x > 460 && x < width - 40) { r = 70; g = 80; b = 190; }
                }

                pixels[offset] = (byte)Math.Clamp(b + frame * 3, 0, 255);
                pixels[offset + 1] = (byte)g;
                pixels[offset + 2] = (byte)r;
            }
        }

        return pixels;
    }

    private static async Task CheckAsync(string name, Func<Task> action)
    {
        try
        {
            await action();
            Console.WriteLine($"PASS {name} ({Clock.ElapsedMilliseconds} ms)");
        }
        catch (Exception exception)
        {
            Failures.Add($"{name}: {exception.Message}");
            Console.WriteLine($"FAIL {name}: {exception.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string? FindClientExecutable()
    {
        var relative = Path.Combine("src", "RemoteAdmin.Client", "bin", "Debug", "net8.0-windows", "RemoteAdmin.Client.exe");
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, relative);
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }

        return null;
    }
}
