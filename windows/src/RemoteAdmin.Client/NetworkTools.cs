using System.Diagnostics;
using System.Net;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Active network connections and small diagnostic helpers.</summary>
internal static class NetworkTools
{
    public static NetworkConnectionListDto Connections()
    {
        var connections = new List<NetworkConnectionDto>();
        var processNames = new Dictionary<int, string>();

        var startInfo = new ProcessStartInfo("netstat.exe", "-ano")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not run netstat.exe");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(15000);

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
            {
                continue;
            }

            var protocol = parts[0].Trim();
            if (protocol is not ("TCP" or "UDP"))
            {
                continue;
            }

            var local = parts[1];
            var remote = parts[2];
            string state;
            string pidText;
            if (protocol == "TCP" && parts.Length >= 5)
            {
                state = parts[3];
                pidText = parts[4];
            }
            else
            {
                state = "";
                pidText = parts[3];
            }

            if (!int.TryParse(pidText, out var pid))
            {
                continue;
            }

            connections.Add(new NetworkConnectionDto(protocol, local, remote, state, pid, GetProcessName(pid, processNames)));
        }

        return new NetworkConnectionListDto(connections
            .OrderBy(connection => connection.Protocol)
            .ThenBy(connection => connection.Local)
            .ToArray());
    }

    private static string GetProcessName(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var cached))
        {
            return cached;
        }

        string name;
        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
        }
        catch
        {
            name = pid == 0 ? "System Idle" : pid == 4 ? "System" : "";
        }

        cache[pid] = name;
        return name;
    }

    public static PingResultDto Ping(string host, int count)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException("Invalid host name");
        }

        count = Math.Clamp(count, 1, 10);
        return RunTool("ping.exe", new[] { "-n", count.ToString(), host });
    }

    public static PingResultDto Trace(string host)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException("Invalid host name");
        }

        return RunTool("tracert.exe", new[] { "-d", "-h", "20", host });
    }

    public static PortTestDto TestPort(string host, int port, int timeoutMs)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException("Invalid host name");
        }

        port = Math.Clamp(port, 1, 65535);
        timeoutMs = Math.Clamp(timeoutMs, 100, 30000);
        var stopwatch = Stopwatch.StartNew();
        using var client = new System.Net.Sockets.TcpClient();
        try
        {
            var result = client.BeginConnect(host, port, null, null);
            if (!result.AsyncWaitHandle.WaitOne(timeoutMs))
            {
                return new PortTestDto(host, port, false, stopwatch.Elapsed.TotalMilliseconds, "timeout");
            }

            client.EndConnect(result);
            return new PortTestDto(host, port, true, stopwatch.Elapsed.TotalMilliseconds, "");
        }
        catch (Exception exception)
        {
            return new PortTestDto(host, port, false, stopwatch.Elapsed.TotalMilliseconds, exception.Message);
        }
    }

    private static PingResultDto RunTool(string tool, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not run {tool}");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(60000);
        return new PingResultDto((stdout + stderr).Trim());
    }

    public static ResolveResultDto Resolve(string host)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException("Invalid host name");
        }

        var addresses = Dns.GetHostAddresses(host);
        return new ResolveResultDto(host, addresses.Select(address => address.ToString()).ToArray());
    }

    private static bool IsSafeHost(string host) =>
        !string.IsNullOrWhiteSpace(host)
        && host.Length <= 253
        && host.All(character =>
            char.IsLetterOrDigit(character) || character is '.' or '-' or ':' or '_' or '[' or ']');
}
