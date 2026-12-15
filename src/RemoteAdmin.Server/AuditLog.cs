using System.Security.Cryptography;
using System.Text;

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

    public static void Write(string action, string details)
    {
        lock (Sync)
        {
            try
            {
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
            }
            catch
            {
                // Auditing must never break the action itself.
            }
        }
    }
}
