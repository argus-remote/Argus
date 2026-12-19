namespace RemoteAdmin.Server;

/// <summary>
/// Retention of the per-agent files written next to the dashboard (shell history, aliases,
/// software baselines, SMART logs). Older files are pruned on demand.
/// </summary>
internal static class DataRetention
{
    /// <summary>Relative patterns of the per-agent files, one file per machine.</summary>
    private static readonly string[] Patterns =
    {
        @"history\*.txt",
        @"aliases\*.txt",
        "software-baseline-*.json",
        "smart-history-*.jsonl"
    };

    /// <summary>Deletes the per-agent files last written more than <paramref name="days"/> days ago.</summary>
    public static (string File, long Size)[] Prune(int days)
    {
        var cutoff = DateTime.Now.AddDays(-Math.Max(1, days));
        var removed = new List<(string File, long Size)>();
        foreach (var pattern in Patterns)
        {
            var slash = pattern.IndexOf('\\');
            var folder = slash >= 0
                ? Path.Combine(AppContext.BaseDirectory, pattern[..slash])
                : AppContext.BaseDirectory;
            var namePattern = slash >= 0 ? pattern[(slash + 1)..] : pattern;
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, namePattern))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTime >= cutoff)
                    {
                        continue;
                    }

                    var size = info.Length;
                    info.Delete();
                    removed.Add((file, size));
                }
                catch
                {
                    // A locked file is retried on the next prune.
                }
            }
        }

        return removed.ToArray();
    }
}
