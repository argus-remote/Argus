using System.IO.Compression;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using RemoteAdmin.Client;
using RemoteAdmin.Server;
using RemoteAdmin.Shared;

namespace RemoteAdmin.SelfTest;

/// <summary>
/// Dependency-free self checks (no test framework): protocol framing, PNG encoder,
/// certificates, endpoint parsing, deployment builder, read-only role, metadata store
/// and WebDAV path mapping. Run with: dotnet run --project src/RemoteAdmin.SelfTest
/// </summary>
internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main()
    {
        await FrameRoundTrip();
        PngEncoder();
        CertificateGeneration();
        EndpointParsing();
        ClientBuilderPackage();
        ReadOnlyRole();
        MetadataStore();
        WebDavPaths();
        TotpVectors();
        TransferCompression();
        LargeBinaryFrame();
        PdfReport();

        Console.WriteLine($"\n{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string name, Action test) => CheckAsync(name, () => { test(); return Task.CompletedTask; }).GetAwaiter().GetResult();

    private static async Task CheckAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine("  ok   " + name);
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine("  FAIL " + name + ": " + exception.Message);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task FrameRoundTrip()
    {
        await CheckAsync("frame: JSON + binary round trip", async () =>
        {
            var buffer = new MemoryStream();
            var writer = new FrameChannel(buffer);
            await writer.WriteJsonAsync(Messages.Request("1", Commands.SystemInfo, new { value = 42 }));
            await writer.WriteBinaryAsync(Commands.ScreenChannel, new byte[] { 1, 2, 3, 4 });

            buffer.Position = 0;
            var reader = new FrameChannel(buffer);
            var json = await reader.ReadAsync();
            var binary = await reader.ReadAsync();
            Assert(json?.Json?.Command == Commands.SystemInfo, "command lost");
            Assert(binary?.Channel == Commands.ScreenChannel, "channel lost");
            Assert(binary!.Data!.SequenceEqual(new byte[] { 1, 2, 3, 4 }), "binary payload lost");
        });

        await CheckAsync("frame: large JSON is brotli-compressed and restored", async () =>
        {
            var buffer = new MemoryStream();
            var writer = new FrameChannel(buffer);
            var big = new { text = new string('x', 5000) };
            await writer.WriteJsonAsync(Messages.Request("2", Commands.SystemInfo, big));

            buffer.Position = 0;
            var reader = new FrameChannel(buffer);
            var read = await reader.ReadAsync();
            Assert(read?.Json?.Payload?.GetProperty("text").GetString() == new string('x', 5000), "large payload mismatch");
        });
    }

    private static void PngEncoder()
    {
        Check("png: signature, dimensions and pixel data", () =>
        {
            var width = 4;
            var height = 2;
            var rgb = new byte[width * height * 3];
            for (var i = 0; i < rgb.Length; i++)
            {
                rgb[i] = (byte)(i * 7);
            }

            var png = Png.Encode(rgb, width, height);
            Assert(png.Length > 8 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47, "not a PNG");
            var pngWidth = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            var pngHeight = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            Assert(pngWidth == width && pngHeight == height, $"dimensions {pngWidth}x{pngHeight}");

            // Find IDAT and inflate it: filter byte + row per scanline.
            var position = 8;
            while (position < png.Length)
            {
                var length = (png[position] << 24) | (png[position + 1] << 16) | (png[position + 2] << 8) | png[position + 3];
                var type = System.Text.Encoding.ASCII.GetString(png, position + 4, 4);
                if (type == "IDAT")
                {
                    using var compressed = new MemoryStream(png, position + 8, length);
                    using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
                    using var raw = new MemoryStream();
                    zlib.CopyTo(raw);
                    var data = raw.ToArray();
                    Assert(data.Length == height * (1 + width * 3), "unexpected IDAT size");
                    Assert(data[0] == 0, "missing filter byte");
                    Assert(data[1] == rgb[0] && data[2] == rgb[1] && data[3] == rgb[2], "pixel mismatch");
                    return;
                }

                position += 8 + length + 4;
            }

            throw new InvalidOperationException("no IDAT chunk");
        });
    }

    private static void CertificateGeneration()
    {
        Check("certificate: self-signed fingerprint and reload", () =>
        {
            using var certificate = Certificates.CreateSelfSigned();
            var fingerprint = Certificates.Fingerprint(certificate);
            Assert(fingerprint.Length == 64, "fingerprint length");
            Assert(certificate.HasPrivateKey, "no private key");

            var path = Path.Combine(Path.GetTempPath(), $"argus-cert-{Guid.NewGuid():N}.pfx");
            try
            {
                using var created = Certificates.LoadOrCreate(path);
                using var loaded = Certificates.LoadOrCreate(path);
                Assert(Certificates.Fingerprint(created) == Certificates.Fingerprint(loaded), "reload changed the certificate");
            }
            finally
            {
                File.Delete(path);
            }
        });

        Check("certificate: CA signs a client certificate", () =>
        {
            using var authority = Certificates.CreateCertificateAuthority();
            using var client = Certificates.CreateClientCertificateSignedBy(authority);
            Assert(Certificates.ChainsTo(client, authority), "client does not chain to the CA");
        });
    }

    private static void EndpointParsing()
    {
        Check("endpoint: host, host:port, [ipv6]:port", () =>
        {
            Assert(EndpointParser.TryParse("example.net", out var host1, out var port1) && host1 == "example.net" && port1 == 4444, "plain host");
            Assert(EndpointParser.TryParse("example.net:5555", out var host2, out var port2) && host2 == "example.net" && port2 == 5555, "host:port");
            Assert(EndpointParser.TryParse("[2001:db8::1]:4444", out var host3, out var port3) && host3 == "2001:db8::1" && port3 == 4444, "ipv6 with port");
            Assert(EndpointParser.TryParse("2001:db8::1", out var host4, out _) && host4 == "2001:db8::1", "bare ipv6");
        });
    }

    private static void ClientBuilderPackage()
    {
        Check("builder: Windows package (.bat/.vbs) is complete", () =>
        {
            using var certificate = Certificates.CreateSelfSigned();
            var config = new ServerConfig { Port = 4444, Psk = "test-psk" };
            var request = new ClientBuilder.BuildRequest(
                "test-machine", new[] { "server.example:4444" }, null, null, false,
                null, "startup", true, 0, false, false, "Argus.Agent-test", "windows",
                5000, null, null, "RemoteAdmin.Client.exe", "ArgusAgent", true, true);
            var result = ClientBuilder.Build(request, config, certificate, null, null);
            using var zip = new ZipArchive(new MemoryStream(result.Zip), ZipArchiveMode.Read);
            var names = zip.Entries.Select(entry => entry.FullName).ToHashSet();
            foreach (var expected in new[] { "client.json", "install.bat", "install.vbs", "uninstall.bat", "uninstall.vbs", "launcher.vbs", "keepalive.vbs", "LISEZMOI.txt" })
            {
                Assert(names.Contains(expected), "missing " + expected);
            }

            var clientJson = ReadEntry(zip, "client.json");
            using var document = System.Text.Json.JsonDocument.Parse(clientJson);
            Assert(document.RootElement.GetProperty("hosts")[0].GetString() == "server.example:4444", "host not written");
            Assert(document.RootElement.GetProperty("psk").GetString() == "test-psk", "server PSK not used");

            foreach (var entry in zip.Entries.Where(entry => entry.FullName.EndsWith(".bat") || entry.FullName.EndsWith(".vbs")))
            {
                var text = ReadEntry(zip, entry.FullName);
                Assert(!text.Contains("@@"), "unresolved token in " + entry.FullName);
            }
        });

        Check("builder: Linux package is complete", () =>
        {
            using var certificate = Certificates.CreateSelfSigned();
            var config = new ServerConfig { Port = 4444 };
            var request = new ClientBuilder.BuildRequest(
                "srv", new[] { "server.example:4444" }, null, null, false,
                null, "systemd", true, 0, false, false, null, "linux");
            var result = ClientBuilder.Build(request, config, certificate, null, null);
            using var zip = new ZipArchive(new MemoryStream(result.Zip), ZipArchiveMode.Read);
            var names = zip.Entries.Select(entry => entry.FullName).ToHashSet();
            foreach (var expected in new[] { "client.json", "install-agent.sh", "uninstall-agent.sh", "keepalive.sh", "argus-agent.service" })
            {
                Assert(names.Contains(expected), "missing " + expected);
            }
        });
    }

    private static string ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidOperationException("missing " + name);
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static void ReadOnlyRole()
    {
        Check("role: read-only blocks writes and allows reads", () =>
        {
            var config = new ServerConfig { ReadOnly = true };
            Assert(!WebApi.IsAllowedInRole(config, Commands.ProcessKill), "kill allowed");
            Assert(!WebApi.IsAllowedInRole(config, Commands.FileDelete), "delete allowed");
            Assert(!WebApi.IsAllowedInRole(config, Commands.ShellWrite), "shell allowed");
            Assert(WebApi.IsAllowedInRole(config, Commands.ProcessList), "list blocked");
            Assert(WebApi.IsAllowedInRole(config, Commands.FileList), "fs.list blocked");
            Assert(WebApi.IsAllowedInRole(new ServerConfig { ReadOnly = false }, Commands.ProcessKill), "full role should allow kill");
        });
    }

    private static void MetadataStore()
    {
        Check("meta: favorites, tags and notes persist", () =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"argus-meta-{Guid.NewGuid():N}.json");
            try
            {
                var store = new MachineMetaStore(path);
                store.Set("machine-a", true, new[] { "prod", "web" }, "note");
                var reloaded = new MachineMetaStore(path);
                var entry = reloaded.Get("machine-a");
                Assert(entry.Favorite && entry.Tags.SequenceEqual(new[] { "prod", "web" }) && entry.Notes == "note", "metadata not persisted");
                Assert(!reloaded.Get("machine-b").Favorite, "unknown machine should be empty");
            }
            finally
            {
                File.Delete(path);
            }
        });
    }

    private static void WebDavPaths()
    {
        Check("webdav: path mapping keeps the root separator", () =>
        {
            Assert(WebDavServer.MapPath(@"C:\share", "/a/b") == @"C:\share\a\b", "windows mapping");
            Assert(WebDavServer.MapPath("/srv/share", "/a/b") == "/srv/share/a/b", "linux mapping");
            Assert(WebDavServer.MapPath("/srv/share", "/") == "/srv/share", "root mapping");
        });

        Check("webdav: traversal attempts are rejected", () =>
        {
            foreach (var attempt in new[] { "/../etc", "/a/%2e%2e/b", "/a%5c..%5cb", "/a/.." })
            {
                var rejected = false;
                try
                {
                    WebDavServer.MapPath(@"C:\share", attempt);
                }
                catch (UnauthorizedAccessException)
                {
                    rejected = true;
                }

                Assert(rejected, "not rejected: " + attempt);
            }
        });
    }

    private static void TotpVectors()
    {
        // RFC 6238 appendix B (SHA-1, secret "12345678901234567890").
        var base32Secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        Check("totp: RFC 6238 code at t=59", () =>
            Assert(Totp.Compute(base32Secret, DateTimeOffset.FromUnixTimeSeconds(59)) == "287082", Totp.Compute(base32Secret, DateTimeOffset.FromUnixTimeSeconds(59))));
        Check("totp: RFC 6238 code at t=1111111109", () =>
            Assert(Totp.Compute(base32Secret, DateTimeOffset.FromUnixTimeSeconds(1111111109)) == "081804", "wrong code"));
        Check("totp: validation accepts the current window and rejects others", () =>
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(1234567890);
            Assert(Totp.Validate(base32Secret, "005924", at), "valid code rejected");
            Assert(!Totp.Validate(base32Secret, "000000", at), "invalid code accepted");
            Assert(!Totp.Validate(base32Secret, "", at), "empty code accepted");
        });
    }

    private static void TransferCompression()
    {
        Check("transfer: gzip chunk round trip", () =>
        {
            var data = System.Text.Encoding.UTF8.GetBytes(string.Join(",", Enumerable.Range(0, 5000)));
            var compressed = RemoteAdmin.Shared.TransferCompression.Compress(data);
            var restored = RemoteAdmin.Shared.TransferCompression.Decompress(compressed);
            Assert(restored.SequenceEqual(data), "payload mismatch");
            Assert(compressed.Length < data.Length, "not compressed");
        });
    }

    private static void LargeBinaryFrame()
    {
        Check("frame: 1 MB binary payload round trip", () =>
        {
            var payload = new byte[1024 * 1024];
            Random.Shared.NextBytes(payload);
            var buffer = new MemoryStream();
            var writer = new FrameChannel(buffer);
            writer.WriteBinaryAsync(Commands.FirstFileChannel, payload, CancellationToken.None).GetAwaiter().GetResult();
            buffer.Position = 0;
            var reader = new FrameChannel(buffer);
            var frame = reader.ReadAsync().GetAwaiter().GetResult();
            Assert(frame?.Channel == Commands.FirstFileChannel, "channel mismatch");
            Assert(frame!.Data!.SequenceEqual(payload), "payload corrupted");
        });
    }

    private static void PdfReport()
    {
        Check("pdf: header, objects, table and trailer", () =>
        {
            var report = new PdfReport("ARGUS test report", "self test");
            report.Heading("Section");
            report.KeyValue("Machine", "test-machine");
            report.Text(new string('x', 300));
            report.Table(
                new[] { "PID", "Name", "Memory" },
                new[] { new[] { "1234", "example", "42 MB" } },
                new[] { 50f, 150f, 100f });
            var bytes = report.ToArray();
            var text = System.Text.Encoding.ASCII.GetString(bytes);
            Assert(bytes.Length > 500, "pdf too small");
            Assert(text.StartsWith("%PDF-1.4"), "missing pdf header");
            Assert(text.TrimEnd().EndsWith("%%EOF"), "missing pdf trailer");
            Assert(text.Contains("/Type /Catalog") && text.Contains("/Type /Pages"), "missing pdf objects");
            Assert(text.Contains("/BaseFont /Helvetica"), "missing font object");
            Assert(text.Contains("xref"), "missing xref table");
        });

        Check("leaks: trend detects steady growth and ignores flat series", () =>
        {
            var rising = Enumerable.Range(0, 12).Select(index => 100L * 1024 * 1024 + index * 8L * 1024 * 1024).ToArray();
            var (slope, r2) = LeakAnalyzer.LinearTrend(rising);
            Assert(slope > 7L * 1024 * 1024, "growth slope not detected");
            Assert(r2 > 0.99, "growth fit too low");
            var flat = Enumerable.Repeat(50L * 1024 * 1024, 12).ToArray();
            Assert(LeakAnalyzer.LinearTrend(flat).R2 == 0, "flat series has no trend");
        });

        Check("sudo: destructive commands need re-auth, reads do not", () =>
        {
            Assert(WebApi.RequiresSudo(Commands.Power), "power must require sudo");
            Assert(WebApi.RequiresSudo(Commands.ProcessKill), "kill must require sudo");
            Assert(WebApi.RequiresSudo(Commands.AdminShell), "admin shell must require sudo");
            Assert(!WebApi.RequiresSudo(Commands.ProcessList), "process list is read-only");
            Assert(!WebApi.RequiresSudo(Commands.AdminUsersList), "users list is read-only");
            Assert(!WebApi.RequiresSudo(Commands.SystemInfo), "sys info is read-only");
        });

        Check("audit: secrets are redacted", () =>
        {
            Assert(AuditLog.Redact("psk=abc123 token: xyz") == "psk=*** token=***", "secrets not redacted");
            Assert(AuditLog.Redact("password='hunter 2'") == "password=***", "quoted secret not redacted");
            Assert(AuditLog.Redact("machine: web01, cmd: proc.list") == "machine: web01, cmd: proc.list", "plain text altered");
        });

        Check("networks: CIDR allow-list accepts and rejects addresses", () =>
        {
            var networks = new List<string> { "10.0.0.0/8", "10.1.2.50", "::1/128" };
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("10.1.2.3"), networks), "10/8 should match");
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("10.1.2.50"), networks), "exact IP should match");
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("::1"), networks), "IPv6 loopback should match");
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("::ffff:10.1.2.3"), networks), "IPv4-mapped address should match 10/8");
            Assert(!NetworkAllowList.IsAllowed(IPAddress.Parse("172.16.0.1"), networks), "172.16 should not match");
            Assert(NetworkAllowList.IsAllowed(IPAddress.Parse("172.16.0.1"), Array.Empty<string>()), "empty list allows all");
            Assert(!NetworkAllowList.IsAllowed(null, networks), "null address is rejected when a list is set");
        });
    }
}
