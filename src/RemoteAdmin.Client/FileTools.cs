using System.IO.Compression;
using System.Runtime.InteropServices;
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
                entries.Add(new FileEntryDto(sub.Name, true, 0, sub.LastWriteTimeUtc, sub.Attributes.ToString()));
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
                entries.Add(new FileEntryDto(file.Name, false, file.Length, file.LastWriteTimeUtc, file.Attributes.ToString()));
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

    public static void Delete(string path, bool permanent)
    {
        if (Directory.Exists(path))
        {
            if (!permanent && MoveToRecycleBin(path))
            {
                return;
            }

            Directory.Delete(path, true);
        }
        else if (File.Exists(path))
        {
            if (!permanent && MoveToRecycleBin(path))
            {
                return;
            }

            File.Delete(path);
        }
        else
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }
    }

    /// <summary>Recursively searches text files for a pattern (case-insensitive), capped.</summary>
    public static GrepResultDto Grep(string path, string pattern, int maxResults)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        if (string.IsNullOrEmpty(pattern))
        {
            throw new ArgumentException("A search pattern is required.");
        }

        maxResults = Math.Clamp(maxResults <= 0 ? 200 : maxResults, 1, 2000);
        var matches = new List<GrepMatchDto>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var file in directory.EnumerateFiles("*", options))
        {
            if (matches.Count >= maxResults)
            {
                return new GrepResultDto(matches.ToArray(), true);
            }

            try
            {
                if (file.Length > 8 * 1024 * 1024)
                {
                    continue;
                }

                var lineNumber = 0;
                foreach (var line in File.ReadLines(file.FullName))
                {
                    lineNumber++;
                    if (!line.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    matches.Add(new GrepMatchDto(file.FullName, lineNumber, line.Trim()));
                    if (matches.Count >= maxResults)
                    {
                        return new GrepResultDto(matches.ToArray(), true);
                    }
                }
            }
            catch
            {
                // Unreadable or binary file: skip.
            }
        }

        return new GrepResultDto(matches.ToArray(), false);
    }

    public static void Extract(string path, string destination)    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            throw new ArgumentException("A destination folder is required.");
        }

        Directory.CreateDirectory(destination);
        var name = path.ToLowerInvariant();
        if (name.EndsWith(".zip", StringComparison.Ordinal))
        {
            ZipFile.ExtractToDirectory(path, destination, true);
        }
        else if (name.EndsWith(".tar.gz", StringComparison.Ordinal) || name.EndsWith(".tgz", StringComparison.Ordinal))
        {
            using var fileStream = File.OpenRead(path);
            using var gzip = new GZipStream(fileStream, CompressionMode.Decompress);
            System.Formats.Tar.TarFile.ExtractToDirectory(gzip, destination, true);
        }
        else if (name.EndsWith(".tar", StringComparison.Ordinal))
        {
            System.Formats.Tar.TarFile.ExtractToDirectory(path, destination, true);
        }
        else
        {
            throw new NotSupportedException("Supported archives: .zip, .tar, .tar.gz/.tgz (7z needs an external tool).");
        }
    }

    private const uint FoDelete = 0x0003;    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);

    /// <summary>Deletes through the Windows shell so the item lands in the recycle bin.</summary>
    public static FileAclDto Acl(string path)
    {
        var security = GetSecurity(path);
        var owner = "";
        try
        {
            owner = security.GetOwner(typeof(System.Security.Principal.NTAccount))?.ToString() ?? "";
        }
        catch
        {
            // Owner cannot be resolved to a name.
        }

        var entries = security.GetAccessRules(true, true, typeof(System.Security.Principal.NTAccount))
            .Cast<System.Security.AccessControl.FileSystemAccessRule>()
            .Select(rule => new AclEntryDto(
                rule.IdentityReference.Value,
                rule.FileSystemRights.ToString(),
                rule.AccessControlType.ToString(),
                rule.IsInherited))
            .ToArray();
        return new FileAclDto(path, owner, entries);
    }

    public static object TakeOwnership(string path)
    {
        var security = GetSecurity(path);
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("No current user SID");
        security.SetOwner(user);
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            user,
            System.Security.AccessControl.FileSystemRights.FullControl,
            System.Security.AccessControl.AccessControlType.Allow));
        SetSecurity(path, security);
        return new { };
    }

    private static System.Security.AccessControl.FileSystemSecurity GetSecurity(string path)
    {
        if (Directory.Exists(path))
        {
            return new DirectoryInfo(path).GetAccessControl();
        }

        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }

        return file.GetAccessControl();
    }

    private static void SetSecurity(string path, System.Security.AccessControl.FileSystemSecurity security)
    {
        if (security is System.Security.AccessControl.DirectorySecurity directorySecurity)
        {
            new DirectoryInfo(path).SetAccessControl(directorySecurity);
        }
        else
        {
            new FileInfo(path).SetAccessControl((System.Security.AccessControl.FileSecurity)security);
        }
    }

    private static bool MoveToRecycleBin(string path)    {
        try
        {
            var operation = new ShFileOpStruct
            {
                wFunc = FoDelete,
                pFrom = path + '\0' + '\0',
                fFlags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi
            };
            return SHFileOperation(ref operation) == 0 && !operation.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }

    public static void MakeDirectory(string path) => Directory.CreateDirectory(path);

    /// <summary>Applies an attribute list such as "Hidden, ReadOnly".</summary>
    public static void SetAttributes(string path, string attributes)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }

        var flags = FileAttributes.Normal;
        foreach (var part in (attributes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<FileAttributes>(part, true, out var attribute))
            {
                flags |= attribute;
            }
        }

        File.SetAttributes(path, flags);
    }

    /// <summary>Sets the last write time (now when no date is given).</summary>
    /// <summary>Concatenates several files into one (binary safe).</summary>
    public static void Concat(string[] paths, string output)
    {
        if (paths.Length == 0)
        {
            throw new ArgumentException("No input file.");
        }

        using var outputStream = File.Create(output);
        foreach (var path in paths)
        {
            using var input = File.OpenRead(path);
            input.CopyTo(outputStream);
        }
    }

    /// <summary>Splits a file into parts of at most N MB (path.001, path.002…).</summary>
    public static string[] Split(string path, int partSizeMb)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        var partSize = Math.Max(1, partSizeMb) * 1024L * 1024L;
        var created = new List<string>();
        var buffer = new byte[1024 * 1024];
        using var input = File.OpenRead(path);
        FileStream? part = null;
        var index = 0;
        long written = 0;
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (part is null || written >= partSize)
                {
                    part?.Dispose();
                    index++;
                    var partPath = $"{path}.{index:000}";
                    part = File.Create(partPath);
                    created.Add(partPath);
                    written = 0;
                }

                part.Write(buffer, 0, read);
                written += read;
            }
        }
        finally
        {
            part?.Dispose();
        }

        return created.ToArray();
    }

    /// <summary>Search and replace in text files (UTF-8 in and out).</summary>
    public static ReplaceResultDto ReplaceInFiles(string[] paths, string search, string replacement)
    {
        if (string.IsNullOrEmpty(search))
        {
            throw new ArgumentException("A search text is required.");
        }

        var files = 0;
        var occurrences = 0;
        foreach (var path in paths)
        {
            try
            {
                var text = File.ReadAllText(path);
                var count = (text.Length - text.Replace(search, "").Length) / search.Length;
                if (count == 0)
                {
                    continue;
                }

                File.WriteAllText(path, text.Replace(search, replacement ?? ""));
                files++;
                occurrences += count;
            }
            catch
            {
                // Binary or locked file: skip.
            }
        }

        return new ReplaceResultDto(files, occurrences);
    }

    /// <summary>Writes manifest.sha256 for every file under a folder.</summary>
    public static ManifestResultDto CreateManifest(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        var builder = new System.Text.StringBuilder();
        var count = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var file in directory.EnumerateFiles("*", options))
        {
            using var stream = File.OpenRead(file.FullName);
            builder.Append(Convert.ToHexString(SHA256.HashData(stream)))
                .Append("  ")
                .Append(Path.GetRelativePath(path, file.FullName))
                .Append('\n');
            count++;
        }

        var manifest = builder.ToString();
        File.WriteAllText(Path.Combine(path, "manifest.sha256"), manifest);
        return new ManifestResultDto(manifest, count);
    }

    /// <summary>Checks a folder against its manifest.sha256.</summary>
    public static ManifestVerifyDto VerifyManifest(string path)
    {
        var manifestPath = Path.Combine(path, "manifest.sha256");
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException("No manifest.sha256 in this folder.");
        }

        var missing = new List<string>();
        var mismatched = new List<string>();
        var ok = 0;
        foreach (var line in File.ReadLines(manifestPath))
        {
            if (line.Length < 67)
            {
                continue;
            }

            var expected = line[..64];
            var relative = line[66..];
            var full = Path.Combine(path, relative);
            if (!File.Exists(full))
            {
                missing.Add(relative);
                continue;
            }

            using var stream = File.OpenRead(full);
            if (string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected, StringComparison.OrdinalIgnoreCase))
            {
                ok++;
            }
            else
            {
                mismatched.Add(relative);
            }
        }

        return new ManifestVerifyDto(ok, missing.ToArray(), mismatched.ToArray());
    }

    public static void Touch(string path, DateTimeOffset? modified)
    {
        var time = (modified ?? DateTimeOffset.Now).LocalDateTime;
        if (Directory.Exists(path))
        {
            Directory.SetLastWriteTime(path, time);
        }
        else if (File.Exists(path))
        {
            File.SetLastWriteTime(path, time);
        }
        else
        {
            throw new FileNotFoundException($"Path not found: {path}");
        }
    }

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

    public static TextFileDto ReadText(string path, int maxBytes, long offset)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        maxBytes = Math.Clamp(maxBytes <= 0 ? 2 * 1024 * 1024 : maxBytes, 1024, 16 * 1024 * 1024);
        offset = Math.Clamp(offset, 0, file.Length);
        var length = (int)Math.Min(file.Length - offset, maxBytes);
        var buffer = new byte[length];
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            stream.Seek(offset, SeekOrigin.Begin);
            var readOffset = 0;
            while (readOffset < length)
            {
                var read = stream.Read(buffer, readOffset, length - readOffset);
                if (read == 0)
                {
                    break;
                }

                readOffset += read;
            }

            if (readOffset < length)
            {
                Array.Resize(ref buffer, readOffset);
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

        return new TextFileDto(file.FullName, file.Length, offset + buffer.Length < file.Length, isBinary, text);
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

    public static HashResultDto Hash(string path, string algorithm)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var normalized = (algorithm ?? "").ToUpperInvariant().Replace("-", "");
        var (name, hash) = normalized switch
        {
            "MD5" => ("MD5", MD5.HashData(stream)),
            "SHA1" => ("SHA-1", SHA1.HashData(stream)),
            "SHA512" => ("SHA-512", SHA512.HashData(stream)),
            _ => ("SHA-256", SHA256.HashData(stream))
        };
        return new HashResultDto(name, Convert.ToHexString(hash), file.Length);
    }
}
