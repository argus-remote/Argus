using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RemoteAdmin.Server;

/// <summary>
/// Append-only audit log with a SHA-256 hash chain: each entry contains the hash of
/// the previous one, so any edit or removal is detectable.
/// </summary>
internal static class AuditLog
{
    private static readonly object Sync = new();
    private static string _lastHash = "";

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "audit.log");

    /// <summary>Rotate the live log to .1 once it reaches this size (default 5 MB).</summary>
    public static long RotateBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>Optional syslog collector (host or host:port) that receives every entry too.</summary>
    public static string? SyslogServer { get; set; }

    /// <summary>Masks secret values that could slip into details (keys, tokens, passwords).</summary>
    public static string Redact(string text) =>
        string.IsNullOrEmpty(text)
            ? text
            : Regex.Replace(
                text,
                @"(?i)\b(psk|password|passwd|token|secret|access[-_ ]?key|api[-_ ]?key|signing[-_ ]?secret)\b\s*[:=]\s*(""[^""]*""|'[^']*'|\S+)",
                match => match.Groups[1].Value + "=***");

    /// <summary>Deletes the rotated archive once it is older than the retention window (0 = keep).</summary>
    public static void ApplyRetention(int days)
    {
        if (days <= 0)
        {
            return;
        }

        try
        {
            var archive = new FileInfo(FilePath + ".1");
            if (archive.Exists && archive.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-days))
            {
                archive.Delete();
            }
        }
        catch
        {
            // Best effort.
        }
    }

    public static void Write(string action, string details)
    {
        lock (Sync)
        {
            try
            {
                // Tabs and line breaks would corrupt the one-entry-per-line hash chain.
                action = Clean(action);
                details = Clean(Redact(details));
                if (_lastHash.Length == 0 && File.Exists(FilePath))
                {
                    var lastLine = File.ReadLines(FilePath).LastOrDefault() ?? "";
                    var parts = lastLine.Split('\t');
                    _lastHash = parts.Length > 0 ? parts[^1] : "";
                }

                var timestamp = DateTime.UtcNow.ToString("O");
                var entry = $"{timestamp}\t{action}\t{details}\t{_lastHash}";
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry)));
                File.AppendAllText(FilePath, entry + "\t" + hash + Environment.NewLine);
                _lastHash = hash;

                // Rotation: keep the log small (the chain continues in the new file).
                try
                {
                    var file = new FileInfo(FilePath);
                    if (file.Length > RotateBytes)
                    {
                        File.Move(FilePath, FilePath + ".1", true);
                    }
                }
                catch
                {
                    // Rotation is best effort.
                }

                if (!string.IsNullOrWhiteSpace(SyslogServer))
                {
                    try
                    {
                        var parts = SyslogServer.Split(':');
                        var host = parts[0];
                        var port = parts.Length > 1 && int.TryParse(parts[1], out var parsed) ? parsed : 514;
                        using var client = new System.Net.Sockets.UdpClient();
                        var payload = Encoding.UTF8.GetBytes($"<14>Argus {action}: {details}");
                        client.Send(payload, payload.Length, host, port);
                    }
                    catch
                    {
                        // Syslog delivery is best effort.
                    }
                }
            }
            catch
            {
                // Auditing must never break the action itself.
            }
        }
    }

    /// <summary>Keeps one entry on one line: separators and breaks become spaces.</summary>
    private static string Clean(string value) =>
        (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>Recomputes the hash chain and reports the first broken entry.</summary>
    public static (bool Ok, string Message) Verify()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return (true, "No audit entry yet.");
            }

            var previous = "";
            var number = 0;
            foreach (var line in File.ReadLines(FilePath))
            {
                number++;
                var parts = line.Split('\t');
                if (parts.Length != 5)
                {
                    return (false, $"Line {number}: malformed.");
                }

                var entry = string.Join("\t", parts.Take(4));
                var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry)));
                if (!string.Equals(expected, parts[4], StringComparison.OrdinalIgnoreCase))
                {
                    return (false, $"Line {number}: hash mismatch (the log was modified).");
                }

                if (number > 1 && !string.Equals(parts[3], previous, StringComparison.OrdinalIgnoreCase))
                {
                    return (false, $"Line {number}: chain broken (an entry is missing).");
                }

                previous = parts[4];
            }

            return (true, $"{number} entries verified, chain intact.");
        }
        catch (Exception exception)
        {
            return (false, exception.Message);
        }
    }
}
