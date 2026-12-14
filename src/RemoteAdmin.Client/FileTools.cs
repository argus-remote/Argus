using System.Security.Cryptography;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>File system operations exposed to the dashboard.</summary>
internal static class FileTools
{
    public static DriveInfoDto[] GetDrives() => DriveInfo.GetDrives()
        .Where(drive => drive.IsReady)
        .Select(drive =>
        {
            string label;
            try
            {
                label = drive.VolumeLabel;
            }
            catch
            {
                label = "";
            }

            return new DriveInfoDto(drive.Name, label, drive.TotalSize, drive.AvailableFreeSpace);
        })
        .ToArray();

    public static FileListDto List(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        var entries = new List<FileEntryDto>();
        foreach (var sub in directory.EnumerateDirectories())
        {
            try
            {
                entries.Add(new FileEntryDto(sub.Name, true, 0, sub.LastWriteTimeUtc));
            }
            catch
            {
                // Inaccessible entry.
            }
        }

        foreach (var file in directory.EnumerateFiles())
        {
            try
            {
                entries.Add(new FileEntryDto(file.Name, false, file.Length, file.LastWriteTimeUtc));
            }
            catch
            {
                // Inaccessible entry.
            }
        }

        return new FileListDto(
            directory.FullName,
            entries.OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray());
    }

    /// <summary>Recursive size of every direct subdirectory, for the explorer's Size column.</summary>
    public static FolderSizesDto FolderSizes(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var folders = new List<FolderSizeDto>();
        foreach (var sub in directory.EnumerateDirectories())
        {
            long size = 0;
            try
            {
                foreach (var file in sub.EnumerateFiles("*", options))
                {
                    try
                    {
                        size += file.Length;
                    }
                    catch
                    {
                        // File vanished while enumerating.
                    }
                }
            }
            catch
            {
                // Inaccessible subtree: keep the partial size.
            }

            folders.Add(new FolderSizeDto(sub.Name, size));
        }

        return new FolderSizesDto(directory.FullName, folders.ToArray());
    }

    public static void Delete(string path)    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
        else
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }
    }

    public static void MakeDirectory(string path) => Directory.CreateDirectory(path);

    public static void Rename(string path, string newPath)
    {
        if (Directory.Exists(path))
        {
            Directory.Move(path, newPath);
        }
        else if (File.Exists(path))
        {
            File.Move(path, newPath);
        }
        else
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }
    }

    public static void Copy(string source, string destination, bool overwrite)
    {
        if (Directory.Exists(source))
        {
            CopyDirectory(source, destination);
        }
        else if (File.Exists(source))
        {
            File.Copy(source, destination, overwrite);
        }
        else
        {
            throw new FileNotFoundException($"Path not found: {source}");
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    public static FileSearchDto Search(string path, string pattern, int maxResults)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        pattern = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim();
        maxResults = Math.Clamp(maxResults, 1, 5000);
        var results = new List<SearchEntryDto>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.System
        };

        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.Count > 0 && results.Count < maxResults)
        {
            var current = pending.Pop();
            try
            {
                foreach (var file in current.EnumerateFiles(pattern, options))
                {
                    try
                    {
                        results.Add(new SearchEntryDto(file.FullName, false, file.Length, file.LastWriteTimeUtc));
                    }
                    catch
                    {
                        // Inaccessible.
                    }

                    if (results.Count >= maxResults)
                    {
                        break;
                    }
                }

                foreach (var directory in current.EnumerateDirectories("*", options))
                {
                    try
                    {
                        if (directory.Name.Contains(pattern.Trim('*'), StringComparison.OrdinalIgnoreCase))
                        {
                            results.Add(new SearchEntryDto(directory.FullName, true, 0, directory.LastWriteTimeUtc));
                        }
                    }
                    catch
                    {
                        // Inaccessible.
                    }

                    pending.Push(directory);
                }
            }
            catch
            {
                // Inaccessible directory.
            }
        }

        return new FileSearchDto(path, pattern, results.ToArray());
    }

    public static FilePropertiesDto Properties(string path)
    {
        if (Directory.Exists(path))
        {
            var directory = new DirectoryInfo(path);
            return new FilePropertiesDto(
                directory.Name, directory.FullName, true, 0,
                directory.CreationTimeUtc, directory.LastWriteTimeUtc, directory.LastAccessTimeUtc,
                directory.Attributes.ToString());
        }

        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }

        return new FilePropertiesDto(
            file.Name, file.FullName, false, file.Length,
            file.CreationTimeUtc, file.LastWriteTimeUtc, file.LastAccessTimeUtc,
            file.Attributes.ToString());
    }

    public static TextFileDto ReadText(string path, int maxBytes)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        maxBytes = Math.Clamp(maxBytes <= 0 ? 2 * 1024 * 1024 : maxBytes, 1024, 16 * 1024 * 1024);
        var length = (int)Math.Min(file.Length, maxBytes);
        var buffer = new byte[length];
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var offset = 0;
            while (offset < length)
            {
                var read = stream.Read(buffer, offset, length - offset);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            if (offset < length)
            {
                Array.Resize(ref buffer, offset);
            }
        }

        var span = buffer.AsSpan();
        var isBinary = span.IndexOf((byte)0) >= 0;
        string text;
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            text = System.Text.Encoding.UTF8.GetString(span[3..]);
        }
        else if (span.StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            text = System.Text.Encoding.Unicode.GetString(span[2..]);
        }
        else
        {
            text = System.Text.Encoding.UTF8.GetString(span);
        }

        return new TextFileDto(file.FullName, file.Length, file.Length > buffer.Length, isBinary, text);
    }

    public static void WriteText(string path, string text)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
    }

    public static HashResultDto Hash(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var hash = SHA256.HashData(stream);
        return new HashResultDto("SHA-256", Convert.ToHexString(hash), file.Length);
    }
}
