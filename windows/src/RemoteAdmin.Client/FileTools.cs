using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using RemoteAdmin.Shared;

using System.Drawing.Imaging;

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

    /// <summary>
    /// Splits "C:\dir\archive.zip\inner\file" into the archive path and the entry prefix,
    /// so a zip can be browsed like a read-only folder. Returns false for normal paths.
    /// </summary>
    public static bool TrySplitArchivePath(string path, out string archivePath, out string entryPrefix)
    {
        archivePath = "";
        entryPrefix = "";
        var index = path.IndexOf(".zip", StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var after = index + 4;
            if ((after == path.Length || path[after] is '\\' or '/') && File.Exists(path[..after]))
            {
                archivePath = path[..after];
                entryPrefix = after >= path.Length
                    ? ""
                    : path[(after + 1)..].Replace('/', '\\').Trim('\\');
                return true;
            }

            index = path.IndexOf(".zip", index + 1, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>Finds an entry by its slash-separated name (case-insensitive).</summary>
    public static ZipArchiveEntry? FindArchiveEntry(ZipArchive archive, string entryName)
    {
        var name = entryName.Replace('\\', '/').Trim('/');
        return archive.Entries.FirstOrDefault(candidate =>
            candidate.FullName.TrimEnd('/').Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static FileListDto List(string path)
    {
        if (TrySplitArchivePath(path, out var archivePath, out var entryPrefix))
        {
            return ListArchive(archivePath, entryPrefix);
        }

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

    /// <summary>Lists the entries of a zip under one prefix as virtual folders and files.</summary>
    private static FileListDto ListArchive(string archivePath, string entryPrefix)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var prefix = entryPrefix.Length == 0 ? "" : entryPrefix.Replace('\\', '/').Trim('/') + "/";
        var entries = new List<FileEntryDto>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = name[prefix.Length..].Trim('/');
            if (rest.Length == 0)
            {
                continue;
            }

            var slash = rest.IndexOf('/');
            if (slash >= 0)
            {
                var folder = rest[..slash];
                if (folder.Length > 0 && folders.Add(folder))
                {
                    entries.Add(new FileEntryDto(folder, true, 0, DateTimeOffset.MinValue, ""));
                }
            }
            else if (!name.EndsWith('/'))
            {
                entries.Add(new FileEntryDto(rest, false, entry.Length, entry.LastWriteTime, ""));
            }
        }

        return new FileListDto(
            entryPrefix.Length == 0 ? archivePath : archivePath + "\\" + entryPrefix,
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

    /// <summary>Lists the entries of a remote .zip archive without extracting it.</summary>
    public static ZipEntryListDto ZipEntries(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return new ZipEntryListDto(
            path,
            archive.Entries
                .OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(entry => new ZipEntryDto(
                    entry.FullName,
                    entry.Length,
                    entry.CompressedLength,
                    entry.LastWriteTime.ToString("yyyy-MM-dd HH:mm")))
                .ToArray());
    }

    /// <summary>Finds files containing a binary signature (hex, e.g. "50 4B 03 04").</summary>
    public static FileSearchDto SignatureSearch(string path, string signatureText, int maxResults)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        var cleaned = new string(signatureText.Where(Uri.IsHexDigit).ToArray());
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
        {
            throw new ArgumentException("The signature must be an even number of hex digits (e.g. 504B0304).");
        }

        var signature = Convert.FromHexString(cleaned);
        maxResults = Math.Clamp(maxResults, 1, 1000);
        var results = new List<SearchEntryDto>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.System
        };
        foreach (var file in root.EnumerateFiles("*", options))
        {
            try
            {
                if (!ContainsSignature(file.FullName, signature))
                {
                    continue;
                }

                results.Add(new SearchEntryDto(file.FullName, false, file.Length, file.LastWriteTimeUtc));
                if (results.Count >= maxResults)
                {
                    break;
                }
            }
            catch
            {
                // Unreadable file.
            }
        }

        return new FileSearchDto(path, signatureText, results.ToArray());
    }

    private static bool ContainsSignature(string path, byte[] signature)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[64 * 1024];
        var overlap = signature.Length - 1;
        var carried = 0;
        while (true)
        {
            var read = stream.Read(buffer, carried, buffer.Length - carried);
            if (read <= 0)
            {
                return false;
            }

            var available = carried + read;
            if (buffer.AsSpan(0, available).IndexOf(signature) >= 0)
            {
                return true;
            }

            if (overlap > 0 && available > overlap)
            {
                Array.Copy(buffer, available - overlap, buffer, 0, overlap);
                carried = overlap;
            }
            else
            {
                carried = 0;
            }
        }
    }

    /// <summary>Re-encodes images to another format (same folder, "-converted" suffix when the name would not change).</summary>
    public static ImageConvertResultDto ConvertImages(ImageConvertRequest request)
    {
        var normalized = request.Format.Trim().ToUpperInvariant();
        var format = normalized switch
        {
            "PNG" => ImageFormat.Png,
            "BMP" => ImageFormat.Bmp,
            "GIF" => ImageFormat.Gif,
            "JPEG" or "JPG" => ImageFormat.Jpeg,
            _ => throw new ArgumentException($"Unsupported format '{request.Format}'")
        };
        var extension = normalized is "JPEG" or "JPG" ? ".jpg" : "." + normalized.ToLowerInvariant();
        var outputs = new List<string>();
        var errors = new List<string>();
        foreach (var path in request.Paths)
        {
            try
            {
                using var image = Image.FromFile(path);
                var target = Path.ChangeExtension(path, extension);
                if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
                {
                    target = Path.Combine(
                        Path.GetDirectoryName(path) ?? ".",
                        Path.GetFileNameWithoutExtension(path) + "-converted" + extension);
                }

                if (format == ImageFormat.Jpeg)
                {
                    using var parameters = new EncoderParameters(1);
                    parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(request.Quality, 10, 100));
                    var codec = ImageCodecInfo.GetImageEncoders().First(candidate => candidate.FormatID == ImageFormat.Jpeg.Guid);
                    image.Save(target, codec, parameters);
                }
                else
                {
                    image.Save(target, format);
                }

                outputs.Add(target);
            }
            catch (Exception exception)
            {
                errors.Add($"{Path.GetFileName(path)}: {exception.Message}");
            }
        }

        return new ImageConvertResultDto(outputs.Count, outputs.ToArray(), errors.ToArray());
    }

    /// <summary>EXIF, PE version and PDF metadata of one file (best effort per type).</summary>
    public static FileMetadataDto Metadata(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        var fields = new List<MetadataFieldDto>
        {
            new("Size", info.Length.ToString()),
            new("Modified", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")),
            new("Attributes", info.Attributes.ToString())
        };
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                fields.Add(new MetadataFieldDto(name, value));
            }
        }

        var extension = info.Extension.ToLowerInvariant();
        if (extension is ".exe" or ".dll")
        {
            try
            {
                var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                Add("Product", version.ProductName);
                Add("Description", version.FileDescription);
                Add("Company", version.CompanyName);
                Add("File version", version.FileVersion);
                Add("Product version", version.ProductVersion);
            }
            catch
            {
                // No version resource.
            }
        }
        else if (extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp")
        {
            try
            {
                using var image = Image.FromFile(path);
                fields.Add(new MetadataFieldDto("Dimensions", $"{image.Width}x{image.Height}"));
                foreach (var property in image.PropertyItems.Take(200))
                {
                    var value = property.Type == 2 && property.Value is { } bytes
                        ? System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\0')
                        : $"{property.Len} bytes";
                    Add($"EXIF 0x{property.Id:X4}", value);
                }
            }
            catch
            {
                // Not a decodable image.
            }
        }
        else if (extension is ".pdf" or ".txt" or ".xml" or ".json")
        {
            try
            {
                using var stream = File.OpenRead(path);
                var buffer = new byte[Math.Min(64 * 1024, (int)Math.Min(stream.Length, int.MaxValue))];
                var read = stream.Read(buffer, 0, buffer.Length);
                var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
                foreach (var name in new[] { "Title", "Author", "Creator", "Producer", "CreationDate" })
                {
                    var match = System.Text.RegularExpressions.Regex.Match(text, $"/{name}\\s*\\((.*?)\\)");
                    if (match.Success)
                    {
                        Add("PDF " + name, match.Groups[1].Value);
                    }
                }
            }
            catch
            {
                // Unreadable header.
            }
        }

        return new FileMetadataDto(path, fields.ToArray());
    }

    /// <summary>Groups files with identical content (size pre-filter, then SHA-256).</summary>
    public static DuplicateListDto Duplicates(string path)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.System
        };
        var bySize = new Dictionary<long, List<FileInfo>>();
        foreach (var file in root.EnumerateFiles("*", options))
        {
            try
            {
                if (file.Length == 0)
                {
                    continue;
                }

                if (!bySize.TryGetValue(file.Length, out var list))
                {
                    list = new List<FileInfo>();
                    bySize[file.Length] = list;
                }

                list.Add(file);
            }
            catch
            {
                // Inaccessible file.
            }
        }

        var groups = new List<DuplicateGroupDto>();
        long wasted = 0;
        foreach (var (size, files) in bySize.Where(pair => pair.Value.Count > 1).OrderByDescending(pair => pair.Key))
        {
            var byHash = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                try
                {
                    using var stream = file.OpenRead();
                    var hash = Convert.ToHexString(SHA256.HashData(stream));
                    if (!byHash.TryGetValue(hash, out var paths))
                    {
                        paths = new List<string>();
                        byHash[hash] = paths;
                    }

                    paths.Add(file.FullName);
                }
                catch
                {
                    // Unreadable file.
                }
            }

            foreach (var (hash, paths) in byHash.Where(pair => pair.Value.Count > 1))
            {
                groups.Add(new DuplicateGroupDto(hash, size, paths.ToArray()));
                wasted += size * (paths.Count - 1);
            }
        }

        return new DuplicateListDto(groups.ToArray(), wasted);
    }

    /// <summary>Byte-by-byte comparison of two files with a hex dump of the first difference.</summary>
    public static BinaryCompareDto Compare(string path, string otherPath)
    {
        using var left = File.OpenRead(path);
        using var right = File.OpenRead(otherPath);
        var leftBuffer = new byte[64 * 1024];
        var rightBuffer = new byte[64 * 1024];
        long position = 0;
        while (true)
        {
            var leftRead = left.Read(leftBuffer, 0, leftBuffer.Length);
            var rightRead = right.Read(rightBuffer, 0, rightBuffer.Length);
            var common = Math.Min(leftRead, rightRead);
            for (var index = 0; index < common; index++)
            {
                if (leftBuffer[index] != rightBuffer[index])
                {
                    return new BinaryCompareDto(
                        false,
                        position + index,
                        Math.Max(left.Length, right.Length),
                        HexDump(leftBuffer, index, 32),
                        HexDump(rightBuffer, index, 32));
                }
            }

            if (leftRead != rightRead)
            {
                return new BinaryCompareDto(
                    false,
                    position + common,
                    Math.Max(left.Length, right.Length),
                    HexDump(leftBuffer, common, 32),
                    HexDump(rightBuffer, common, 32));
            }

            if (leftRead == 0)
            {
                return new BinaryCompareDto(true, -1, left.Length, "", "");
            }

            position += leftRead;
        }
    }

    private static string HexDump(byte[] buffer, int offset, int count)
    {
        var end = Math.Min(buffer.Length, offset + count);
        return end <= offset ? "" : string.Join(" ", buffer[offset..end].Select(value => value.ToString("X2")));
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

    public static void Copy(string source, string destination, bool overwrite, bool preserveMetadata = false)
    {
        if (Directory.Exists(source))
        {
            CopyDirectory(source, destination);
        }
        else if (File.Exists(source))
        {
            File.Copy(source, destination, overwrite);
            if (preserveMetadata)
            {
                try
                {
                    var sourceInfo = new FileInfo(source);
                    var destinationInfo = new FileInfo(destination);
                    destinationInfo.SetAccessControl(sourceInfo.GetAccessControl());
                    File.SetCreationTimeUtc(destination, File.GetCreationTimeUtc(source));
                    File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source));
                }
                catch
                {
                    // Metadata copy is best effort (the destination format may not support ACLs).
                }
            }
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

    public static FileSearchDto Search(string path, string pattern, int maxResults, long minSize = 0, int modifiedWithinDays = 0, string attributes = "")
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        pattern = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim();
        maxResults = Math.Clamp(maxResults, 1, 5000);
        var modifiedSince = modifiedWithinDays > 0
            ? DateTime.UtcNow.AddDays(-modifiedWithinDays)
            : (DateTime?)null;
        var wantedAttributes = attributes
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .ToArray();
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
                        if (file.Length < minSize || (modifiedSince is { } since && file.LastWriteTimeUtc < since))
                        {
                            continue;
                        }

                        if (wantedAttributes.Length > 0
                            && !wantedAttributes.All(wanted => file.Attributes.ToString().Contains(wanted, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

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
        if (TrySplitArchivePath(path, out var archivePath, out var entryPrefix) && entryPrefix.Length > 0)
        {
            return ArchiveProperties(archivePath, entryPrefix);
        }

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
        if (TrySplitArchivePath(path, out var archivePath, out var entryPrefix) && entryPrefix.Length > 0)
        {
            return ReadArchiveText(archivePath, entryPrefix, maxBytes, offset);
        }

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

    private static FilePropertiesDto ArchiveProperties(string archivePath, string entryPrefix)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var name = entryPrefix.Replace('\\', '/').Trim('/');
        if (name.Length == 0)
        {
            var info = new FileInfo(archivePath);
            return new FilePropertiesDto(info.Name, archivePath, true, 0, info.CreationTimeUtc, info.LastWriteTimeUtc, info.LastAccessTimeUtc, "Archive");
        }

        if (FindArchiveEntry(archive, name) is { } entry)
        {
            // Directory entries end with a slash: report them as folders, not empty files.
            var isDirectory = entry.FullName.EndsWith('/');
            return new FilePropertiesDto(
                Path.GetFileName(entry.FullName.TrimEnd('/')),
                archivePath + "\\" + entry.FullName.Replace('/', '\\').TrimEnd('\\'),
                isDirectory,
                isDirectory ? 0 : entry.Length,
                entry.LastWriteTime,
                entry.LastWriteTime,
                entry.LastWriteTime,
                isDirectory ? "Archive folder" : "Archive entry");
        }

        var hasChildren = archive.Entries.Any(candidate =>
            candidate.FullName.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase));
        if (hasChildren)
        {
            return new FilePropertiesDto(
                Path.GetFileName(name),
                archivePath + "\\" + name.Replace('/', '\\'),
                true,
                0,
                DateTimeOffset.MinValue,
                DateTimeOffset.MinValue,
                DateTimeOffset.MinValue,
                "Archive folder");
        }

        throw new FileNotFoundException($"Archive entry not found: '{entryPrefix}' in {archivePath}");
    }

    private static TextFileDto ReadArchiveText(string archivePath, string entryPrefix, int maxBytes, long offset)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entry = FindArchiveEntry(archive, entryPrefix)
                    ?? throw new FileNotFoundException($"Archive entry not found: '{entryPrefix}' in {archivePath}");
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        maxBytes = Math.Clamp(maxBytes <= 0 ? 2 * 1024 * 1024 : maxBytes, 1024, 16 * 1024 * 1024);
        offset = Math.Clamp(offset, 0, bytes.Length);
        var length = Math.Min(maxBytes, bytes.Length - (int)offset);
        var buffer = bytes.AsSpan((int)offset, length).ToArray();
        return new TextFileDto(
            archivePath + "\\" + entry.FullName.Replace('/', '\\'),
            bytes.Length,
            offset + length < bytes.Length,
            buffer.AsSpan().IndexOf((byte)0) >= 0,
            System.Text.Encoding.UTF8.GetString(buffer));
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
