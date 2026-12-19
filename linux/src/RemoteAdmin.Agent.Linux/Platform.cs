using System.Diagnostics;
using System.Text;

namespace RemoteAdmin.Client;

/// <summary>
/// Thin layer over the Linux system: external commands, elevation and /proc helpers.
/// The agent deliberately depends on nothing but the BCL: every platform feature is
/// either a BCL API or a standard Linux command (systemctl, ss, xdotool, ...).
/// </summary>
internal static class Platform
{
    private static readonly Dictionary<string, bool> ToolCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsLinux => OperatingSystem.IsLinux();

    public static bool IsMac => OperatingSystem.IsMacOS();

    public static bool IsUnix => IsLinux || IsMac;

    /// <summary>True when the agent runs with root privileges (uid 0).</summary>
    public static bool IsElevated
    {
        get
        {
            if (!OperatingSystem.IsLinux())
            {
                // Development builds on Windows: report a non-root agent.
                return false;
            }

            try
            {
                foreach (var line in File.ReadLines("/proc/self/status"))
                {
                    if (line.StartsWith("Uid:", StringComparison.Ordinal))
                    {
                        var fields = line.Split('\t', ' ', StringSplitOptions.RemoveEmptyEntries);
                        return fields.Length > 1 && fields[1] == "0";
                    }
                }
            }
            catch
            {
                // Fall through to the name check.
            }

            return string.Equals(Environment.UserName, "root", StringComparison.Ordinal);
        }
    }

    /// <summary>True when the given executable is on the PATH (result cached).</summary>
    public static bool HasTool(string tool)
    {
        lock (ToolCache)
        {
            if (ToolCache.TryGetValue(tool, out var known))
            {
                return known;
            }

            var found = false;
            try
            {
                var result = Exec("which", new[] { tool }, timeoutMs: 5000);
                found = result.ExitCode == 0 && result.Output.Trim().Length > 0;
            }
            catch
            {
                // which missing: report the tool as unavailable.
            }

            ToolCache[tool] = found;
            return found;
        }
    }

    public static (int ExitCode, string Output) Exec(string file, IEnumerable<string> arguments, string? workingDirectory = null, int timeoutMs = 60000, string? stdin = null)
    {
        var startInfo = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? "/"
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {file}");
        if (stdin is not null)
        {
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();
        }

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(timeoutMs))
        {
            try
            {
                process.Kill(true);
            }
            catch
            {
                // Already gone.
            }

            throw new TimeoutException($"{file} did not finish within {timeoutMs} ms");
        }

        return (process.ExitCode, stdout + stderr);
    }

    /// <summary>Runs a command through /bin/bash with the given text as stdin (no quoting issues).</summary>
    public static (int ExitCode, string Output) Bash(string script, int timeoutMs = 60000) =>
        Exec("/bin/bash", new[] { "-s" }, timeoutMs: timeoutMs, stdin: script);

    /// <summary>Runs a command and returns its raw standard output bytes (screen capture, media…).</summary>
    public static byte[] ExecBytes(string file, IEnumerable<string> arguments, int timeoutMs = 60000)
    {
        var startInfo = new ProcessStartInfo(file)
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

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {file}");
        using var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        _ = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(timeoutMs))
        {
            try
            {
                process.Kill(true);
            }
            catch
            {
                // Already gone.
            }

            throw new TimeoutException($"{file} did not finish within {timeoutMs} ms");
        }

        copy.Wait(5000);
        return output.ToArray();
    }

    /// <summary>Starts a long-running process with piped stdout (audio capture).</summary>
    public static Process StartStreaming(string file, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(file)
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

        return Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {file}");
    }

    /// <summary>Machine uptime in seconds, from /proc/uptime when available.</summary>
    public static double UptimeSeconds()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var text = File.ReadAllText("/proc/uptime").Split(' ')[0];
                if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                {
                    return seconds;
                }
            }
        }
        catch
        {
            // Fall through.
        }

        return TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds;
    }

    /// <summary>Reads a key/value pair out of a /proc file such as /proc/meminfo ("MemTotal: 123 kB").</summary>
    public static long ProcValue(string file, string key)
    {
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                if (!line.StartsWith(key, StringComparison.Ordinal))
                {
                    continue;
                }

                var digits = new string(line[key.Length..].Where(char.IsDigit).ToArray());
                return long.TryParse(digits, out var value) ? value : 0;
            }
        }
        catch
        {
            // Pseudo file missing or unreadable.
        }

        return 0;
    }

    /// <summary>Environment detection for the desktop session used by capture and input.</summary>
    public static bool IsWayland =>
        IsLinux
        && (string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));

    public static bool HasDisplay =>
        IsMac
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public static string Escape(string argument) =>
        argument.Length > 0 && argument.All(character => char.IsLetterOrDigit(character) || "-_./:=@+".Contains(character))
            ? argument
            : "'" + argument.Replace("'", "'\\''") + "'";

    public static string Quote(string argument) =>
        argument.Length > 0 && argument.All(character => char.IsLetterOrDigit(character) || "-_./:=@+, ".Contains(character)) && !argument.Contains(' ')
            ? argument
            : "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
