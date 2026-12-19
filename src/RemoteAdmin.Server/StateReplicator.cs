namespace RemoteAdmin.Server;

/// <summary>
/// Lightweight high availability: replicates the dashboard state (configuration, client
/// metadata, audit log, explorer sessions) to a standby folder, so a second server can take
/// over with the same state. Live agent connections are not replicated - the agents simply
/// reconnect to the standby once it is started.
/// </summary>
public static class StateReplicator
{
    /// <summary>Folder of the standby server (empty = replication disabled).</summary>
    public static string TargetFolder { get; set; } = "";

    /// <summary>Files of the dashboard state that are replicated.</summary>
    public static readonly string[] Files =
    {
        "server.json",
        "client-meta.json",
        "audit.log",
        "file-sessions-*.json",
        "shell-tabs.json",
        "process-priority-rules.json"
    };

    public static bool IsConfigured => TargetFolder.Length > 0;

    /// <summary>Copies the state from the application folder to the configured standby folder.</summary>
    public static (string File, long Size)[] ReplicateOnce() =>
        IsConfigured
            ? Replicate(AppContext.BaseDirectory, TargetFolder)
            : Array.Empty<(string File, long Size)>();

    /// <summary>
    /// Copies the state files, skipping the ones already identical on the target
    /// (same size and write time), and returns what was copied.
    /// </summary>
    public static (string File, long Size)[] Replicate(string sourceFolder, string targetFolder)
    {
        Directory.CreateDirectory(targetFolder);
        var copied = new List<(string File, long Size)>();
        foreach (var pattern in Files)
        {
            // "*" patterns (one file per machine) expand to every matching file.
            IEnumerable<string> sources;
            try
            {
                sources = pattern.Contains('*')
                    ? Directory.EnumerateFiles(sourceFolder, pattern).ToArray()
                    : new[] { Path.Combine(sourceFolder, pattern) };
            }
            catch
            {
                continue;
            }

            foreach (var source in sources)
            {
                try
                {
                    if (!File.Exists(source))
                    {
                        continue;
                    }

                    var name = Path.GetFileName(source);
                    var target = Path.Combine(targetFolder, name);
                    var sourceInfo = new FileInfo(source);
                    if (File.Exists(target))
                    {
                        var targetInfo = new FileInfo(target);
                        if (targetInfo.Length == sourceInfo.Length && targetInfo.LastWriteTimeUtc >= sourceInfo.LastWriteTimeUtc)
                        {
                            continue; // already replicated
                        }
                    }

                    File.Copy(source, target, true);
                    copied.Add((name, sourceInfo.Length));
                }
                catch
                {
                    // A locked or unreadable file is retried on the next replication.
                }
            }
        }

        return copied.ToArray();
    }
}
