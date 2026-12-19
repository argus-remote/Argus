using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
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
        // Surface the reason when the process dies (a silent exit is otherwise hard to diagnose).
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            Console.WriteLine("UNHANDLED EXCEPTION: " + eventArgs.ExceptionObject);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.WriteLine("PROCESS EXIT");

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

        await CheckAsync("natural query", () =>
        {
            Assert(NaturalQuery.Translate("windows hors ligne") == "os:windows online:no", "os/offline phrases");
            Assert(NaturalQuery.Translate("favoris admin") == "fav:yes admin:yes", "favorites/admin phrases");
            Assert(NaturalQuery.Translate("vu hier") == "seen:1d", "yesterday phrase");
            Assert(NaturalQuery.Translate("hors ligne depuis plus de 3 jours") == "online:no seen:>3d", "offline for N days");
            Assert(NaturalQuery.Translate("les machines linux connectées") == "os:linux online:yes", "filler words");
            Assert(NaturalQuery.Translate("tag:web") == "tag:web", "existing token kept");
            Assert(NaturalQuery.Translate("") == "", "empty query");
            return Task.CompletedTask;
        });

        await CheckAsync("network allow-list", () =>
        {
            var networks = new List<string> { "10.0.0.0/8", "10.1.2.50" };
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("10.1.2.3"), networks), "10/8 should match");
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("10.1.2.50"), networks), "exact IP should match");
            Assert(!NetworkAllowList.IsAllowed(IPAddress.Parse("172.16.0.1"), networks), "172.16 should not match");
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("1.2.3.4"), Array.Empty<string>()), "empty list allows all");
            return Task.CompletedTask;
        });

        await CheckAsync("leak trend", () =>
        {
            var rising = Enumerable.Range(0, 12).Select(index => 100L * 1024 * 1024 + index * 8L * 1024 * 1024).ToArray();
            var (slope, r2) = LeakTrend.Linear(rising);
            Assert(slope > 7L * 1024 * 1024 && r2 > 0.99, "steady growth not detected");
            var flat = Enumerable.Repeat(50L * 1024 * 1024, 12).ToArray();
            Assert(LeakTrend.Linear(flat).R2 == 0, "flat series has no trend");
            Assert(LeakTrend.Linear(new long[] { 1 }).Slope == 0, "single sample has no slope");
            return Task.CompletedTask;
        });

        await CheckAsync("pdf report", () =>
        {
            var report = new PdfReport("ARGUS test report", "generated by the integration test");
            report.Heading("Section");
            report.KeyValue("Machine", "test-machine");
            report.Text(new string('x', 300));
            report.Table(
                new[] { "PID", "Name", "Memory" },
                new[] { new[] { "1234", "example", "42 MB" }, new[] { "42", "svc", "1 MB" } },
                new[] { 50f, 150f, 100f });
            var bytes = report.ToArray();
            Assert(bytes.Length > 500, "pdf too small");
            var text = Encoding.ASCII.GetString(bytes);
            Assert(text.StartsWith("%PDF-1.4"), "missing pdf header");
            Assert(text.TrimEnd().EndsWith("%%EOF"), "missing pdf trailer");
            Assert(text.Contains("/Type /Catalog") && text.Contains("/Type /Pages"), "missing pdf objects");
            Assert(text.Contains("/BaseFont /Helvetica"), "missing font object");
            return Task.CompletedTask;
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

            // Advanced filter: only files carrying the requested attribute.
            var hidden = Path.Combine(root, "hidden.log");
            File.WriteAllText(hidden, "x");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            var filteredResponse = await connection.RequestAsync(
                Commands.FileSearch,
                new { path = root, pattern = "*.log", maxResults = 100, attributes = "Hidden" });
            var filtered = filteredResponse.As<FileSearchDto>() ?? throw new InvalidOperationException("no payload");
            Assert(
                filtered.Entries.Any(entry => entry.FullPath.EndsWith("hidden.log", StringComparison.OrdinalIgnoreCase))
                && filtered.Entries.All(entry => !entry.FullPath.EndsWith("needle.log", StringComparison.OrdinalIgnoreCase)),
                "attribute filter did not narrow the search");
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

            var metadataResponse = await connection.RequestAsync(Commands.FileMetadata, new { path = file });
            var metadata = metadataResponse.As<FileMetadataDto>() ?? throw new InvalidOperationException("no metadata payload");
            Assert(metadata.Fields.Any(field => field.Name == "Size"), "no size metadata");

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

            var zipPath = Path.Combine(root, "downloaded.zip");
            await File.WriteAllBytesAsync(zipPath, bytes);
            var entriesResponse = await connection.RequestAsync(Commands.FileZipList, new { path = zipPath });
            var entries = entriesResponse.As<ZipEntryListDto>() ?? throw new InvalidOperationException("no zip listing payload");
            Assert(entries.Entries.Any(entry => entry.Name.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase)), "zip listing missed a.txt");

            // The zip is mounted as a read-only folder: list, read and download its entries.
            var mountedResponse = await connection.RequestAsync(Commands.FileList, new { path = zipPath });
            var mounted = mountedResponse.As<FileListDto>() ?? throw new InvalidOperationException("no mounted listing");
            Assert(
                mounted.Entries.Any(entry => entry.IsDirectory && entry.Name == "zipfolder"),
                "zip not browsable as a folder");

            var folderPropertiesResponse = await connection.RequestAsync(Commands.FileProperties, new { path = zipPath + "\\zipfolder" });
            var folderProperties = folderPropertiesResponse.As<FilePropertiesDto>() ?? throw new InvalidOperationException("no folder properties");
            Assert(folderProperties.IsDirectory, "zip folder entry not reported as a directory");

            var entryResponse = await connection.RequestAsync(
                Commands.FileReadText,
                new { path = zipPath + "\\zipfolder\\a.txt", maxBytes = 1024 });
            var entryText = entryResponse.As<TextFileDto>() ?? throw new InvalidOperationException("no entry text");
            Assert(entryText.Text == "a", $"zip entry text '{entryText.Text}'");

            var entryChannel = connection.AllocateChannel();
            var entryBytes = new MemoryStream();
            var entryDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.RegisterChannel(
                entryChannel,
                data => entryBytes.Write(data, 0, data.Length),
                () => entryDone.TrySetResult(true));
            await connection.RequestAsync(Commands.FileDownload, new { path = zipPath + "\\zipfolder\\a.txt", channel = entryChannel });
            await entryDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(entryBytes.ToArray().SequenceEqual(new byte[] { (byte)'a' }), "zip entry download failed");
        });

        await CheckAsync("fs.signatureSearch/compare", async () =>
        {
            var folder = Path.Combine(root, "signature");
            Directory.CreateDirectory(folder);
            var first = Path.Combine(folder, "magic.bin");
            var second = Path.Combine(folder, "other.bin");
            await File.WriteAllBytesAsync(first, new byte[] { 0x00, 0x11, 0x50, 0x4B, 0x03, 0x04, 0x22 });
            await File.WriteAllBytesAsync(second, new byte[] { 0x00, 0x11, 0x50, 0x4B, 0x03, 0x04, 0x22 });
            var searchResponse = await connection.RequestAsync(
                Commands.FileSignatureSearch,
                new { path = folder, signature = "50 4B 03 04", maxResults = 100 });
            var found = searchResponse.As<FileSearchDto>() ?? throw new InvalidOperationException("no signature payload");
            Assert(found.Entries.Length == 2, $"signature search found {found.Entries.Length} file(s)");

            var equalResponse = await connection.RequestAsync(Commands.FileCompare, new { path = first, otherPath = second });
            var equal = equalResponse.As<BinaryCompareDto>() ?? throw new InvalidOperationException("no compare payload");
            Assert(equal.Equal, "identical files reported as different");

            var duplicatesResponse = await connection.RequestAsync(Commands.FileDuplicates, new { path = folder });
            var duplicates = duplicatesResponse.As<DuplicateListDto>() ?? throw new InvalidOperationException("no duplicate payload");
            Assert(duplicates.Groups.Length == 1 && duplicates.Groups[0].Paths.Length == 2, $"duplicates: {duplicates.Groups.Length} group(s)");

            await File.WriteAllBytesAsync(second, new byte[] { 0x00, 0x11, 0x50, 0x4B, 0xFF, 0x04, 0x22 });
            var diffResponse = await connection.RequestAsync(Commands.FileCompare, new { path = first, otherPath = second });
            var diff = diffResponse.As<BinaryCompareDto>() ?? throw new InvalidOperationException("no compare payload");
            Assert(!diff.Equal && diff.FirstDifference == 4, $"first difference reported at {diff.FirstDifference}");
        });

        await CheckAsync("fs.convertImages", async () =>
        {
            var folder = Path.Combine(root, "convert");
            Directory.CreateDirectory(folder);
            var source = Path.Combine(folder, "sample.png");
            using (var bitmap = new Bitmap(8, 8))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Red);
                bitmap.Save(source, System.Drawing.Imaging.ImageFormat.Png);
            }

            var response = await connection.RequestAsync(
                Commands.FileConvertImages,
                new { paths = new[] { source }, format = "BMP", quality = 90 });
            var result = response.As<ImageConvertResultDto>() ?? throw new InvalidOperationException("no convert payload");
            Assert(result.Converted == 1 && result.Errors.Length == 0, $"convert: {result.Converted} done, {result.Errors.Length} error(s)");
            Assert(File.Exists(Path.ChangeExtension(source, ".bmp")), "converted file missing");
        });

        await CheckAsync("fs.readText paging", async () =>        {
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
            // An interrupted run may have left the key behind (or pending deletion).
            try
            {
                await connection.RequestAsync(Commands.RegistryDeleteKey, new { hive = "HKEY_CURRENT_USER", path });
            }
            catch
            {
                // Absent: fine.
            }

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

        await CheckAsync("fs.download cancel", async () =>
        {
            var big = Path.Combine(root, "big-cancel.bin");
            var payload = new byte[64 * 1024 * 1024];
            new Random(7).NextBytes(payload);
            await File.WriteAllBytesAsync(big, payload);

            var channel = connection.AllocateChannel();
            long received = 0;
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.RegisterChannel(
                channel,
                data => Interlocked.Add(ref received, data.Length),
                () => finished.TrySetResult(true));
            await connection.RequestAsync(Commands.FileDownload, new { path = big, channel });
            await Task.Delay(100);
            await connection.RequestAsync(Commands.FileCancel, new { channel });
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(Interlocked.Read(ref received) < payload.Length, "cancel did not stop the stream");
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
                    1);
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

        await CheckAsync("audio (microphone)", async () =>
        {
            var received = 0;
            void OnBinary(int channel, byte[] data)
            {
                if (channel == Commands.AudioMicrophoneChannel)
                {
                    Interlocked.Add(ref received, data.Length);
                }
            }

            connection.BinaryReceived += OnBinary;
            try
            {
                var response = await connection.RequestAsync(
                    Commands.AudioStart,
                    new { system = false, microphone = true, gateThreshold = 0 });
                var format = response.As<AudioFormatDto>() ?? throw new InvalidOperationException("no audio format");
                Assert(format.Microphone, "the microphone did not start");
                var deadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < deadline && Volatile.Read(ref received) < 8000)
                {
                    await Task.Delay(100);
                }

                Assert(Volatile.Read(ref received) > 0, "no microphone frames received");
                Console.WriteLine($"      {Volatile.Read(ref received)} bytes of mic PCM received");
            }
            finally
            {
                connection.BinaryReceived -= OnBinary;
                await connection.RequestAsync(Commands.AudioStop);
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

        await CheckAsync("admin diagnostics", async () =>
        {
            var batteryResponse = await connection.RequestAsync(Commands.AdminBattery);
            var battery = batteryResponse.As<BatteryListDto>() ?? throw new InvalidOperationException("no battery payload");
            Assert(battery.Devices.Length > 0 && battery.Devices[0].Name.Length > 0, "battery has no name");

            var rebootResponse = await connection.RequestAsync(Commands.AdminPendingReboot);
            var reboot = rebootResponse.As<PendingRebootDto>() ?? throw new InvalidOperationException("no reboot payload");
            Assert(reboot.Checks.Length >= 4, "pending reboot checks missing");

            var crashesResponse = await connection.RequestAsync(Commands.AdminCrashes, timeout: TimeSpan.FromSeconds(60));
            _ = crashesResponse.As<CrashListDto>() ?? throw new InvalidOperationException("no crash payload");

            var fontsResponse = await connection.RequestAsync(Commands.AdminFonts);
            var fonts = fontsResponse.As<FontListDto>() ?? throw new InvalidOperationException("no font payload");
            Assert(fonts.Fonts.Length > 0, "no installed font reported");

            var associationsResponse = await connection.RequestAsync(Commands.AdminAssociations);
            var associations = associationsResponse.As<AssociationListDto>() ?? throw new InvalidOperationException("no association payload");
            Assert(associations.Associations.Length > 0, "no file association reported");

            var certificatesResponse = await connection.RequestAsync(Commands.AdminCertificates, timeout: TimeSpan.FromSeconds(60));
            var certificates = certificatesResponse.As<CertificateListDto>() ?? throw new InvalidOperationException("no certificate payload");
            Assert(certificates.Certificates.Length > 0, "no machine certificate reported");

            var smbResponse = await connection.RequestAsync(Commands.AdminSmb);
            var smb = smbResponse.As<SmbInfoDto>() ?? throw new InvalidOperationException("no SMB payload");
            Assert(smb.Shares.Length > 0, "no SMB share reported");

            var antivirusResponse = await connection.RequestAsync(Commands.AdminAntivirus);
            _ = antivirusResponse.As<AntivirusListDto>() ?? throw new InvalidOperationException("no antivirus payload");

            var memoryResponse = await connection.RequestAsync(Commands.AdminMemoryModules);
            var memory = memoryResponse.As<MemoryModuleListDto>() ?? throw new InvalidOperationException("no memory payload");
            Assert(memory.Modules.Length > 0 && memory.TotalBytes > 0, "no memory module reported");

            var ioResponse = await connection.RequestAsync(Commands.AdminProcessIo, timeout: TimeSpan.FromSeconds(60));
            var io = ioResponse.As<ProcessIoListDto>() ?? throw new InvalidOperationException("no process I/O payload");
            Assert(io.Processes.Length > 0, "no process I/O reported");

            var eolResponse = await connection.RequestAsync(Commands.AdminEol);
            _ = eolResponse.As<EolReportDto>() ?? throw new InvalidOperationException("no EOL payload");

            var storageResponse = await connection.RequestAsync(Commands.AdminStorageSpaces, timeout: TimeSpan.FromSeconds(60));
            _ = storageResponse.As<StorageInfoDto>() ?? throw new InvalidOperationException("no storage payload");

            var cleanupResponse = await connection.RequestAsync(Commands.AdminCleanupEstimate, timeout: TimeSpan.FromSeconds(120));
            var cleanup = cleanupResponse.As<CleanupEstimateDto>() ?? throw new InvalidOperationException("no cleanup payload");
            Assert(cleanup.Targets.Length > 0, "no cleanup target reported");

            var summaryResponse = await connection.RequestAsync(Commands.AdminSummary, timeout: TimeSpan.FromSeconds(60));
            var summary = summaryResponse.As<AgentSummaryDto>() ?? throw new InvalidOperationException("no summary payload");
            Assert(summary.Machine.Length > 0 && summary.Processors > 0, "invalid agent summary");

            var envResponse = await connection.RequestAsync(Commands.AdminEnvironmentDiff);
            var env = envResponse.As<EnvironmentDiffDto>() ?? throw new InvalidOperationException("no environment diff payload");
            Assert(env.Entries.Length > 0, "no environment entries");

            var usbResponse = await connection.RequestAsync(Commands.AdminUsbDevices, timeout: TimeSpan.FromSeconds(60));
            _ = usbResponse.As<UsbDeviceListDto>() ?? throw new InvalidOperationException("no USB device payload");

            var powerResponse = await connection.RequestAsync(Commands.AdminPowerProfiles);
            var power = powerResponse.As<PowerProfileListDto>() ?? throw new InvalidOperationException("no power profile payload");
            Assert(power.Profiles.Length > 0, "no power profile reported");

            var secureResponse = await connection.RequestAsync(Commands.AdminSecureBoot, timeout: TimeSpan.FromSeconds(60));
            _ = secureResponse.As<SecureBootDto>() ?? throw new InvalidOperationException("no Secure Boot payload");

            var bitLockerResponse = await connection.RequestAsync(Commands.AdminBitLocker, timeout: TimeSpan.FromSeconds(60));
            _ = bitLockerResponse.As<BitLockerListDto>() ?? throw new InvalidOperationException("no BitLocker payload");

            var hardwareResponse = await connection.RequestAsync(Commands.AdminHardwareErrors, timeout: TimeSpan.FromSeconds(60));
            _ = hardwareResponse.As<HardwareErrorListDto>() ?? throw new InvalidOperationException("no hardware error payload");

            var thirdPartyResponse = await connection.RequestAsync(Commands.AdminThirdPartyServices, timeout: TimeSpan.FromSeconds(60));
            _ = thirdPartyResponse.As<ThirdPartyServiceListDto>() ?? throw new InvalidOperationException("no third-party service payload");

            var activationResponse = await connection.RequestAsync(Commands.AdminActivation, timeout: TimeSpan.FromSeconds(60));
            _ = activationResponse.As<ActivationStatusDto>() ?? throw new InvalidOperationException("no activation payload");

            var sessionResponse = await connection.RequestAsync(Commands.AdminSessionResources, timeout: TimeSpan.FromSeconds(60));
            var sessionResources = sessionResponse.As<SessionResourceListDto>() ?? throw new InvalidOperationException("no session resource payload");
            Assert(sessionResources.Sessions.Length > 0, "no session resource reported");

            var smartResponse = await connection.RequestAsync(Commands.AdminSmartAttributes, timeout: TimeSpan.FromSeconds(60));
            _ = smartResponse.As<SmartAttributeListDto>() ?? throw new InvalidOperationException("no SMART attribute payload");

            Console.WriteLine($"      battery='{battery.Devices[0].Status}', reboot={reboot.RebootRequired}, {fonts.Fonts.Length} polices, {associations.Associations.Length} associations, {certificates.Certificates.Length} certificats, {smb.Shares.Length} partages, {memory.Modules.Length} barrettes ({memory.TotalBytes / (1024 * 1024)} Mo), cleanup={cleanup.TotalBytes / (1024 * 1024)} Mo");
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
            await connection.RequestAsync(Commands.ProcessIoPriority, new { pid, priority = "Low" });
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

        await CheckAsync("xlsx writer (multi-sheet)", () =>
        {
            var path = Path.Combine(root, "report.xlsx");
            var writer = new XlsxWriter();
            writer.AddSheet("Clients", new[] { new[] { "Machine", "RAM" }, new[] { "PC-1", "16384" } });
            writer.AddSheet("Incidents", new[] { new[] { "Time", "Event" }, new[] { "2026-01-01", "error: disk <full> & slow" } });
            writer.AddSheet("Formatting", new[] { new[] { "007", "0.50", "16384" } });
            writer.Save(path);
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            Assert(archive.GetEntry("xl/workbook.xml") is not null, "workbook part missing");
            Assert(archive.GetEntry("xl/worksheets/sheet2.xml") is not null, "second sheet missing");
            using (var sheet = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open()))
            {
                var xml = sheet.ReadToEnd();
                Assert(xml.Contains("PC-1") && xml.Contains("<v>16384</v>"), "sheet content missing");
            }

            using (var sheet = new StreamReader(archive.GetEntry("xl/worksheets/sheet2.xml")!.Open()))
            {
                Assert(sheet.ReadToEnd().Contains("disk &lt;full&gt; &amp; slow"), "xml escaping missing");
            }

            using (var sheet = new StreamReader(archive.GetEntry("xl/worksheets/sheet3.xml")!.Open()))
            {
                var xml = sheet.ReadToEnd();
                Assert(
                    xml.Contains(">007<") && xml.Contains(">0.50<") && xml.Contains("<v>16384</v>"),
                    "numeric heuristic: leading zeros or decimals were reformatted");
            }

            return Task.CompletedTask;
        });

        await CheckAsync("s3 signature primitives", () =>
        {
            // Known vectors: FIPS 180-4 (SHA-256 of "abc") and RFC 4231 test case 1 (HMAC-SHA256).
            Assert(
                S3Uploader.Sha256Hex("abc") == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                "sha256 mismatch");
            var hmacKey = Enumerable.Repeat((byte)0x0b, 20).ToArray();
            Assert(
                S3Uploader.HmacHex(hmacKey, "Hi There") == "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7",
                "hmac mismatch");
            Assert(S3Uploader.SigningKey("secret", "20130524", "us-east-1", "s3").Length == 32, "signing key length");
            return Task.CompletedTask;
        });

        await CheckAsync("state replication", () =>
        {
            var source = Path.Combine(root, "replica-source");
            var target = Path.Combine(root, "replica-target");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "server.json"), "{\"port\":4444}");
            File.WriteAllText(Path.Combine(source, "client-meta.json"), "{}");
            var copied = StateReplicator.Replicate(source, target);
            Assert(copied.Length == 2 && File.Exists(Path.Combine(target, "server.json")), "replication failed");
            Assert(StateReplicator.Replicate(source, target).Length == 0, "unchanged files replicated twice");
            return Task.CompletedTask;
        });

        await CheckAsync("s3 upload request", async () =>
        {
            using var listener = new System.Net.HttpListener();
            var port = GetFreePort();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            var received = new TaskCompletionSource<(string Method, string Path, string? Auth, long Length)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    using var memory = new MemoryStream();
                    await context.Request.InputStream.CopyToAsync(memory);
                    received.TrySetResult((
                        context.Request.HttpMethod,
                        context.Request.Url?.AbsolutePath ?? "",
                        context.Request.Headers["Authorization"],
                        memory.Length));
                    context.Response.StatusCode = 200;
                    context.Response.Close();
                }
                catch (Exception exception)
                {
                    received.TrySetException(exception);
                }
            });

            var file = Path.Combine(root, "s3-payload.txt");
            await File.WriteAllTextAsync(file, "s3 test payload");
            S3Uploader.Endpoint = $"http://localhost:{port}";
            S3Uploader.Region = "us-east-1";
            S3Uploader.Bucket = "test-bucket";
            S3Uploader.AccessKey = "AKIAIOSFODNN7EXAMPLE";
            S3Uploader.SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
            try
            {
                await S3Uploader.UploadAsync(file, "captures/pc1/session.avi");
                var request = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert(request.Method == "PUT", $"method {request.Method}");
                Assert(request.Path == "/test-bucket/captures/pc1/session.avi", $"path {request.Path}");
                Assert(
                    request.Auth?.StartsWith("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/", StringComparison.Ordinal) == true,
                    $"authorization header '{request.Auth}'");
                Assert(request.Length == new FileInfo(file).Length, $"body length {request.Length}");
            }
            finally
            {
                S3Uploader.Endpoint = "";
                S3Uploader.Bucket = "";
                S3Uploader.AccessKey = "";
                S3Uploader.SecretKey = "";
            }
        });

        await CheckAsync("chat with the target", async () =>
        {
            // The agent opens a small chat window on this machine; the test closes it right away.
            var line = new ChatLineDto("operator", "integration test", DateTime.Now.ToString("HH:mm:ss"));
            await connection.RequestAsync(Commands.ChatMessage, line);
            await Task.Delay(250);
            await connection.RequestAsync(Commands.ChatClose);
        });

        await CheckAsync("latency clock", async () =>
        {
            // Opens the animated clock on this machine and closes it immediately.
            await connection.RequestAsync(Commands.ScreenClock);
            await Task.Delay(200);
            await connection.RequestAsync(Commands.ScreenClockClose);
        });

        await CheckAsync("admin disks", async () =>
        {
            var response = await connection.RequestAsync(Commands.AdminDisksList, timeout: TimeSpan.FromSeconds(60));
            _ = response.As<DiskListDto>() ?? throw new InvalidOperationException("no disk payload");
        });

        await CheckAsync("admin NFS shares", async () =>
        {
            var response = await connection.RequestAsync(Commands.AdminNfsShares, timeout: TimeSpan.FromSeconds(60));
            _ = response.As<NfsShareListDto>() ?? throw new InvalidOperationException("no NFS share payload");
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

            // Range requests: what a media player uses for progressive playback.
            var rangeRequest = new HttpRequestMessage(HttpMethod.Get, "/hello.txt");
            rangeRequest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(7, 13);
            var rangeResponse = await http.SendAsync(rangeRequest);
            var rangeContent = await rangeResponse.Content.ReadAsStringAsync();
            Assert(rangeResponse.StatusCode == HttpStatusCode.PartialContent, $"range: {rangeResponse.StatusCode}");
            Assert(rangeContent == "content", $"range returned '{rangeContent}'");
            Assert(
                rangeResponse.Content.Headers.ContentRange?.ToString() == "bytes 7-13/14",
                $"content-range: {rangeResponse.Content.Headers.ContentRange}");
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

        await CheckAsync("packet tracing", async () =>
        {
            var lines = new List<string>();
            FrameChannel.TraceSink = line => lines.Add(line);
            try
            {
                using var memory = new MemoryStream();
                var channel = new FrameChannel(memory);
                await channel.WriteJsonAsync(Messages.Request("t1", Commands.SystemInfo));
                await channel.WriteBinaryAsync(5, new byte[] { 1, 2 });
                memory.Position = 0;
                await channel.ReadAsync();
                await channel.ReadAsync();
            }
            finally
            {
                FrameChannel.TraceSink = null;
            }

            Assert(lines.Count >= 4, $"only {lines.Count} trace line(s)");
        });

        await CheckAsync("web push encryption (RFC 8291)", () =>
        {
            var userPublic = Base64Url.Decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4");
            var auth = Base64Url.Decode("BTBZMqHH6r4Tts7J_aSIgg");
            var salt = Base64Url.Decode("DGv6ra1nlYgDCS1FRnbzlw");
            var senderPublic = Base64Url.Decode("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
            var senderPrivate = Base64Url.Decode("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw");
            var expected = Base64Url.Decode("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN");
            var ephemeral = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = senderPrivate,
                Q = new ECPoint
                {
                    X = senderPublic[1..33],
                    Y = senderPublic[33..65]
                }
            };
            var body = WebPush.Encrypt(
                userPublic,
                auth,
                Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"),
                salt,
                ephemeral);
            Assert(body.SequenceEqual(expected), "RFC 8291 example mismatch");
            return Task.CompletedTask;
        });

        await CheckAsync("web dashboard", async () =>
        {
            var webPort = GetFreePort();
            var passwordHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("test-password")));
            var totpSecret = Totp.GenerateSecret();
            using var web = new WebDashboard(
                serverCertificate,
                webPort,
                passwordHash,
                () => new[] { connection },
                _ => false,
                totpSecret: totpSecret);
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            };
            using var http = new HttpClient(handler) { BaseAddress = new Uri($"https://localhost:{webPort}/") };

            var pageResponse = await http.GetAsync("/");
            Assert(pageResponse.StatusCode == HttpStatusCode.OK, $"page failed: {pageResponse.StatusCode}");
            Assert(pageResponse.Headers.TryGetValues("Content-Security-Policy", out _), "CSP header missing");
            Assert(pageResponse.Headers.TryGetValues("X-Frame-Options", out _), "X-Frame-Options missing");
            Assert(pageResponse.Headers.TryGetValues("X-Content-Type-Options", out _), "nosniff header missing");
            var page = await pageResponse.Content.ReadAsStringAsync();
            Assert(page.Contains("Argus Web"), "page not served");

            using var gzipRequest = new HttpRequestMessage(HttpMethod.Get, "/");
            gzipRequest.Headers.AcceptEncoding.Add(new System.Net.Http.Headers.StringWithQualityHeaderValue("gzip"));
            using var gzipResponse = await http.SendAsync(gzipRequest);
            Assert(gzipResponse.Content.Headers.ContentEncoding.Contains("gzip"), "page not gzipped");
            await using (var gzip = new System.IO.Compression.GZipStream(
                             await gzipResponse.Content.ReadAsStreamAsync(),
                             System.IO.Compression.CompressionMode.Decompress))
            using (var gzipReader = new StreamReader(gzip, Encoding.UTF8))
            {
                var decompressed = await gzipReader.ReadToEndAsync();
                Assert(decompressed.Contains("Argus Web"), "gzip page mismatch");
            }

            var unauthorized = await http.GetAsync("/api/clients");
            Assert(unauthorized.StatusCode == HttpStatusCode.Unauthorized, $"expected 401, got {unauthorized.StatusCode}");

            var headResponse = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/"));
            Assert(headResponse.StatusCode == HttpStatusCode.OK, $"HEAD failed: {headResponse.StatusCode}");
            Assert((await headResponse.Content.ReadAsStringAsync()).Length == 0, "HEAD returned a body");
            Assert(headResponse.Content.Headers.ContentLength > 0, "HEAD has no content length");

            var withoutCode = await http.PostAsync(
                "/api/login",
                new StringContent("{\"password\":\"test-password\"}", Encoding.UTF8, "application/json"));
            Assert(withoutCode.StatusCode == HttpStatusCode.Unauthorized, $"2FA not requested: {withoutCode.StatusCode}");
            Assert((await withoutCode.Content.ReadAsStringAsync()).Contains("totpRequired"), "missing totpRequired flag");
            var wrongCode = await http.PostAsync(
                "/api/login",
                new StringContent("{\"password\":\"test-password\",\"code\":\"12345\"}", Encoding.UTF8, "application/json"));
            Assert(wrongCode.StatusCode == HttpStatusCode.Unauthorized, $"invalid 2FA code accepted: {wrongCode.StatusCode}");
            var login = await http.PostAsync(
                "/api/login",
                new StringContent("{\"password\":\"test-password\",\"code\":\"" + Totp.Compute(totpSecret) + "\",\"operator\":\"test-operator\"}", Encoding.UTF8, "application/json"));
            Assert(login.StatusCode == HttpStatusCode.OK, $"login failed: {login.StatusCode}");
            var token = System.Text.Json.JsonDocument.Parse(await login.Content.ReadAsStringAsync())
                .RootElement.GetProperty("token").GetString();
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var htmlNotFound = await http.GetAsync("/does-not-exist");
            Assert(htmlNotFound.StatusCode == HttpStatusCode.NotFound, "HTML 404 expected");
            Assert(htmlNotFound.Content.Headers.ContentType?.MediaType == "text/html", "404 is not HTML");
            var apiNotFound = await http.GetAsync("/api/does-not-exist");
            Assert(apiNotFound.Content.Headers.ContentType?.MediaType == "application/json", "API 404 is not JSON");

            var clients = await http.GetAsync("/api/clients");
            Assert(clients.StatusCode == HttpStatusCode.OK, $"clients failed: {clients.StatusCode}");

            var serverInfo = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("/api/server"));
            Assert(serverInfo.RootElement.TryGetProperty("readOnly", out _), "server info has no readOnly flag");

            var haState = await http.GetAsync("/api/ha/state");
            Assert(haState.StatusCode == HttpStatusCode.OK, $"ha state failed: {haState.StatusCode}");
            var haJson = System.Text.Json.JsonDocument.Parse(await haState.Content.ReadAsStringAsync());
            Assert(haJson.RootElement.TryGetProperty("online", out _), "ha state has no online count");
            Assert(
                haJson.RootElement.GetProperty("machines").EnumerateArray().Any(machine => machine.GetProperty("name").GetString() == connection.Hello?.Name),
                "ha state does not list the agent");

            var metaResponse = await http.GetAsync("/api/meta");
            Assert(metaResponse.StatusCode == HttpStatusCode.OK, $"meta failed: {metaResponse.StatusCode}");
            Assert((await metaResponse.Content.ReadAsStringAsync()).TrimStart().StartsWith("{"), "meta is not a JSON object");

            var pushKeyResponse = await http.GetAsync("/api/push/key");
            Assert(pushKeyResponse.StatusCode == HttpStatusCode.OK, $"push key failed: {pushKeyResponse.StatusCode}");
            var pushKeyJson = System.Text.Json.JsonDocument.Parse(await pushKeyResponse.Content.ReadAsStringAsync());
            var vapidPublicKey = pushKeyJson.RootElement.GetProperty("publicKey").GetString() ?? "";
            Assert(Base64Url.Decode(vapidPublicKey).Length == 65, "invalid VAPID public key");
            var subscribeResponse = await http.PostAsync(
                "/api/push/subscribe",
                new StringContent(
                    "{\"endpoint\":\"https://push.example.invalid/1\",\"keys\":{\"p256dh\":\"BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4\",\"auth\":\"BTBZMqHH6r4Tts7J_aSIgg\"}}",
                    Encoding.UTF8,
                    "application/json"));
            Assert(subscribeResponse.StatusCode == HttpStatusCode.OK, $"push subscribe failed: {subscribeResponse.StatusCode}");
            var unsubscribeResponse = await http.PostAsync(
                "/api/push/unsubscribe",
                new StringContent("{\"endpoint\":\"https://push.example.invalid/1\"}", Encoding.UTF8, "application/json"));
            Assert(unsubscribeResponse.StatusCode == HttpStatusCode.OK, $"push unsubscribe failed: {unsubscribeResponse.StatusCode}");

            // WebAuthn registration with a synthetic authenticator (ES256, attestation none).
            using var passkey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var passkeyParameters = passkey.ExportParameters(false);
            var credentialId = RandomNumberGenerator.GetBytes(16);
            var origin = $"https://localhost:{webPort}";

            static byte[] CborHeader(int major, int length)
            {
                if (length < 24) return new[] { (byte)((major << 5) | length) };
                if (length < 256) return new[] { (byte)((major << 5) | 24), (byte)length };
                return new[] { (byte)((major << 5) | 25), (byte)(length >> 8), (byte)length };
            }

            static byte[] BuildCoseKey(ECParameters key)
            {
                using var memory = new MemoryStream();
                memory.WriteByte(0xA5);
                memory.WriteByte(0x01); memory.WriteByte(0x02);
                memory.WriteByte(0x03); memory.WriteByte(0x26);
                memory.WriteByte(0x20); memory.WriteByte(0x01);
                memory.WriteByte(0x21); memory.Write(CborHeader(2, 32)); memory.Write(key.Q.X!);
                memory.WriteByte(0x22); memory.Write(CborHeader(2, 32)); memory.Write(key.Q.Y!);
                return memory.ToArray();
            }

            static byte[] BuildAuthData(string rpId, byte[] credId, ECParameters key, uint signCount, bool attested)
            {
                using var memory = new MemoryStream();
                memory.Write(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
                memory.WriteByte((byte)(attested ? 0x45 : 0x05)); // UP + UV (+ AT)
                memory.Write(new[] { (byte)(signCount >> 24), (byte)(signCount >> 16), (byte)(signCount >> 8), (byte)signCount });
                if (attested)
                {
                    memory.Write(new byte[16]);
                    memory.Write(new[] { (byte)(credId.Length >> 8), (byte)credId.Length });
                    memory.Write(credId);
                    memory.Write(BuildCoseKey(key));
                }

                return memory.ToArray();
            }

            static byte[] BuildAttestation(byte[] authData)
            {
                using var memory = new MemoryStream();
                memory.WriteByte(0xA3);
                memory.WriteByte(0x63); memory.Write("fmt"u8);
                memory.WriteByte(0x64); memory.Write("none"u8);
                memory.WriteByte(0x67); memory.Write("attStmt"u8);
                memory.WriteByte(0xA0);
                memory.WriteByte(0x68); memory.Write("authData"u8);
                memory.Write(CborHeader(2, authData.Length));
                memory.Write(authData);
                return memory.ToArray();
            }

            var registerOptions = await http.PostAsync("/api/passkey/register/options", new StringContent(""));
            Assert(registerOptions.StatusCode == HttpStatusCode.OK, $"passkey options failed: {registerOptions.StatusCode}");
            var registerOptionsJson = System.Text.Json.JsonDocument.Parse(await registerOptions.Content.ReadAsStringAsync()).RootElement;
            var registerChallenge = registerOptionsJson.GetProperty("challenge").GetString()!;
            var rpId = registerOptionsJson.GetProperty("rp").GetProperty("id").GetString()!;
            var registerClientData = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { type = "webauthn.create", challenge = registerChallenge, origin, crossOrigin = false });
            var registerAuthData = BuildAuthData(rpId, credentialId, passkeyParameters, 0, true);
            var registerVerify = await http.PostAsync(
                "/api/passkey/register/verify",
                new StringContent(
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        name = "Test passkey",
                        clientDataJSON = Base64Url.Encode(registerClientData),
                        attestationObject = Base64Url.Encode(BuildAttestation(registerAuthData))
                    }),
                    Encoding.UTF8,
                    "application/json"));
            Assert(registerVerify.StatusCode == HttpStatusCode.OK, $"passkey registration failed: {registerVerify.StatusCode} {await registerVerify.Content.ReadAsStringAsync()}");
            var passkeyList = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("/api/passkeys"));
            Assert(passkeyList.RootElement.GetArrayLength() >= 1, "passkey not listed");

            // Slack slash command: signed requests accepted, unsigned rejected.
            const string slackSecret = "slack-test-secret";
            web.SlackSigningSecret = slackSecret;
            var slackBody = "text=clients&user_name=tester";
            var slackTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var slackSignature = "v0=" + Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(slackSecret),
                Encoding.UTF8.GetBytes($"v0:{slackTimestamp}:{slackBody}"))).ToLowerInvariant();
            var slackRequest = new HttpRequestMessage(HttpMethod.Post, "/api/slack/command")
            {
                Content = new StringContent(slackBody, Encoding.UTF8, "application/x-www-form-urlencoded")
            };
            slackRequest.Headers.Add("X-Slack-Request-Timestamp", slackTimestamp);
            slackRequest.Headers.Add("X-Slack-Signature", slackSignature);
            var slackResponse = await http.SendAsync(slackRequest);
            Assert(slackResponse.StatusCode == HttpStatusCode.OK, $"slack command failed: {slackResponse.StatusCode}");

            var unsignedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/slack/command")
            {
                Content = new StringContent(slackBody, Encoding.UTF8, "application/x-www-form-urlencoded")
            };
            unsignedRequest.Headers.Add("X-Slack-Request-Timestamp", slackTimestamp);
            unsignedRequest.Headers.Add("X-Slack-Signature", "v0=deadbeef");
            var unsignedResponse = await http.SendAsync(unsignedRequest);
            Assert(unsignedResponse.StatusCode == HttpStatusCode.Unauthorized, $"unsigned slack command accepted: {unsignedResponse.StatusCode}");

            var mobilePage = await http.GetStringAsync("/mobile/");
            Assert(mobilePage.Contains("Argus Mobile"), "mobile page not served");
            var mobileManifest = await http.GetStringAsync("/mobile.webmanifest");
            Assert(mobileManifest.Contains("\"start_url\": \"/mobile/\""), "mobile manifest start_url missing");
            var icon = await http.GetAsync("/icon-192.png");
            Assert(icon.IsSuccessStatusCode, $"png icon failed: {icon.StatusCode}");
            Assert(icon.Content.Headers.ContentType?.MediaType == "image/png", "icon is not a PNG");
            Assert(icon.Headers.CacheControl?.MaxAge > TimeSpan.Zero, "icon is not cacheable");
            var favicon = await http.GetAsync("/favicon.ico");
            Assert(favicon.IsSuccessStatusCode, $"favicon failed: {favicon.StatusCode}");
            Assert(pageResponse.Headers.CacheControl?.NoStore == true, "page must not be cached");

            var clientName = Uri.EscapeDataString(connection.Hello!.Name);

            var auditedPath = Path.Combine(root, "web-audit").Replace("\\", "\\\\");
            var auditedCommand = await http.PostAsync(
                $"/api/client/{clientName}/command",
                new StringContent("{\"command\":\"fs.mkdir\",\"payload\":{\"path\":\"" + auditedPath + "\"}}", Encoding.UTF8, "application/json"));
            Assert(auditedCommand.StatusCode == HttpStatusCode.OK, $"web command failed: {auditedCommand.StatusCode}");
            var auditLines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "audit.log"));
            Assert(auditLines.Any(line => line.Contains("web.command") && line.Contains("test-operator")), "web command not audited");

            var stats = await http.GetAsync($"/api/client/{clientName}/stats");
            Assert(stats.StatusCode == HttpStatusCode.OK, $"stats failed: {stats.StatusCode}");
            var statsJson = System.Text.Json.JsonDocument.Parse(await stats.Content.ReadAsStringAsync());
            Assert(statsJson.RootElement.TryGetProperty("latencyMs", out _), "stats has no latency");
            Assert(statsJson.RootElement.TryGetProperty("bytesReceived", out _), "stats has no traffic counters");

            var latencyResponse = await http.PostAsync("/api/latency", new StringContent(""));
            Assert(latencyResponse.StatusCode == HttpStatusCode.OK, $"latency failed: {latencyResponse.StatusCode}");
            var latencyJson = System.Text.Json.JsonDocument.Parse(await latencyResponse.Content.ReadAsStringAsync());
            Assert(latencyJson.RootElement.GetArrayLength() >= 1, "no latency entry");
            Assert(latencyJson.RootElement[0].TryGetProperty("latencyMs", out _), "latency has no latencyMs");

            var screenshot = await http.GetAsync($"/api/client/{clientName}/screenshot?monitor=0&width=1280&quality=80");
            Assert(screenshot.IsSuccessStatusCode, $"screenshot failed: {screenshot.StatusCode}");
            Assert(screenshot.Content.Headers.ContentType?.MediaType == "image/png", "screenshot is not a PNG");

            var unknownDisconnect = await http.PostAsync("/api/client/does-not-exist/disconnect", new StringContent(""));
            Assert(unknownDisconnect.StatusCode == HttpStatusCode.NotFound, $"expected 404 for unknown client, got {unknownDisconnect.StatusCode}");

            // Resumable download: Range requests return 206 with the remaining bytes.
            var rangePath = Path.Combine(root, "range.txt");
            var rangeContent = Encoding.UTF8.GetBytes("0123456789abcdefghijklmnopqrstuvwxyz");
            await connection.RequestAsync(Commands.FileWriteText, new { path = rangePath, text = Encoding.UTF8.GetString(rangeContent) });
            var fullDownload = await http.GetByteArrayAsync($"/api/client/{clientName}/download?path={Uri.EscapeDataString(rangePath)}");
            Assert(fullDownload.SequenceEqual(rangeContent), "full download mismatch");
            using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/client/{clientName}/download?path={Uri.EscapeDataString(rangePath)}");
            rangeRequest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(10, null);
            var rangeResponse = await http.SendAsync(rangeRequest);
            Assert(rangeResponse.StatusCode == HttpStatusCode.PartialContent, $"expected 206, got {rangeResponse.StatusCode}");
            var partialDownload = await rangeResponse.Content.ReadAsByteArrayAsync();
            Assert(partialDownload.SequenceEqual(rangeContent.Skip(10)), "range download mismatch");

            var streamResponse = await http.GetAsync(
                $"/api/client/{clientName}/stream?monitor=0&width=1280&quality=55&fps=10",
                HttpCompletionOption.ResponseHeadersRead);
            Assert(streamResponse.IsSuccessStatusCode, $"stream failed: {streamResponse.StatusCode}");
            Assert(
                streamResponse.Content.Headers.ContentType?.MediaType == "multipart/x-mixed-replace",
                "not an MJPEG stream");
            await using (var liveStream = await streamResponse.Content.ReadAsStreamAsync())
            {
                var buffer = new byte[2048];
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var read = await liveStream.ReadAsync(buffer, timeout.Token);
                var text = Encoding.ASCII.GetString(buffer, 0, read);
                Assert(text.Contains("frame") || text.Contains("image/jpeg"), "no MJPEG part received");
            }

            streamResponse.Dispose();
            await Task.Delay(500);

            var h264Response = await http.GetAsync(
                $"/api/client/{clientName}/stream.h264?monitor=0&width=640&quality=55&fps=15",
                HttpCompletionOption.ResponseHeadersRead);
            Assert(h264Response.IsSuccessStatusCode, $"h264 stream failed: {h264Response.StatusCode}");
            await using (var raw = await h264Response.Content.ReadAsStreamAsync())
            {
                var sawAnnexB = false;
                var sawSps = false;
                for (var frameIndex = 0; frameIndex < 10 && !sawSps; frameIndex++)
                {
                    var header = new byte[5];
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await raw.ReadExactlyAsync(header.AsMemory(0, 5), timeout.Token);
                    var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
                    Assert(length > 0 && length < 4 * 1024 * 1024, $"invalid h264 frame length {length}");
                    var payload = new byte[length];
                    await raw.ReadExactlyAsync(payload, timeout.Token);
                    if (header[4] != 2)
                    {
                        continue; // JPEG fallback frame
                    }

                    Assert(payload.Length > 4 && payload[0] == 0 && payload[1] == 0 && (payload[2] == 1 || (payload[2] == 0 && payload[3] == 1)), "not an Annex B stream");
                    sawAnnexB = true;
                    for (var index = 0; index + 4 < payload.Length; index++)
                    {
                        if (payload[index] == 0 && payload[index + 1] == 0 && payload[index + 2] == 1 && (payload[index + 3] & 0x1F) == 7)
                        {
                            sawSps = true;
                            break;
                        }
                    }
                }

                Assert(sawAnnexB, "no H.264 frame received");
                Assert(sawSps, "no SPS NAL unit received");
            }

            h264Response.Dispose();

            var chatOutput = await http.GetAsync($"/api/client/{clientName}/chat/output?after=0");
            Assert(chatOutput.StatusCode == HttpStatusCode.OK, $"chat output failed: {chatOutput.StatusCode}");
            var chatJson = System.Text.Json.JsonDocument.Parse(await chatOutput.Content.ReadAsStringAsync());
            Assert(chatJson.RootElement.TryGetProperty("lines", out _), "chat output has no lines");
            var emptyChat = await http.PostAsync(
                $"/api/client/{clientName}/chat/send",
                new StringContent("{\"text\":\"\"}", Encoding.UTF8, "application/json"));
            Assert(emptyChat.StatusCode == HttpStatusCode.BadRequest, $"empty chat text accepted: {emptyChat.StatusCode}");

            var sessionsResponse = await http.GetAsync("/api/sessions");
            Assert(sessionsResponse.StatusCode == HttpStatusCode.OK, $"sessions failed: {sessionsResponse.StatusCode}");
            var sessionsJson = System.Text.Json.JsonDocument.Parse(await sessionsResponse.Content.ReadAsStringAsync());
            Assert(sessionsJson.RootElement.GetArrayLength() == 1, "expected one web session");
            Assert(sessionsJson.RootElement[0].GetProperty("current").GetBoolean(), "current session not flagged");
            Assert(sessionsJson.RootElement[0].GetProperty("operator").GetString() == "test-operator", "operator name not stored");
            var firstSessionId = sessionsJson.RootElement[0].GetProperty("id").GetString();

            var secondLogin = await http.PostAsync(
                "/api/login",
                new StringContent("{\"password\":\"test-password\",\"code\":\"" + Totp.Compute(totpSecret) + "\"}", Encoding.UTF8, "application/json"));
            Assert(secondLogin.StatusCode == HttpStatusCode.OK, $"second login failed: {secondLogin.StatusCode}");
            var secondToken = System.Text.Json.JsonDocument.Parse(await secondLogin.Content.ReadAsStringAsync())
                .RootElement.GetProperty("token").GetString();
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", secondToken);

            var twoSessions = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("/api/sessions"));
            Assert(twoSessions.RootElement.GetArrayLength() == 2, "second session not listed");
            var revoke = await http.PostAsync(
                "/api/sessions/revoke",
                new StringContent("{\"id\":\"" + firstSessionId + "\"}", Encoding.UTF8, "application/json"));
            Assert(revoke.StatusCode == HttpStatusCode.OK, $"revoke failed: {revoke.StatusCode}");

            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var revokedCheck = await http.GetAsync("/api/clients");
            Assert(revokedCheck.StatusCode == HttpStatusCode.Unauthorized, "revoked token still valid");

            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", secondToken);
            var currentSessionId = twoSessions.RootElement.EnumerateArray()
                .First(session => session.GetProperty("current").GetBoolean())
                .GetProperty("id").GetString();
            var revokeCurrent = await http.PostAsync(
                "/api/sessions/revoke",
                new StringContent("{\"id\":\"" + currentSessionId + "\"}", Encoding.UTF8, "application/json"));
            Assert(revokeCurrent.StatusCode == HttpStatusCode.BadRequest, $"current session revoke accepted: {revokeCurrent.StatusCode}");
            var revokeAll = await http.PostAsync("/api/sessions/revoke-all", new StringContent(""));
            Assert(revokeAll.StatusCode == HttpStatusCode.OK, $"revoke-all failed: {revokeAll.StatusCode}");

            var logout = await http.PostAsync("/api/logout", new StringContent(""));
            Assert(logout.StatusCode == HttpStatusCode.OK, $"logout failed: {logout.StatusCode}");
            var afterLogout = await http.GetAsync("/api/clients");
            Assert(afterLogout.StatusCode == HttpStatusCode.Unauthorized, "token still valid after logout");

            // Malformed requests must not take the dashboard down.
            var malformed = new[]
            {
                "GARBAGE\r\n\r\n",
                "GET\r\n\r\n",
                "GET / HTTP/1.1\r\nContent-Length: -5\r\n\r\n",
                "GET / HTTP/1.1\r\nContent-Length: abc\r\n\r\n",
                "GET / HTTP/1.1\r\n" + new string('A', 200_000) + "\r\n\r\n",
                "POST /api/login HTTP/1.1\r\nContent-Length: 10\r\n\r\nshort",
                "GET /\0 HTTP/1.1\r\nHost: x\r\n\r\n"
            };
            foreach (var payload in malformed)
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, webPort);
                using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost"
                });
                await ssl.WriteAsync(Encoding.ASCII.GetBytes(payload));
                await ssl.FlushAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    var buffer = new byte[1024];
                    while (await ssl.ReadAsync(buffer, timeout.Token) > 0)
                    {
                    }
                }
                catch
                {
                    // Timeout or reset is fine: the malformed request is just dropped.
                }
            }

            var alive = await http.GetAsync("/api/clients");
            Assert(alive.StatusCode == HttpStatusCode.Unauthorized, "dashboard stopped answering after malformed requests");

            // Oversized or negative bodies are rejected before any allocation.
            foreach (var (payload, expected) in new[]
            {
                ("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 2000000000\r\n\r\n", "413"),
                ("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: -5\r\n\r\n", "400")
            })
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, webPort);
                using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" });
                await ssl.WriteAsync(Encoding.ASCII.GetBytes(payload));
                await ssl.FlushAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var buffer = new byte[4096];
                var read = await ssl.ReadAsync(buffer, timeout.Token);
                var response = Encoding.ASCII.GetString(buffer, 0, read);
                Assert(response.Contains(expected), $"expected {expected}, got: {response.Split('\r')[0]}");
            }

            var aliveAfterBigBody = await http.GetAsync("/api/clients");
            Assert(aliveAfterBigBody.StatusCode == HttpStatusCode.Unauthorized, "dashboard stopped after a huge body");

            // Passkey login: a tampered assertion must be rejected, a valid one must open a session.
            async Task<(HttpStatusCode Status, string? Token)> PasskeyLoginAsync(bool tamper)
            {
                var optionsResponse = await http.PostAsync("/api/passkey/login/options", new StringContent(""));
                Assert(optionsResponse.StatusCode == HttpStatusCode.OK, $"passkey login options failed: {optionsResponse.StatusCode}");
                var optionsJson = System.Text.Json.JsonDocument.Parse(await optionsResponse.Content.ReadAsStringAsync()).RootElement;
                var challenge = optionsJson.GetProperty("challenge").GetString()!;
                var clientData = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { type = "webauthn.get", challenge, origin, crossOrigin = false });
                var authData = BuildAuthData(rpId, credentialId, passkeyParameters, tamper ? 99u : 2u, false);
                var signed = authData.Concat(SHA256.HashData(clientData)).ToArray();
                var signature = passkey.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
                if (tamper)
                {
                    authData[36] ^= 0xFF;
                }

                var verify = await http.PostAsync(
                    "/api/passkey/login/verify",
                    new StringContent(
                        System.Text.Json.JsonSerializer.Serialize(new
                        {
                            id = Base64Url.Encode(credentialId),
                            clientDataJSON = Base64Url.Encode(clientData),
                            authenticatorData = Base64Url.Encode(authData),
                            signature = Base64Url.Encode(signature)
                        }),
                        Encoding.UTF8,
                        "application/json"));
                string? token = null;
                if (verify.StatusCode == HttpStatusCode.OK)
                {
                    token = System.Text.Json.JsonDocument.Parse(await verify.Content.ReadAsStringAsync())
                        .RootElement.GetProperty("token").GetString();
                }

                return (verify.StatusCode, token);
            }

            var tamperedAssertion = await PasskeyLoginAsync(true);
            Assert(tamperedAssertion.Status == HttpStatusCode.Unauthorized, $"tampered passkey accepted: {tamperedAssertion.Status}");
            var passkeyLogin = await PasskeyLoginAsync(false);
            Assert(passkeyLogin.Status == HttpStatusCode.OK, $"passkey login failed: {passkeyLogin.Status}");
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", passkeyLogin.Token);
            var passkeyClients = await http.GetAsync("/api/clients");
            Assert(passkeyClients.StatusCode == HttpStatusCode.OK, "passkey session invalid");

            var deletePasskey = await http.PostAsync(
                "/api/passkey/delete",
                new StringContent("{\"id\":\"" + Base64Url.Encode(credentialId) + "\"}", Encoding.UTF8, "application/json"));
            Assert(deletePasskey.StatusCode == HttpStatusCode.OK, $"passkey delete failed: {deletePasskey.StatusCode}");
            var afterDelete = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("/api/passkeys"));
            Assert(
                !afterDelete.RootElement.EnumerateArray().Any(item => item.GetProperty("id").GetString() == Base64Url.Encode(credentialId)),
                "passkey not deleted");
        });

        await CheckAsync("lan discovery", async () =>
        {
            int port;
            using (var probe = new UdpClient(0))
            {
                port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
            }

            RemoteAdmin.Shared.LanDiscovery.Port = port;
            try
            {
                using var responder = new LanDiscoveryResponder(4444, 8443);
                var found = await RemoteAdmin.Shared.LanDiscovery.DiscoverAsync(TimeSpan.FromSeconds(3));
                Assert(found is not null && found.Value.AgentPort == 4444, "discovery failed");
            }
            finally
            {
                RemoteAdmin.Shared.LanDiscovery.Port = 47777;
            }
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
            Failures.Add($"{name}: {exception}");
            Console.WriteLine($"FAIL {name}: {exception}");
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

