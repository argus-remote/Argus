using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    private const int ProcessExtensionPointDisablePolicy = 6;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref uint buffer, IntPtr length);

    /// <summary>Blocks AppInit_DLLs / extension-point injection where the OS allows it.</summary>
    private static void ApplyProcessMitigations()
    {
        try
        {
            uint disableExtensionPoints = 1;
            SetProcessMitigationPolicy(ProcessExtensionPointDisablePolicy, ref disableExtensionPoints, sizeof(uint));
        }
        catch
        {
            // Mitigations are best effort.
        }
    }

    private static async Task<int> Main(string[] args)
    {
        ApplyProcessMitigations();
        if (args.Any(argument => string.Equals(argument, "--version", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("Argus agent " + RemoteAdmin.Shared.Versions.Agent);
            return 0;
        }

        if (args.Any(argument => string.Equals(argument, "--detach", StringComparison.OrdinalIgnoreCase)))
        {
            return Detach(args);
        }

        // Capture and input injection work in physical pixels only when the process is DPI aware.
        try
        {
            SetProcessDPIAware();
        }
        catch
        {
            // Not fatal: the agent just works with scaled coordinates.
        }

        Console.Title = "RemoteAdmin Client";
        var config = AgentConfig.Load(args);
        config.ProtectSecrets();
        AdminTools.LimitSelf(config.MaxMemoryMb);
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
                var uninstall = Path.Combine(AppContext.BaseDirectory, "uninstall-client.vbs");
                if (File.Exists(uninstall))
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & cscript //nologo \"{uninstall}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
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
        if (!string.IsNullOrWhiteSpace(config.Priority))
        {
            try
            {
                Process.GetCurrentProcess().PriorityClass = Enum.Parse<ProcessPriorityClass>(config.Priority, true);
            }
            catch
            {
                // Invalid priority: keep the default.
            }
        }

        Mutex? singleInstance = null;
        if (!string.IsNullOrWhiteSpace(config.Mutex))
        {
            singleInstance = new Mutex(true, config.Mutex, out var createdNew);
            if (!createdNew)
            {
                Console.WriteLine("[!] Another RemoteAdmin client instance is already running.");
                singleInstance.Dispose();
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

    /// <summary>Relaunches the agent in its own console window so closing the original terminal does not stop it.</summary>
    private static int Detach(string[] args)
    {
        var executable = Environment.ProcessPath
                         ?? throw new InvalidOperationException("Cannot determine the executable path");
        var forwarded = args
            .Where(argument => !string.Equals(argument, "--detach", StringComparison.OrdinalIgnoreCase))
            .Select(Quote)
            .ToArray();

        var command = $"start \"RemoteAdmin Client\" /D \"{AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)}\" \"{executable}\" {string.Join(" ", forwarded)}";
        Process.Start(new ProcessStartInfo("cmd.exe", "/c " + command)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        Console.WriteLine("RemoteAdmin Client started in its own window.");
        return 0;
    }

    private static string Quote(string argument) =>
        argument.Length > 0 && (argument.Contains(' ') || argument.Contains('"'))
            ? "\"" + argument.Replace("\"", "\\\"") + "\""
            : argument;
}
