using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Any(argument => argument is "--help" or "-h" or "/?"))
        {
            Console.WriteLine("""
Argus agent - remote administration

Usage: argus-agent [options]

  --server host:port        server address (TCP, or ws://host:port/agent-ws)
  --fingerprint HEX         pinned server certificate SHA-256 (pinned on first use otherwise)
  --psk KEY                 pre-shared key (or ARGUS_PSK)
  --name TAG                machine name shown in the dashboard
  --mutex NAME              single-instance lock name
  --client-cert PATH        mTLS client certificate (default client.pfx)
  --fingerprint HEX         server certificate pin
  --reconnect-delay MS      delay between attempts (default 5000)
  --ipv6-only               force IPv6
  --guest                   guest mode (read-only commands)
  --shuffle-hosts           try the hosts in random order
  --proxy URL               outbound HTTP proxy
  --doh URL                 DNS-over-HTTPS endpoint
  --priority LEVEL          process priority (Idle, BelowNormal, Normal…)
  --trace                   log every protocol frame to trace.log
  --detach                  run in the background
  --version                 print the version
  --help                    this text

Settings are read from client.json next to the executable.
""");
            return 0;
        }

        if (args.Any(argument => string.Equals(argument, "--version", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("Argus agent " + RemoteAdmin.Shared.Versions.Agent + " (linux)");
            return 0;
        }

        if (args.Any(argument => string.Equals(argument, "--detach", StringComparison.OrdinalIgnoreCase)))
        {
            return Detach(args);
        }

        Console.Title = "Argus Agent";
        var config = AgentConfig.Load(args);
        if (config.Trace)
        {
            try
            {
                var writer = new StreamWriter(Path.Combine(AppContext.BaseDirectory, "trace.log"), true) { AutoFlush = true };
                RemoteAdmin.Shared.FrameChannel.TraceSink = line => writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}");
            }
            catch
            {
                // Tracing is optional.
            }
        }

        if (config.LogToFile)
        {
            try
            {
                var logPath = Path.Combine(AppContext.BaseDirectory, "agent.log");
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 5 * 1024 * 1024)
                {
                    File.Move(logPath, logPath + ".1", true);
                }

                var writer = new StreamWriter(logPath, true) { AutoFlush = true };
                Console.SetOut(writer);
                Console.SetError(writer);
            }
            catch
            {
                // Keep the console output on error.
            }
        }

        if (config.ExpiresAfterDays > 0)
        {
            var marker = Path.Combine(AppContext.BaseDirectory, "installed.date");
            DateTimeOffset installed;
            if (!File.Exists(marker))
            {
                installed = DateTimeOffset.Now;
                try
                {
                    File.WriteAllText(marker, installed.ToString("O"));
                }
                catch
                {
                    // Marker is best effort.
                }
            }
            else if (!DateTimeOffset.TryParse(File.ReadAllText(marker), out installed))
            {
                installed = DateTimeOffset.Now;
            }

            if (DateTimeOffset.Now - installed > TimeSpan.FromDays(config.ExpiresAfterDays))
            {
                Console.WriteLine("[!] This deployment expired - uninstalling.");
                var uninstall = Path.Combine(AppContext.BaseDirectory, "uninstall-agent.sh");
                if (File.Exists(uninstall))
                {
                    Process.Start(new ProcessStartInfo("setsid", $"/bin/bash \"{uninstall}\"") { CreateNoWindow = true, UseShellExecute = false });
                }
                else
                {
                    try
                    {
                        File.Delete(Path.Combine(AppContext.BaseDirectory, "client.json"));
                    }
                    catch
                    {
                        // Nothing else to clean up.
                    }
                }

                return 3;
            }
        }

        if (!string.IsNullOrWhiteSpace(config.Priority) && OperatingSystem.IsLinux())
        {
            try
            {
                var nice = config.Priority.ToLowerInvariant() switch
                {
                    "idle" => 19,
                    "belownormal" => 10,
                    "abovenormal" => -5,
                    "high" => -10,
                    "realtime" => -20,
                    _ => 0
                };
                if (nice != 0)
                {
                    Platform.Exec("renice", new[] { nice.ToString(), "-p", Environment.ProcessId.ToString() }, timeoutMs: 5000);
                }
            }
            catch
            {
                // Invalid priority: keep the default.
            }
        }

        FileStream? singleInstance = null;
        if (!string.IsNullOrWhiteSpace(config.Mutex))
        {
            try
            {
                var lockPath = Path.Combine(Path.GetTempPath(), "argus-" + Math.Abs(config.Mutex.GetHashCode()) + ".lock");
                singleInstance = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Console.WriteLine("[!] Another Argus agent instance is already running.");
                return 0;
            }
        }

        try
        {
            var endpoints = config.GetEndpoints();
            if (config.ShuffleHosts && endpoints.Length > 1)
            {
                endpoints = endpoints.OrderBy(_ => Random.Shared.Next()).ToArray();
            }

            if (endpoints.Length == 0)
            {
                Console.WriteLine("[-] No server endpoint configured.");
                return 1;
            }

            var reconnectDelay = TimeSpan.FromMilliseconds(Math.Clamp(config.ReconnectDelayMs, 500, 600_000));
            using var shutdown = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                shutdown.Cancel();
            };

            using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                shutdown.Cancel();
            });

            var endpointIndex = 0;
            var failures = 0;
            while (!shutdown.IsCancellationRequested)
            {
                var (host, port) = endpoints[endpointIndex % endpoints.Length];
                endpointIndex++;

                try
                {
                    await using var connection = await ClientConnection.ConnectAsync(config, host, port, shutdown.Token);
                    failures = 0;
                    Console.WriteLine($"[+] Connected to {host}:{port}");
                    await connection.RunAsync();
                    Console.WriteLine("[-] Disconnected");
                }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    Console.WriteLine($"[-] {host}:{port} - {exception.Message}");
                }

                // Kill switch: a changed server certificate must stop the agent, not loop forever.
                if (ClientConnection.ServerCertificateMismatch)
                {
                    Console.WriteLine("[!] The server certificate changed - agent stopped.");
                    try
                    {
                        File.WriteAllText(
                            Path.Combine(AppContext.BaseDirectory, "certificate-mismatch.txt"),
                            $"The pinned server certificate did not match at {DateTime.Now:O}.{Environment.NewLine}" +
                            "Update client.json with the new fingerprint only if the change is legitimate." + Environment.NewLine);
                    }
                    catch
                    {
                        // Marker file is best effort.
                    }

                    return 2;
                }

                // Exponential backoff with jitter, capped at one minute.
                failures++;
                var backoff = reconnectDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failures - 1, 5));
                var jittered = Math.Min(backoff, 60_000) * (0.75 + Random.Shared.NextDouble() * 0.5);
                if (await DelayUnlessNetworkChangeAsync(TimeSpan.FromMilliseconds(jittered), shutdown.Token))
                {
                    Console.WriteLine("[*] Network interface changed - reconnecting now.");
                }
                else if (shutdown.IsCancellationRequested)
                {
                    break;
                }
            }

            return 0;
        }
        finally
        {
            singleInstance?.Dispose();
        }
    }

    /// <summary>Waits for the delay, but wakes up early when a network interface changes.</summary>
    private static async Task<bool> DelayUnlessNetworkChangeAsync(TimeSpan delay, CancellationToken shutdown)
    {
        using var networkChanged = new CancellationTokenSource();
        void OnAddressChanged(object? sender, EventArgs args)
        {
            try
            {
                networkChanged.Cancel();
            }
            catch
            {
                // Already cancelled.
            }
        }

        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnAddressChanged;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdown, networkChanged.Token);
            await Task.Delay(delay, linked.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return !shutdown.IsCancellationRequested;
        }
        finally
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        }
    }

    /// <summary>Relaunches the agent in its own session so closing the terminal does not stop it.</summary>
    private static int Detach(string[] args)
    {
        var executable = Environment.ProcessPath
                         ?? throw new InvalidOperationException("Cannot determine the executable path");
        var forwarded = args
            .Where(argument => !string.Equals(argument, "--detach", StringComparison.OrdinalIgnoreCase))
            .Select(Platform.Escape)
            .ToArray();

        Process.Start(new ProcessStartInfo(
            "setsid",
            $"/bin/bash -c \"nohup '{executable}' {string.Join(" ", forwarded)} >> '{AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)}/agent.log' 2>&1 &\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        Console.WriteLine("Argus agent started in the background.");
        return 0;
    }
}
