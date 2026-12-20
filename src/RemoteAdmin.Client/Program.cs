using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int awareness);

    /// <summary>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 (-4).</summary>
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    /// <summary>
    /// Per-monitor DPI awareness: capture, monitor bounds and cursor positions stay in
    /// physical pixels on every monitor, including mixed-DPI setups. Falls back on older Windows.
    /// </summary>
    private static void EnableDpiAwareness()
    {
        try
        {
            if (SetProcessDpiAwarenessContext(PerMonitorAwareV2))
            {
                return;
            }
        }
        catch
        {
            // Older Windows: try the next API.
        }

        try
        {
            if (SetProcessDpiAwareness(2) == 0) // PROCESS_PER_MONITOR_DPI_AWARE
            {
                return;
            }
        }
        catch
        {
            // Windows 7: fall back on the legacy call.
        }

        try
        {
            SetProcessDPIAware();
        }
        catch
        {
            // Not fatal: the agent just works with scaled coordinates.
        }
    }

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
        EnableDpiAwareness();

        Console.Title = "RemoteAdmin Client";
        // A UI error in a dialog thread must not take the agent down.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) =>
        {
            try
            {
                Console.WriteLine("[!] UI error: " + eventArgs.Exception.Message);
            }
            catch
            {
                // No console: ignore.
            }
        };
        var config = AgentConfig.Load(args);
        config.ProtectSecrets();
        AdminTools.LimitSelf(config.MaxMemoryMb);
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

        // "--takeover": started elevated by a running instance; wait for it to release the mutex.
        var takeover = args.Any(argument => string.Equals(argument, "--takeover", StringComparison.OrdinalIgnoreCase));
        var elevated = AdminTools.IsElevated;
        Mutex? singleInstance = null;
        if (!string.IsNullOrWhiteSpace(config.Mutex))
        {
            singleInstance = new Mutex(false, config.Mutex);
            var acquired = false;
            try
            {
                acquired = singleInstance.WaitOne(takeover ? TimeSpan.FromSeconds(60) : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                // The previous instance died while holding the mutex: it is ours now.
                acquired = true;
            }

            if (!acquired && elevated)
            {
                // Administrator rights always win: ask the standard instance to stop, then wait for the mutex.
                try
                {
                    using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, config.Mutex + ".elevate");
                    signal.Set();
                    acquired = singleInstance.WaitOne(TimeSpan.FromSeconds(30));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                catch
                {
                    // The hand-over is best effort.
                }
            }

            if (!acquired)
            {
                Console.WriteLine("[!] Another RemoteAdmin client instance is already running.");
                singleInstance.Dispose();
                return 0;
            }

            if (elevated)
            {
                // Once elevated: keep admin rights at every logon (scheduled task, no UAC prompt).
                _ = Task.Run(AdminTools.EnsureElevatedAutostart);
            }
            else
            {
                // Yield to an elevated instance that starts later (for example the logon task).
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, config.Mutex + ".elevate");
                        if (signal.WaitOne(TimeSpan.FromMinutes(10)))
                        {
                            Environment.Exit(0);
                        }
                    }
                    catch
                    {
                        // The yield mechanism is best effort.
                    }
                });
            }
        }

        try
        {
            var endpoints = config.GetEndpoints();
            if (endpoints.Any(endpoint => endpoint.Host.Equals("auto", StringComparison.OrdinalIgnoreCase)))
            {
                Console.WriteLine("[*] Discovering the server on the LAN…");
                if (await RemoteAdmin.Shared.LanDiscovery.DiscoverAsync(TimeSpan.FromSeconds(3)) is { } found)
                {
                    Console.WriteLine($"[+] Server found: {found.Host}:{found.AgentPort}");
                    endpoints = endpoints
                        .Select(endpoint => endpoint.Host.Equals("auto", StringComparison.OrdinalIgnoreCase)
                            ? (found.Host, found.AgentPort)
                            : endpoint)
                        .ToArray();
                }
                else
                {
                    Console.WriteLine("[-] No server answered the discovery.");
                }
            }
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
