namespace RemoteAdmin.Client;

/// <summary>Finds the processes holding a file open, through lsof or fuser.</summary>
internal static class FileLockTools
{
    public static string[] WhoLocks(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }

        if (Platform.HasTool("lsof"))
        {
            var (_, output) = Platform.Exec("lsof", new[] { "-F", "pc", "--", path }, timeoutMs: 15000);
            var names = new List<string>();
            var currentCommand = "";
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line[0] == 'c')
                {
                    currentCommand = line[1..];
                }
                else if (line[0] == 'p')
                {
                    names.Add($"{currentCommand} (pid {line[1..]})");
                }
            }

            return names.Distinct().ToArray();
        }

        var (_, fuser) = Platform.Exec("fuser", new[] { path }, timeoutMs: 10000);
        return fuser.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.All(char.IsDigit))
            .Select(pid =>
            {
                try
                {
                    return $"{File.ReadAllText($"/proc/{pid}/comm").Trim()} (pid {pid})";
                }
                catch
                {
                    return $"pid {pid}";
                }
            })
            .ToArray();
    }
}
