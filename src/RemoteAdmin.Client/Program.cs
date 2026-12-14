using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    private static async Task<int> Main(string[] args)
    {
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
            while (!shutdown.IsCancellationRequested)
            {
                var (host, port) = endpoints[endpointIndex % endpoints.Length];
                endpointIndex++;

                try
                {
                    await using var connection = await ClientConnection.ConnectAsync(config, host, port, shutdown.Token);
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

                try
                {
                    await Task.Delay(reconnectDelay, shutdown.Token);
                }
                catch (OperationCanceledException)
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
