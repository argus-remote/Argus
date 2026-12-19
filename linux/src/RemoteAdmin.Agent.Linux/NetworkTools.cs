using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Active network connections and small diagnostic helpers (Linux edition).</summary>
internal static class NetworkTools
{
    public static NetworkConnectionListDto Connections()
    {
        var connections = new List<NetworkConnectionDto>();
        var processNames = new Dictionary<int, string>();

        var (exitCode, output) = Platform.HasTool("ss")
            ? Platform.Exec("ss", new[] { "-tunapH" }, timeoutMs: 15000)
            : Platform.Exec("netstat", new[] { "-tunap" }, timeoutMs: 15000);
        if (exitCode != 0 && output.Length == 0)
        {
            throw new InvalidOperationException("Neither ss nor netstat could list connections.");
        }

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5)
            {
                continue;
            }

            var protocol = parts[0].ToUpperInvariant();
            if (!protocol.StartsWith("TCP", StringComparison.Ordinal) && !protocol.StartsWith("UDP", StringComparison.Ordinal))
            {
                continue;
            }

            protocol = protocol[..3];
            string state;
            string local;
            string remote;
            if (protocol == "TCP")
            {
                // tcp ESTAB 0 0 127.0.0.1:4444 127.0.0.1:5555 users:(("sshd",pid=123,fd=3))
                state = parts[1];
                local = parts[4];
                remote = parts[5];
            }
            else
            {
                // udp UNCONN 0 0 0.0.0.0:68 0.0.0.0:*
                state = parts[1];
                local = parts[4];
                remote = parts.Length > 5 ? parts[5] : "";
            }

            var pid = 0;
            var processName = "";
            var match = Regex.Match(line, @"\(\(""([^""]+)"",pid=(\d+)");
            if (match.Success)
            {
                processName = match.Groups[1].Value;
                pid = int.Parse(match.Groups[2].Value);
            }

            connections.Add(new NetworkConnectionDto(protocol, local, remote, state, pid, processName));
        }

        return new NetworkConnectionListDto(connections
            .OrderBy(connection => connection.Protocol)
            .ThenBy(connection => connection.Local)
            .ToArray());
    }

    public static PingResultDto Ping(string host, int count)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException("Invalid host name");
        }

        count = Math.Clamp(count, 1, 10);
        return RunTool("ping", new[] { "-c", count.ToString(), "-W", "2", host });
    }

    public static PingResultDto Trace(string host)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException("Invalid host name");
        }

        if (Platform.HasTool("traceroute"))
        {
            return RunTool("traceroute", new[] { "-n", "-m", "20", "-w", "2", host });
        }

        if (Platform.HasTool("tracepath"))
        {
            return RunTool("tracepath", new[] { "-m", "20", host });
        }

        throw new NotSupportedException("Install traceroute or tracepath to use this feature.");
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
