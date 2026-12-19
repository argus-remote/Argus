using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Environment variables and logged-in sessions (Linux edition).</summary>
internal static class SystemTools
{
    public static EnvironmentDto Environment()
    {
        var variables = new List<EnvironmentVariableDto>();
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            variables.Add(new EnvironmentVariableDto(entry.Key?.ToString() ?? "", entry.Value?.ToString() ?? ""));
        }

        return new EnvironmentDto(variables.OrderBy(variable => variable.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>Interactive sessions from loginctl when available, or from who.</summary>
    public static SessionListDto Sessions()
    {
        var sessions = new List<SessionInfoDto>();
        try
        {
            if (Platform.HasTool("loginctl"))
            {
                var (exitCode, output) = Platform.Exec(
                    "loginctl",
                    new[] { "list-sessions", "--no-legend", "--no-pager" },
                    timeoutMs: 10000);
                if (exitCode == 0)
                {
                    foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        // "  2 1000 user seat0 tty2 active"
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3 && int.TryParse(parts[0], out var id))
                        {
                            sessions.Add(new SessionInfoDto(
                                id,
                                parts[2],
                                parts.Length >= 5 ? parts[4] : "",
                                parts.Length >= 4 ? parts[3] : ""));
                        }
                    }
                }
            }

            if (sessions.Count == 0 && Platform.HasTool("who"))
            {
                var (_, output) = Platform.Exec("who", new[] { "-u" }, timeoutMs: 10000);
                var id = 0;
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    // "user  tty2  2026-12-15 10:00  1:23  1200 (:0)"
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        sessions.Add(new SessionInfoDto(++id, parts[0], "active", parts[1]));
                    }
                }
            }
        }
        catch
        {
            // Session enumeration is best effort.
        }

        return new SessionListDto(sessions.ToArray());
    }
}
