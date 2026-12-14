using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Remote file manager: browse, download, upload, rename, copy, search and delete.
public sealed partial class ClientTab
{
    private readonly TextBox _filePath = new();
    private readonly TextBox _fileFilter = new();
    private readonly ListView _fileList = new();
    private readonly Label _filesStatus = new();
    private readonly ComboBox _driveCombo = new();
    private readonly ImageList _fileIcons = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };
    private readonly Dictionary<string, int> _fileIconIndex = new();
    private readonly List<DriveInfoDto> _drives = new();
    private readonly List<string> _fileHistory = new();
    private FileEntryDto[] _currentEntries = Array.Empty<FileEntryDto>();
    private int _sortColumn = -1;
    private bool _sortAscending = true;
    private string _currentPath = "";
    private bool _updatingDrives;

    private TabPage CreateFilesTab()
    {
        var page = new TabPage("Files");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true };

        _filePath.Width = 300;
        _filePath.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _ = LoadFilesAsync(_filePath.Text);
            }
        };

        var go = new Button { Text = "Go", Width = 55 };
        go.Click += (_, _) => _ = LoadFilesAsync(_filePath.Text);

        var back = new Button { Text = "Back", Width = 55 };
        back.Click += (_, _) =>
        {
            if (_fileHistory.Count == 0)
            {
                return;
            }

            var previous = _fileHistory[^1];
            _fileHistory.RemoveAt(_fileHistory.Count - 1);
            _ = LoadFilesAsync(previous, recordHistory: false);
        };

        var up = new Button { Text = "Up", Width = 55 };
        up.Click += (_, _) =>
        {
            var parent = Path.GetDirectoryName(_currentPath);
            if (!string.IsNullOrEmpty(parent))
            {
                _ = LoadFilesAsync(parent);
            }
        };

        var refresh = new Button { Text = "Refresh", Width = 75 };
        refresh.Click += (_, _) => _ = LoadFilesAsync(_currentPath);

        _driveCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _driveCombo.Width = 170;
        _driveCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingDrives || _driveCombo.SelectedItem is not DriveItem item)
            {
                return;
            }

            _ = LoadFilesAsync(item.Drive.Name);
        };

        var download = new Button { Text = "Download", Width = 85 };
        download.Click += DownloadSelected;

        var play = new Button { Text = "▶ Play", Width = 60 };
        play.Click += PlaySelected;

        var upload = new Button { Text = "Upload", Width = 75 };
        upload.Click += UploadFiles;

        var newFolder = new Button { Text = "New folder", Width = 85 };
        newFolder.Click += NewFolder;

        var rename = new Button { Text = "Rename", Width = 75 };
        rename.Click += RenameSelected;

        var find = new Button { Text = "Find", Width = 55 };
        find.Click += FindFiles;

        var delete = new Button { Text = "Delete", Width = 65 };
        delete.Click += DeleteSelected;

        var edit = new Button { Text = "Edit", Width = 60 };
        edit.Click += EditSelected;

        var newFile = new Button { Text = "New file", Width = 75 };
        newFile.Click += NewFile;

        var uploadFolder = new Button { Text = "Upload folder", Width = 100 };
        uploadFolder.Click += UploadFolder;

        _fileFilter.Width = 120;
        _fileFilter.PlaceholderText = "Filter…";
        _fileFilter.TextChanged += (_, _) => RefreshFileList();

        toolbar.Controls.AddRange(new Control[]
        {
            _filePath, go, back, up, refresh, _driveCombo, _fileFilter,
            download, play, upload, uploadFolder, newFolder, rename, edit, newFile, find, delete
        });

        _fileList.View = View.Details;
        _fileList.FullRowSelect = true;
        _fileList.GridLines = true;
        _fileList.MultiSelect = true;
        _fileList.Dock = DockStyle.Fill;
        _fileList.SmallImageList = _fileIcons;
        _fileList.Disposed += (_, _) => _fileIcons.Dispose();
        _fileList.Columns.Add("Name", 320);
        _fileList.Columns.Add("Size", 110);
        _fileList.Columns.Add("Modified", 160);
        _fileList.ColumnClick += (_, e) => SortFiles(e.Column);
        _fileList.DoubleClick += (_, _) =>
        {
            if (_fileList.SelectedItems.Count != 1 || _fileList.SelectedItems[0].Tag is not FileEntryDto entry)
            {
                return;
            }

            if (entry.IsDirectory)
            {
                _ = LoadFilesAsync(Path.Combine(_currentPath, entry.Name));
            }
            else
            {
                OpenEditor(Path.Combine(_currentPath, entry.Name), false);
            }
        };
        _fileList.AllowDrop = true;
        _fileList.DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                e.Effect = DragDropEffects.Copy;
            }
        };
        _fileList.DragDrop += (_, e) =>
        {
            if (_currentPath.Length > 0 && e.Data?.GetData(DataFormats.FileDrop) is string[] files)
            {
                _ = UploadLocalFilesAsync(files);
            }
        };

        var fileMenu = new ContextMenuStrip();
        fileMenu.Items.Add("Download", null, (_, _) => DownloadSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Edit", null, (_, _) => EditSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("▶ Play on target", null, (_, _) => PlaySelected(null, EventArgs.Empty));
        fileMenu.Items.Add("■ Stop playback", null, (_, _) => StopMediaOnTarget(null, EventArgs.Empty));
        fileMenu.Items.Add("Rename", null, (_, _) => RenameSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Copy", null, (_, _) => CopySelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Properties", null, (_, _) => ShowSelectedProperties(null, EventArgs.Empty));
        fileMenu.Items.Add("SHA-256 hash", null, (_, _) => ComputeHash(null, EventArgs.Empty));
        fileMenu.Items.Add(new ToolStripSeparator());
        fileMenu.Items.Add("Copy selected path", null, (_, _) =>
        {
            var entries = SelectedEntries();
            if (entries.Length > 0)
            {
                Clipboard.SetText(Path.Combine(_currentPath, entries[0].Name));
            }
        });
        fileMenu.Items.Add("Copy current folder path", null, (_, _) =>
        {
            if (_currentPath.Length > 0)
            {
                Clipboard.SetText(_currentPath);
            }
        });
        fileMenu.Items.Add(new ToolStripSeparator());
        fileMenu.Items.Add("Delete", null, (_, _) => DeleteSelected(null, EventArgs.Empty));
        _fileList.ContextMenuStrip = fileMenu;

        _filesStatus.Dock = DockStyle.Bottom;
        _filesStatus.Height = 22;
        _filesStatus.TextAlign = ContentAlignment.MiddleLeft;
        _filesStatus.Padding = new Padding(6, 0, 0, 0);
        _filesStatus.Text = "Open the tab to connect, then press Go.";

        page.Controls.Add(_fileList);
        page.Controls.Add(toolbar);
        page.Controls.Add(_filesStatus);

        page.Enter += (_, _) =>
        {
            if (!_connection.IsClosed)
            {
                if (_currentPath.Length == 0)
                {
                    _ = LoadDrivesAsync();
                }
                else if (_driveCombo.Items.Count == 0)
                {
                    _ = LoadDrivesAsync();
                }
            }
        };

        return page;
    }

    private sealed class DriveItem
    {
        public DriveItem(DriveInfoDto drive) => Drive = drive;

        public DriveInfoDto Drive { get; }

        public override string ToString() =>
            $"{Drive.Name} {Drive.Label} ({FormatSize(Drive.FreeBytes)} free)";
    }

    private async Task LoadDrivesAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.FileDrives);
            var drives = response.As<DriveListDto>()?.Drives ?? Array.Empty<DriveInfoDto>();
            _updatingDrives = true;
            try
            {
                _driveCombo.Items.Clear();
                _drives.Clear();
                foreach (var drive in drives)
                {
                    _drives.Add(drive);
                    _driveCombo.Items.Add(new DriveItem(drive));
                }

                if (_drives.Count > 0 && _currentPath.Length == 0)
                {
                    _driveCombo.SelectedIndex = 0;
                }
            }
            finally
            {
                _updatingDrives = false;
            }

            var first = drives.FirstOrDefault();
            if (first is not null && _currentPath.Length == 0)
            {
                await LoadFilesAsync(first.Name);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task LoadFilesAsync(string path, bool recordHistory = true)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileList, new { path });
            var listing = response.As<FileListDto>() ?? throw new InvalidDataException("Invalid file listing");
            if (recordHistory
                && _currentPath.Length > 0
                && !string.Equals(_currentPath, listing.Path, StringComparison.OrdinalIgnoreCase))
            {
                _fileHistory.Add(_currentPath);
                if (_fileHistory.Count > 50)
                {
                    _fileHistory.RemoveAt(0);
                }
            }

            _currentPath = listing.Path;
            _filePath.Text = listing.Path;
            _currentEntries = listing.Entries;
            RefreshFileList();
            _ = LoadFolderSizesAsync(listing.Path);

            var root = Path.GetPathRoot(listing.Path);
            if (root is not null)
            {
                _updatingDrives = true;
                try
                {
                    for (var index = 0; index < _driveCombo.Items.Count; index++)
                    {
                        if (_driveCombo.Items[index] is DriveItem item &&
                            string.Equals(item.Drive.Name, root, StringComparison.OrdinalIgnoreCase))
                        {
                            _driveCombo.SelectedIndex = index;
                            break;
                        }
                    }
                }
                finally
                {
                    _updatingDrives = false;
                }
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void SortFiles(int column)
    {
        if (_sortColumn == column)
        {
            _sortAscending = !_sortAscending;
        }
        else
        {
            _sortColumn = column;
            _sortAscending = true;
        }

        RefreshFileList();
    }

    private void RefreshFileList()
    {
        var filter = _fileFilter.Text.Trim();
        IEnumerable<FileEntryDto> entries = _currentEntries;
        if (filter.Length > 0)
        {
            entries = entries.Where(entry => entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        entries = _sortColumn switch
        {
            0 => _sortAscending
                ? entries.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : entries.OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            1 => _sortAscending
                ? entries.OrderBy(entry => entry.IsDirectory).ThenBy(entry => entry.Size)
                : entries.OrderBy(entry => entry.IsDirectory).ThenByDescending(entry => entry.Size),
            2 => _sortAscending
                ? entries.OrderBy(entry => entry.IsDirectory).ThenBy(entry => entry.Modified)
                : entries.OrderBy(entry => entry.IsDirectory).ThenByDescending(entry => entry.Modified),
            _ => entries.OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
        };

        _fileList.BeginUpdate();
        try
        {
            _fileList.Items.Clear();
            long totalSize = 0;
            var count = 0;
            foreach (var entry in entries)
            {
                count++;
                if (!entry.IsDirectory)
                {
                    totalSize += entry.Size;
                }

                var item = new ListViewItem(entry.Name)
                {
                    Tag = entry,
                    ImageIndex = GetFileIconIndex(entry.Name, entry.IsDirectory)
                };
                item.SubItems.Add(entry.IsDirectory ? "<DIR>" : FormatSize(entry.Size));
                item.SubItems.Add(entry.Modified.LocalDateTime.ToString("g"));
                _fileList.Items.Add(item);
            }

            _filesStatus.Text = $"{count} entries · {FormatSize(totalSize)} in files · {_currentPath}";
        }
        finally
        {
            _fileList.EndUpdate();
        }
    }

    /// <summary>Fills the Size column of folders once the agent has computed their recursive size.</summary>
    private async Task LoadFolderSizesAsync(string path)
    {
        if (_connection.IsClosed)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileFolderSizes, new { path }, 300);
            if (IsDisposed || !string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
            {
                return; // The user moved to another folder meanwhile.
            }

            var sizes = response.As<FolderSizesDto>();
            if (sizes is null)
            {
                return;
            }

            var byName = sizes.Folders.ToDictionary(folder => folder.Name, folder => folder.Size, StringComparer.OrdinalIgnoreCase);
            _fileList.BeginUpdate();
            try
            {
                foreach (ListViewItem item in _fileList.Items)
                {
                    if (item.Tag is FileEntryDto entry && entry.IsDirectory && byName.TryGetValue(entry.Name, out var size))
                    {
                        item.SubItems[1].Text = FormatSize(size);
                    }
                }
            }
            finally
            {
                _fileList.EndUpdate();
            }
        }
        catch
        {
            // Best effort: folders keep "<DIR>" when the sizes cannot be computed.
        }
    }

    private FileEntryDto[] SelectedEntries() =>
        _fileList.SelectedItems.Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<FileEntryDto>()
            .ToArray();

    private async void PlaySelected(object? sender, EventArgs e)
    {
        var selected = SelectedEntries();
        if (selected.Length == 0 || selected[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file to play on the target.";
            return;
        }

        var path = Path.Combine(_currentPath, selected[0].Name);
        try
        {
            var response = await RequestAsync(Commands.MediaPlay, new { path });
            var info = response.As<MediaInfoDto>();
            _filesStatus.Text = $"Playing on target: {Path.GetFileName(path)} ({(info?.Kind ?? "?")})";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void StopMediaOnTarget(object? sender, EventArgs e)
    {
        try
        {
            await RequestAsync(Commands.MediaStop);
            _filesStatus.Text = "Playback stopped on target.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void DownloadSelected(object? sender, EventArgs e)
    {
        var selected = SelectedEntries();
        if (selected.Length == 0)
        {
            _filesStatus.Text = "Select one or more files or a folder.";
            return;
        }

        if (selected.Length == 1 && selected[0].IsDirectory)
        {
            using var zipDialog = new SaveFileDialog { FileName = selected[0].Name + ".zip", Filter = "ZIP archive|*.zip" };
            if (zipDialog.ShowDialog(FindForm()) != DialogResult.OK)
            {
                return;
            }

            await DownloadStreamAsync(Path.Combine(_currentPath, selected[0].Name), zipDialog.FileName, Commands.FileDownloadZip);
            return;
        }

        var entries = selected.Where(entry => !entry.IsDirectory).ToArray();
        if (entries.Length == 0)
        {
            _filesStatus.Text = "Select one or more files to download.";
            return;
        }

        if (entries.Length == 1)
        {
            using var dialog = new SaveFileDialog { FileName = entries[0].Name, Filter = "All files (*.*)|*.*" };
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
            {
                return;
            }

            await DownloadStreamAsync(Path.Combine(_currentPath, entries[0].Name), dialog.FileName, Commands.FileDownload);
            return;
        }

        using var folderDialog = new FolderBrowserDialog { SelectedPath = _currentPath };
        if (folderDialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        foreach (var entry in entries)
        {
            await DownloadStreamAsync(
                Path.Combine(_currentPath, entry.Name),
                Path.Combine(folderDialog.SelectedPath, entry.Name),
                Commands.FileDownload);
        }
    }

    private async Task DownloadStreamAsync(string remotePath, string localPath, string command)
    {
        var channel = _connection.AllocateChannel();
        FileStream stream;
        try
        {
            stream = File.Create(localPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
            return;
        }

        long written = 0;
        long lastReport = 0;
        var fileName = Path.GetFileName(localPath);
        _connection.RegisterChannel(
            channel,
            data =>
            {
                try
                {
                    stream.Write(data, 0, data.Length);
                    var total = Interlocked.Add(ref written, data.Length);
                    if (total - lastReport >= 1024 * 1024)
                    {
                        lastReport = total;
                        SetFilesStatus($"Downloading {fileName}: {FormatSize(total)}");
                    }
                }
                catch
                {
                    // Disk error; the end callback still disposes the stream.
                }
            },
            () =>
            {
                stream.Dispose();
                SetFilesStatus($"Downloaded {fileName} ({FormatSize(Interlocked.Read(ref written))})");
            });

        try
        {
            _filesStatus.Text = $"Downloading {fileName}…";
            await RequestAsync(command, new { path = remotePath, channel }, 600);
        }
        catch (Exception exception)
        {
            _connection.UnregisterChannel(channel);
            stream.Dispose();
            try
            {
                File.Delete(localPath);
            }
            catch
            {
                // Nothing to clean up.
            }

            ShowError(exception);
        }
    }

    private async void UploadFiles(object? sender, EventArgs e)
    {
        if (_currentPath.Length == 0)
        {
            MessageBox.Show(FindForm(), "Open a remote directory first.", "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new OpenFileDialog { Multiselect = true };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        await UploadLocalFilesAsync(dialog.FileNames);
    }

    private async Task UploadLocalFilesAsync(string[] files)
    {
        if (_currentPath.Length == 0)
        {
            MessageBox.Show(FindForm(), "Open a remote directory first.", "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        foreach (var local in files)
        {
            try
            {
                await UploadSingleFileAsync(local, Path.Combine(_currentPath, Path.GetFileName(local)));
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        await LoadFilesAsync(_currentPath);
    }

    private async Task UploadSingleFileAsync(string local, string remotePath)
    {
        var channel = _connection.AllocateChannel();
        var name = Path.GetFileName(local);
        var size = new FileInfo(local).Length;
        await RequestAsync(Commands.FileUpload, new { path = remotePath, channel, size }, 60);

        _filesStatus.Text = $"Uploading {name}…";
        await using var stream = File.OpenRead(local);
        var buffer = new byte[64 * 1024];
        long sent = 0;
        long lastReport = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            await _connection.SendBinaryAsync(channel, buffer.AsMemory(0, read));
            sent += read;
            if (sent - lastReport >= 1024 * 1024)
            {
                lastReport = sent;
                _filesStatus.Text = $"Uploading {name}: {FormatSize(sent)} / {FormatSize(size)}";
            }
        }

        await _connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
        _filesStatus.Text = $"Uploaded {name} ({FormatSize(size)})";
    }

    private async void UploadFolder(object? sender, EventArgs e)
    {
        if (_currentPath.Length == 0)
        {
            MessageBox.Show(FindForm(), "Open a remote directory first.", "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new FolderBrowserDialog();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        string[] files;
        try
        {
            files = Directory.EnumerateFiles(dialog.SelectedPath, "*", SearchOption.AllDirectories).ToArray();
        }
        catch (Exception exception)
        {
            ShowError(exception);
            return;
        }

        if (files.Length == 0)
        {
            _filesStatus.Text = "No file in that folder.";
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Upload {files.Length} file(s) from '{dialog.SelectedPath}'?",
                "Confirm upload",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        foreach (var local in files)
        {
            try
            {
                var relative = Path.GetRelativePath(dialog.SelectedPath, local);
                var remote = Path.Combine(_currentPath, relative);
                var remoteDirectory = Path.GetDirectoryName(remote);
                if (!string.IsNullOrEmpty(remoteDirectory))
                {
                    await RequestAsync(Commands.FileMkdir, new { path = remoteDirectory });
                }

                await UploadSingleFileAsync(local, remote);
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        await LoadFilesAsync(_currentPath);
    }

    private async void ComputeHash(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory)
        {
            _filesStatus.Text = "Select exactly one file.";
            return;
        }

        try
        {
            _filesStatus.Text = "Computing SHA-256…";
            var response = await RequestAsync(Commands.FileHash, new { path = Path.Combine(_currentPath, entries[0].Name) }, 120);
            var result = response.As<HashResultDto>() ?? throw new InvalidDataException("Invalid hash response");
            _filesStatus.Text = $"{result.Algorithm}: {result.Hash}";
            MessageBox.Show(
                FindForm(),
                $"{result.Algorithm}\n\n{result.Hash}\n\n{FormatSize(result.Size)}",
                "File hash",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void NewFolder(object? sender, EventArgs e)
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var name = PromptForm.Show(FindForm(), "New folder", "Folder name:");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.FileMkdir, new { path = Path.Combine(_currentPath, name.Trim()) });
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void RenameSelected(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1)
        {
            _filesStatus.Text = "Select exactly one file or folder to rename.";
            return;
        }

        var entry = entries[0];
        var newName = PromptForm.Show(FindForm(), "Rename", "New name:", entry.Name);
        if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == entry.Name)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.FileRename, new
            {
                path = Path.Combine(_currentPath, entry.Name),
                newPath = Path.Combine(_currentPath, newName.Trim())
            });
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void CopySelected(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length == 0)
        {
            return;
        }

        var destination = PromptForm.Show(FindForm(), "Copy", "Destination folder:", _currentPath);
        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        foreach (var entry in entries)
        {
            try
            {
                await RequestAsync(Commands.FileCopy, new
                {
                    path = Path.Combine(_currentPath, entry.Name),
                    newPath = Path.Combine(destination.Trim(), entry.Name),
                    overwrite = false
                });
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        if (string.Equals(destination.Trim(), _currentPath, StringComparison.OrdinalIgnoreCase))
        {
            await LoadFilesAsync(_currentPath);
        }
    }

    private async void ShowSelectedProperties(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1)
        {
            _filesStatus.Text = "Select exactly one file or folder.";
            return;
        }

        try
        {
            var path = Path.Combine(_currentPath, entries[0].Name);
            var response = await RequestAsync(Commands.FileProperties, new { path });
            var properties = response.As<FilePropertiesDto>() ?? throw new InvalidDataException("Invalid properties response");
            using var dialog = new FilePropertiesForm(properties);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void FindFiles(object? sender, EventArgs e)
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var pattern = PromptForm.Show(FindForm(), "Find files", "Pattern (for example *.log):", "*");
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return;
        }

        try
        {
            _filesStatus.Text = "Searching…";
            var response = await RequestAsync(Commands.FileSearch, new { path = _currentPath, pattern, maxResults = 1000 }, 120);
            var results = response.As<FileSearchDto>() ?? throw new InvalidDataException("Invalid search response");
            using var dialog = new SearchResultsForm(results.Entries);
            dialog.ShowDialog(FindForm());
            if (dialog.SelectedFolder is not null)
            {
                await LoadFilesAsync(dialog.SelectedFolder);
            }
            else
            {
                _filesStatus.Text = $"{results.Entries.Length} result(s)";
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void DeleteSelected(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length == 0)
        {
            return;
        }

        var description = entries.Length == 1
            ? $"'{Path.Combine(_currentPath, entries[0].Name)}'"
            : $"{entries.Length} selected items";
        var folders = entries.Any(entry => entry.IsDirectory);
        var warning = folders ? " Folders are deleted with everything inside them." : "";
        if (MessageBox.Show(
                FindForm(),
                $"Delete {description}?{warning}",
                "Confirm delete",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        foreach (var entry in entries)
        {
            try
            {
                await RequestAsync(Commands.FileDelete, new { path = Path.Combine(_currentPath, entry.Name) });
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        await LoadFilesAsync(_currentPath);
    }

    private void EditSelected(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory)
        {
            _filesStatus.Text = "Select exactly one file to edit.";
            return;
        }

        OpenEditor(Path.Combine(_currentPath, entries[0].Name), false);
    }

    private void NewFile(object? sender, EventArgs e)
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var name = PromptForm.Show(FindForm(), "New file", "File name:");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        OpenEditor(Path.Combine(_currentPath, name.Trim()), true);
    }

    private void OpenEditor(string remotePath, bool isNew)
    {
        using var editor = new TextEditorForm(_connection, remotePath, isNew);
        editor.ShowDialog(FindForm());
        if (editor.Saved)
        {
            _ = LoadFilesAsync(_currentPath);
        }
    }

    private int GetFileIconIndex(string name, bool isDirectory)
    {
        var key = isDirectory ? "dir" : Path.GetExtension(name).ToLowerInvariant();
        if (_fileIconIndex.TryGetValue(key, out var index))
        {
            return index;
        }

        using var icon = ShellIcons.Get(name, isDirectory);
        if (icon is null)
        {
            return -1;
        }

        _fileIcons.Images.Add(icon);
        index = _fileIcons.Images.Count - 1;
        _fileIconIndex[key] = index;
        return index;
    }

    private void SetFilesStatus(string text)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (!IsDisposed)
            {
                _filesStatus.Text = text;
            }
        });
    }
}
