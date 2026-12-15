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
    private readonly List<string> _forwardHistory = new();
    private readonly ComboBox _favoriteFolders = new();
    private string? _pendingSelection;
    private readonly TextBox _localPath = new();
    private readonly ListView _localList = new();
    private readonly Button _localUpload = new();
    private readonly NumericUpDown _webDavPort = new();
    private readonly Button _webDavButton = new();
    private readonly CheckBox _openAfterDownload = new();
    private readonly CheckBox _compressTransfers = new();
    private WebDavServer? _webDav;
    private readonly ListView _transfers = new();
    private readonly NumericUpDown _uploadLimit = new();
    private readonly List<string> _operationHistory = new();

    private sealed class Transfer
    {
        public volatile bool Cancelled;
    }
    private FileEntryDto[] _currentEntries = Array.Empty<FileEntryDto>();
    private int _sortColumn = -1;
    private bool _sortAscending = true;
    private string _currentPath = "";
    private bool _updatingDrives;

    private TabPage CreateFilesTab()
    {
        var page = new TabPage("Files");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };

        _filePath.Width = 300;
        _filePath.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await LoadFilesAsync(_filePath.Text);
            }
            else if (e.KeyCode == Keys.Tab)
            {
                e.SuppressKeyPress = true;
                await CompleteRemotePathAsync();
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
            _forwardHistory.Add(_currentPath);
            _ = LoadFilesAsync(previous, recordHistory: false);
        };

        var forward = new Button { Text = "Forward", Width = 65 };
        forward.Click += (_, _) =>
        {
            if (_forwardHistory.Count == 0)
            {
                return;
            }

            var next = _forwardHistory[^1];
            _forwardHistory.RemoveAt(_forwardHistory.Count - 1);
            _fileHistory.Add(_currentPath);
            _ = LoadFilesAsync(next, recordHistory: false);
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

        var syncFolder = new Button { Text = "Sync folder", Width = 90 };
        syncFolder.Click += SyncFolder;

        var findInFiles = new Button { Text = "Find in files…", Width = 100 };
        findInFiles.Click += (_, _) => _ = FindInFilesAsync();

        _favoriteFolders.DropDownStyle = ComboBoxStyle.DropDownList;
        _favoriteFolders.Width = 150;
        _favoriteFolders.SelectedIndexChanged += (_, _) =>
        {
            if (_favoriteFolders.SelectedItem is not string favorite || favorite.Length == 0)
            {
                return;
            }

            if (File.Exists(favorite))
            {
                _pendingSelection = favorite;
                _ = LoadFilesAsync(Path.GetDirectoryName(favorite) ?? favorite);
            }
            else
            {
                _ = LoadFilesAsync(favorite);
            }
        };
        LoadFavoriteFolders();

        var addFavorite = new Button { Text = "★", Width = 30 };
        addFavorite.Click += (_, _) => ToggleFavoriteFolder();

        var history = new Button { Text = "History", Width = 65 };
        history.Click += (_, _) => ShowOperationHistory();

        _webDavPort.Width = 60;
        _webDavPort.Minimum = 1;
        _webDavPort.Maximum = 65535;
        _webDavPort.Value = 8181;
        _webDavButton.Text = "WebDAV";
        _webDavButton.Width = 90;
        _webDavButton.Click += (_, _) => ToggleWebDav();

        _compressTransfers.Text = "Compress";
        _compressTransfers.AutoSize = true;
        _compressTransfers.Padding = new Padding(8, 7, 0, 0);
        _compressTransfers.Checked = true;

        _openAfterDownload.Text = "Open after";
        _openAfterDownload.AutoSize = true;
        _openAfterDownload.Padding = new Padding(8, 7, 0, 0);
        _uploadLimit.Width = 60;
        _uploadLimit.Maximum = 100000;
        _uploadLimit.Increment = 100;
        _uploadLimit.Value = 0;

        _fileFilter.Width = 120;
        _fileFilter.PlaceholderText = "Filter…";
        _fileFilter.TextChanged += (_, _) => RefreshFileList();

        toolbar.Controls.AddRange(new Control[]
        {
            _filePath, go, back, forward, up, refresh, _driveCombo, _fileFilter,
            download, play, upload, uploadFolder, syncFolder, findInFiles, _favoriteFolders, addFavorite, history, _webDavPort, _webDavButton, _uploadLimit, _openAfterDownload, _compressTransfers, newFolder, rename, edit, newFile, find, delete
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
        _fileList.Columns.Add("Type", 90);
        _fileList.Columns.Add("Modified", 160);
        _fileList.Columns.Add("Attributes", 110);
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
        fileMenu.Items.Add("MD5 hash", null, (_, _) => _ = ComputeHashAsync("MD5"));
        fileMenu.Items.Add("SHA-1 hash", null, (_, _) => _ = ComputeHashAsync("SHA-1"));
        fileMenu.Items.Add("SHA-512 hash", null, (_, _) => _ = ComputeHashAsync("SHA-512"));
        fileMenu.Items.Add("Hash selected files…", null, (_, _) => _ = HashSelectedAsync());
        fileMenu.Items.Add(new ToolStripSeparator());
        fileMenu.Items.Add("Copy selected path", null, (_, _) =>
        {
            var entries = SelectedEntries();
            if (entries.Length > 0)
            {
                Clipboard.SetText(Path.Combine(_currentPath, entries[0].Name));
            }
        });
        fileMenu.Items.Add("Copy selected paths", null, (_, _) =>
        {
            var entries = SelectedEntries();
            if (entries.Length > 0)
            {
                Clipboard.SetText(string.Join(Environment.NewLine, entries.Select(entry => Path.Combine(_currentPath, entry.Name))));
            }
        });
        fileMenu.Items.Add("Copy current folder path", null, (_, _) =>
        {
            if (_currentPath.Length > 0)
            {
                Clipboard.SetText(_currentPath);
            }
        });
        fileMenu.Items.Add("Copy path with size", null, (_, _) =>
        {
            var entries = SelectedEntries();
            if (entries.Length > 0)
            {
                Clipboard.SetText($"{FormatSize(entries[0].Size)}  {Path.Combine(_currentPath, entries[0].Name)}");
            }
        });
        fileMenu.Items.Add("Batch rename (regex)…", null, (_, _) => _ = BatchRenameAsync());
        fileMenu.Items.Add("Attributes…", null, (_, _) => _ = ChangeAttributesAsync());
        fileMenu.Items.Add("Touch date…", null, (_, _) => _ = TouchSelectedAsync());
        fileMenu.Items.Add("Bookmark selected file", null, (_, _) => BookmarkSelectedFile());
        fileMenu.Items.Add(new ToolStripSeparator());
        var toolsMenu = new ToolStripMenuItem("Tools");
        toolsMenu.DropDownItems.Add("Concatenate selected files…", null, (_, _) => _ = ConcatSelectedAsync());
        toolsMenu.DropDownItems.Add("Split file…", null, (_, _) => _ = SplitSelectedAsync());
        toolsMenu.DropDownItems.Add("Batch replace in selected files…", null, (_, _) => _ = BatchReplaceAsync());
        toolsMenu.DropDownItems.Add("Create manifest…", null, (_, _) => _ = CreateManifestAsync());
        toolsMenu.DropDownItems.Add("Verify manifest…", null, (_, _) => _ = VerifyManifestAsync());
        fileMenu.Items.Add(toolsMenu);
        fileMenu.Items.Add("Disk usage of this folder…", null, (_, _) => _ = ShowDiskUsageAsync());
        fileMenu.Items.Add("Delete (recycle bin)", null, (_, _) => DeleteSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Delete permanently", null, (_, _) => DeletePermanentlySelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Extract here", null, (_, _) => ExtractSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Who locks this file?", null, (_, _) => FindFileLocks(null, EventArgs.Empty));
        fileMenu.Items.Add("Preview image", null, (_, _) => PreviewSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Permissions…", null, (_, _) => _ = ShowAclAsync());
        fileMenu.Items.Add("Install MSI silently", null, (_, _) => _ = InstallMsiAsync());
        fileMenu.Items.Add("Open locally", null, (_, _) => _ = OpenLocallyAsync());
        fileMenu.Items.Add("Hex view…", null, (_, _) => _ = OpenHexViewAsync());
        fileMenu.Items.Add("Diff two files…", null, (_, _) => _ = DiffSelectedAsync());
        fileMenu.Items.Add("Compare with local folder…", null, (_, _) => _ = CompareFoldersAsync());
        _fileList.ContextMenuStrip = fileMenu;

        _filesStatus.Dock = DockStyle.Bottom;        _filesStatus.Height = 22;
        _filesStatus.TextAlign = ContentAlignment.MiddleLeft;
        _filesStatus.Padding = new Padding(6, 0, 0, 0);
        _filesStatus.Text = "Open the tab to connect, then press Go.";

        _transfers.View = View.Details;
        _transfers.Dock = DockStyle.Bottom;
        _transfers.Height = 110;
        _transfers.FullRowSelect = true;
        _transfers.GridLines = true;
        _transfers.Columns.Add("Name", 220);
        _transfers.Columns.Add("Direction", 70);
        _transfers.Columns.Add("Size", 90);
        _transfers.Columns.Add("Status", 220);
        var transferMenu = new ContextMenuStrip();
        transferMenu.Items.Add("Cancel", null, (_, _) => CancelSelectedTransfer());
        _transfers.ContextMenuStrip = transferMenu;

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 380 };

        _localPath.Dock = DockStyle.Top;
        _localPath.Text = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        _localPath.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                LoadLocalFiles();
            }
        };
        _localList.Dock = DockStyle.Fill;
        _localList.View = View.Details;
        _localList.FullRowSelect = true;
        _localList.GridLines = true;
        _localList.Columns.Add("Local name", 240);
        _localList.Columns.Add("Size", 90);
        _localList.DoubleClick += (_, _) =>
        {
            if (_localList.SelectedItems.Count == 0 || _localList.SelectedItems[0].Tag is not string selected)
            {
                return;
            }

            if (Directory.Exists(selected))
            {
                _localPath.Text = selected;
                LoadLocalFiles();
            }
            else
            {
                _ = UploadLocalSelectionAsync();
            }
        };
        _localUpload.Text = "Upload →";
        _localUpload.Dock = DockStyle.Bottom;
        _localUpload.Height = 28;
        _localUpload.Click += (_, _) => _ = UploadLocalSelectionAsync();

        split.Panel1.Controls.Add(_localList);
        split.Panel1.Controls.Add(_localPath);
        split.Panel1.Controls.Add(_localUpload);
        split.Panel2.Controls.Add(_fileList);

        page.Controls.Add(split);
        page.Controls.Add(toolbar);
        page.Controls.Add(_transfers);
        page.Controls.Add(_filesStatus);
        LoadLocalFiles();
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

    /// <summary>Tab in the path box completes the last segment from the remote listing.</summary>
    private async Task CompleteRemotePathAsync()
    {
        try
        {
            var typed = _filePath.Text.Trim();
            if (typed.Length == 0)
            {
                return;
            }

            var parent = Path.GetDirectoryName(typed);
            var prefix = Path.GetFileName(typed);
            if (string.IsNullOrEmpty(parent))
            {
                return;
            }

            var response = await RequestAsync(Commands.FileList, new { path = parent }, 30);
            var listing = response.As<FileListDto>();
            if (listing is null)
            {
                return;
            }

            var match = listing.Entries
                .Where(entry => entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (match is null)
            {
                return;
            }

            _filePath.Text = Path.Combine(parent, match.Name) + (match.IsDirectory ? "\\" : "");
            _filePath.SelectionStart = _filePath.TextLength;
        }
        catch
        {
            // Completion is best effort.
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
                _forwardHistory.Clear();
                if (_fileHistory.Count > 50)
                {
                    _fileHistory.RemoveAt(0);
                }
            }

            _currentPath = listing.Path;
            _filePath.Text = listing.Path;
            _currentEntries = listing.Entries;
            RefreshFileList();
            if (_pendingSelection is { } pending
                && string.Equals(Path.GetDirectoryName(pending), listing.Path, StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(pending);
                foreach (ListViewItem item in _fileList.Items)
                {
                    if (item.Text.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        item.Selected = true;
                        item.EnsureVisible();
                        break;
                    }
                }

                _pendingSelection = null;
            }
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
                ? entries.OrderBy(entry => entry.IsDirectory).ThenBy(entry => Path.GetExtension(entry.Name))
                : entries.OrderBy(entry => entry.IsDirectory).ThenByDescending(entry => Path.GetExtension(entry.Name)),
            3 => _sortAscending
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
                    ImageIndex = GetFileIconIndex(entry.Name, entry.IsDirectory),
                    ForeColor = ColorForEntry(entry)
                };
                item.SubItems.Add(entry.IsDirectory ? "<DIR>" : FormatSize(entry.Size));
                item.SubItems.Add(entry.IsDirectory
                    ? "Folder"
                    : Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } extension
                        ? extension
                        : "File");
                item.SubItems.Add(entry.Modified.LocalDateTime.ToString("g"));
                item.SubItems.Add(entry.Attributes);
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
    private string FavoritesPath => Path.Combine(
        AppContext.BaseDirectory,
        "favorites",
        (_connection.Hello?.Name ?? "unknown").Replace('\\', '_').Replace('/', '_') + ".txt");

    private void LoadFavoriteFolders()
    {
        _favoriteFolders.Items.Clear();
        try
        {
            if (File.Exists(FavoritesPath))
            {
                foreach (var line in File.ReadAllLines(FavoritesPath).Where(line => line.Trim().Length > 0))
                {
                    _favoriteFolders.Items.Add(line);
                }
            }
        }
        catch
        {
            // Favorites are best effort.
        }
    }

    private void BookmarkSelectedFile()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file to bookmark.";
            return;
        }

        var fullPath = Path.Combine(_currentPath, entries[0].Name);
        var items = _favoriteFolders.Items.Cast<object>().Select(item => item.ToString() ?? "").ToList();
        if (!items.Contains(fullPath))
        {
            items.Add(fullPath);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FavoritesPath)!);
            File.WriteAllLines(FavoritesPath, items);
                LoadFavoriteFolders();
                _filesStatus.Text = $"Bookmarked: {fullPath}";
            }
            catch
            {
                _filesStatus.Text = "Bookmark could not be saved.";
            }
        }
    }

    private void ToggleFavoriteFolder()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var items = _favoriteFolders.Items.Cast<object>().Select(item => item.ToString() ?? "").ToList();
        var added = !items.Remove(_currentPath);
        if (added)
        {
            items.Add(_currentPath);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FavoritesPath)!);
            File.WriteAllLines(FavoritesPath, items);
        }
        catch
        {
            // Favorites are best effort.
        }

        LoadFavoriteFolders();
        _filesStatus.Text = added ? $"Added favorite: {_currentPath}" : $"Removed favorite: {_currentPath}";
    }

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

            var transfer = AddTransferItem(selected[0].Name, "zip");
            _ = DownloadStreamAsync(Path.Combine(_currentPath, selected[0].Name), zipDialog.FileName, Commands.FileDownloadZip, transfer);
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

            var transfer = AddTransferItem(entries[0].Name, "file");
            _ = DownloadStreamAsync(Path.Combine(_currentPath, entries[0].Name), dialog.FileName, Commands.FileDownload, transfer, _compressTransfers.Checked);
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

    private async Task DownloadStreamAsync(string remotePath, string localPath, string command, ListViewItem? transfer = null, bool compress = false)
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
        var transferState = new Transfer();
        if (transfer is not null)
        {
            transfer.Tag = transferState;
        }

        _connection.RegisterChannel(
            channel,
            data =>
            {
                try
                {
                    if (transferState.Cancelled)
                    {
                        return;
                    }

                    var chunk = compress ? TransferCompression.Decompress(data) : data;
                    stream.Write(chunk, 0, chunk.Length);
                    var total = Interlocked.Add(ref written, chunk.Length);
                    if (total - lastReport >= 1024 * 1024)
                    {
                        lastReport = total;
                        SetFilesStatus($"Downloading {fileName}: {FormatSize(total)}");
                        if (transfer is not null)
                        {
                            transfer.SubItems[3].Text = $"downloading {FormatSize(total)}";
                        }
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
                if (transferState.Cancelled)
                {
                    try
                    {
                        File.Delete(localPath);
                    }
                    catch
                    {
                        // Nothing to clean up.
                    }

                    if (transfer is not null)
                    {
                        transfer.SubItems[3].Text = "cancelled";
                    }

                    SetFilesStatus($"Download cancelled: {fileName}");
                    return;
                }

                SetFilesStatus($"Downloaded {fileName} ({FormatSize(Interlocked.Read(ref written))})");
                RecordOperation($"Download {fileName} -> {localPath} ({FormatSize(Interlocked.Read(ref written))})");
                if (transfer is not null)
                {
                    transfer.SubItems[2].Text = FormatSize(Interlocked.Read(ref written));
                    transfer.SubItems[3].Text = "done";
                }

                System.Media.SystemSounds.Asterisk.Play();

                if (command == Commands.FileDownload)
                {
                    _ = VerifyDownloadAsync(remotePath, localPath, fileName);
                    BeginInvoke(() =>
                    {
                        if (_openAfterDownload.Checked)
                        {
                            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(localPath) { UseShellExecute = true }); } catch { }
                        }
                    });
                }
            });

        try
        {
            _filesStatus.Text = $"Downloading {fileName}…";
            await RequestAsync(command, new { path = remotePath, channel, compress }, 600);
            if (transfer is not null)
            {
                transfer.SubItems[1].Text = command == Commands.FileDownloadZip ? "zip" : "file";
            }
        }
        catch (Exception exception)
        {
            _connection.UnregisterChannel(channel);
            stream.Dispose();
            if (transfer is not null)
            {
                transfer.SubItems[3].Text = "error";
            }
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

    /// <summary>Compares the downloaded file with the agent's SHA-256 of the remote file.</summary>
    private async Task VerifyDownloadAsync(string remotePath, string localPath, string fileName)
    {
        try
        {
            var response = await RequestAsync(Commands.FileHash, new { path = remotePath }, 120);
            var remote = response.As<HashResultDto>();
            if (remote is null || !File.Exists(localPath))
            {
                return;
            }

            string localHash;
            await using (var stream = File.OpenRead(localPath))
            {
                localHash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
            }

            SetFilesStatus(string.Equals(remote.Hash, localHash, StringComparison.OrdinalIgnoreCase)
                ? $"Downloaded {fileName}: checksum OK (SHA-256)"
                : $"Downloaded {fileName}: CHECKSUM MISMATCH !");
        }
        catch (Exception exception)
        {
            _filesStatus.Text = $"Checksum not verified for {fileName}: {exception.Message}";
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

        // Two parallel transfers: the connection serializes the writes anyway,
        // but the local reads and preparation overlap.
        using var throttle = new SemaphoreSlim(2);
        await Task.WhenAll(files.Select(async local =>
        {
            await throttle.WaitAsync();
            try
            {
                await UploadSingleFileAsync(local, Path.Combine(_currentPath, Path.GetFileName(local)));
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
            finally
            {
                throttle.Release();
            }
        }));

        await LoadFilesAsync(_currentPath);
    }

    private async Task UploadSingleFileAsync(string local, string remotePath)
    {
        var name = Path.GetFileName(local);
        var size = new FileInfo(local).Length;
        var offset = await GetRemoteSizeAsync(remotePath);
        if (offset > size)
        {
            offset = 0;
        }

        if (offset == size && size > 0)
        {
            // Deduplicate: only skip when the content is really identical.
            try
            {
                var remoteHash = (await RequestAsync(Commands.FileHash, new { path = remotePath }, 120)).As<HashResultDto>();
                string localHash;
                await using (var localStream = File.OpenRead(local))
                {
                    localHash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(localStream));
                }

                if (remoteHash is not null && string.Equals(remoteHash.Hash, localHash, StringComparison.OrdinalIgnoreCase))
                {
                    _filesStatus.Text = $"{name} is identical on the target - skipped (deduplicated).";
                    return;
                }

                offset = 0; // same size but different content: overwrite
            }
            catch
            {
                // Hash check is best effort: upload normally on error.
                offset = 0;
            }
        }

        var channel = _connection.AllocateChannel();
        var compress = _compressTransfers.Checked;
        await RequestAsync(Commands.FileUpload, new { path = remotePath, channel, size, offset, compress }, 60);

        var transfer = AddTransferItem(name, "upload");
        transfer.SubItems[2].Text = FormatSize(size);
        transfer.SubItems[3].Text = offset > 0 ? $"resuming at {FormatSize(offset)}" : "uploading";
        var limitBytes = (long)_uploadLimit.Value * 1024;
        var throttleWatch = System.Diagnostics.Stopwatch.StartNew();
        _filesStatus.Text = offset > 0 ? $"Resuming {name} at {FormatSize(offset)}…" : $"Uploading {name}…";
        await using var stream = File.OpenRead(local);
        stream.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[64 * 1024];
        long sent = offset;
        long lastReport = offset;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            var chunk = compress ? TransferCompression.Compress(buffer[..read]) : buffer[..read];
            await _connection.SendBinaryAsync(channel, chunk);
            sent += read;
            if (limitBytes > 0)
            {
                var wait = sent * 1000.0 / limitBytes - throttleWatch.ElapsedMilliseconds;
                if (wait > 5)
                {
                    await Task.Delay((int)wait);
                }
            }
            if (sent - lastReport >= 1024 * 1024)
            {
                lastReport = sent;
                _filesStatus.Text = $"Uploading {name}: {FormatSize(sent)} / {FormatSize(size)}";
            }
        }

        await _connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
        _filesStatus.Text = $"Uploaded {name} ({FormatSize(size)})";
        transfer.SubItems[3].Text = "done";
        RecordOperation($"Upload {name} -> {remotePath} ({FormatSize(size)})");
    }

    private async Task<long> GetRemoteSizeAsync(string remotePath)
    {
        try
        {
            var response = await RequestAsync(Commands.FileProperties, new { path = remotePath }, 30);
            var properties = response.As<FilePropertiesDto>();
            return properties is { IsDirectory: false } ? properties.Size : 0;
        }
        catch
        {
            return 0; // the file does not exist yet
        }
    }

    /// <summary>Uploads a whole local tree into the current remote folder; never deletes anything remotely.</summary>
    private async void SyncFolder(object? sender, EventArgs e)
    {
        if (_currentPath.Length == 0)
        {
            _filesStatus.Text = "Open the remote folder first.";
            return;
        }

        using var dialog = new FolderBrowserDialog { Description = "Local folder to mirror into the remote folder" };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        var localRoot = dialog.SelectedPath;
        var remoteRoot = _currentPath;
        if (MessageBox.Show(
                FindForm(),
                $"Upload {localRoot} into {remoteRoot}?\n\nExisting files are updated, nothing is ever deleted.",
                "Sync folder",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(localRoot, "*", SearchOption.AllDirectories).Prepend(localRoot))
            {
                var relative = Path.GetRelativePath(localRoot, directory);
                var remoteDirectory = relative == "." ? remoteRoot : Path.Combine(remoteRoot, relative);
                await RequestAsync(Commands.FileMkdir, new { path = remoteDirectory });
            }

            foreach (var local in Directory.EnumerateFiles(localRoot, "*", SearchOption.AllDirectories))
            {
                await UploadSingleFileAsync(local, Path.Combine(remoteRoot, Path.GetRelativePath(localRoot, local)));
            }

            _filesStatus.Text = $"Synced {localRoot} into {remoteRoot}.";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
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

    private async void ComputeHash(object? sender, EventArgs e) => await ComputeHashAsync("SHA-256");

    private async Task HashSelectedAsync()
    {
        var entries = SelectedEntries().Where(entry => !entry.IsDirectory).ToArray();
        if (entries.Length == 0)
        {
            _filesStatus.Text = "Select files to hash.";
            return;
        }

        var rows = new List<string[]>();
        foreach (var entry in entries)
        {
            try
            {
                var path = Path.Combine(_currentPath, entry.Name);
                var response = await RequestAsync(Commands.FileHash, new { path, algorithm = "SHA-256" }, 300);
                var result = response.As<HashResultDto>();
                rows.Add(new[] { entry.Name, result?.Algorithm ?? "", result?.Hash ?? "", FormatSize(result?.Size ?? 0) });
            }
            catch (Exception exception)
            {
                rows.Add(new[] { entry.Name, "error", exception.Message, "" });
            }
        }

        using var dialog = new TextListForm("File hashes", new[] { "Name", "Algorithm", "Hash", "Size" }, rows.ToArray());
        dialog.ShowDialog(FindForm());
    }

    private async Task ComputeHashAsync(string algorithm)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory)
        {
            _filesStatus.Text = "Select exactly one file.";
            return;
        }

        try
        {
            _filesStatus.Text = $"Computing {algorithm}…";
            var response = await RequestAsync(
                Commands.FileHash,
                new { path = Path.Combine(_currentPath, entries[0].Name), algorithm },
                120);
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

    private async void DeleteSelected(object? sender, EventArgs e) => await DeleteSelectedAsync(false);

    private async void DeletePermanentlySelected(object? sender, EventArgs e) => await DeleteSelectedAsync(true);

    private async Task DeleteSelectedAsync(bool permanent)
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
        var verb = permanent ? "Permanently delete" : "Move to the recycle bin";
        if (MessageBox.Show(
                FindForm(),
                $"{verb} {description}?{warning}",
                permanent ? "Confirm permanent delete" : "Confirm delete",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        foreach (var entry in entries)
        {
            try
            {
                await RequestAsync(Commands.FileDelete, new { path = Path.Combine(_currentPath, entry.Name), permanent });
                RecordOperation($"Delete {Path.Combine(_currentPath, entry.Name)}{(permanent ? " (permanent)" : " (recycle bin)")}");
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        await LoadFilesAsync(_currentPath);
    }

    private async void ExtractSelected(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory
            || !(entries[0].Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                 || entries[0].Name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
                 || entries[0].Name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
                 || entries[0].Name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)))
        {
            _filesStatus.Text = "Select one .zip, .tar, .tar.gz or .tgz archive to extract.";
            return;
        }

        var archive = Path.Combine(_currentPath, entries[0].Name);
        var destination = Path.Combine(_currentPath, Path.GetFileNameWithoutExtension(entries[0].Name));
        try
        {
            await RequestAsync(Commands.FileExtract, new { path = archive, destination }, 120);
            _filesStatus.Text = $"Extracted {entries[0].Name} into {destination}";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private static readonly HashSet<string> PreviewExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"
    };

    private async void PreviewSelected(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one image file to preview.";
            return;
        }

        var extension = Path.GetExtension(entries[0].Name);
        if (!PreviewExtensions.Contains(extension))
        {
            _filesStatus.Text = "Not an image (png, jpg, gif, bmp, webp).";
            return;
        }

        var remote = Path.Combine(_currentPath, entries[0].Name);
        var temp = Path.Combine(Path.GetTempPath(), "argus-preview-" + Guid.NewGuid().ToString("N") + extension.ToLowerInvariant());
        try
        {
            await DownloadStreamAsync(remote, temp, Commands.FileDownload);
            using var preview = new ImagePreviewForm(entries[0].Name, temp);
            preview.ShowDialog(FindForm());
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }
    }

    private async Task ShowAclAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file or folder.";
            return;
        }

        var path = Path.Combine(_currentPath, entries[0].Name);
        while (true)
        {
            try
            {
                var response = await RequestAsync(Commands.FileAcl, new { path }, 60);
                var acl = response.As<FileAclDto>() ?? throw new InvalidDataException("Invalid ACL response");
                using var dialog = new AclForm(acl);
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK || !dialog.TakeOwnershipRequested)
                {
                    return;
                }

                await RequestAsync(Commands.FileAclTakeOwnership, new { path }, 60);
            }
            catch (Exception exception)
            {
                ShowError(exception);
                return;
            }
        }
    }

    /// <summary>Downloads a remote file to the local temp folder and opens it with the default application.</summary>
    private async Task OpenLocallyAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file to open locally.";
            return;
        }

        var remote = Path.Combine(_currentPath, entries[0].Name);
        var temp = Path.Combine(
            Path.GetTempPath(),
            "argus-open-" + Guid.NewGuid().ToString("N") + Path.GetExtension(entries[0].Name));
        try
        {
            await DownloadStreamAsync(remote, temp, Commands.FileDownload);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(temp) { UseShellExecute = true });
            _filesStatus.Text = $"Opened {entries[0].Name} locally.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task FindInFilesAsync()
    {
        if (_currentPath.Length == 0)
        {
            _filesStatus.Text = "Open a folder first.";
            return;
        }

        var pattern = PromptForm.Show(FindForm(), "Find in files", "Text to search (case-insensitive):");
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return;
        }

        try
        {
            _filesStatus.Text = "Searching…";
            var response = await RequestAsync(Commands.FileGrep, new { path = _currentPath, pattern, maxResults = 500 }, 300);
            var result = response.As<GrepResultDto>() ?? throw new InvalidDataException("Invalid grep response");
            _filesStatus.Text = $"{result.Matches.Length} match(es){(result.Truncated ? " (truncated)" : "")}";
            using var dialog = new TextListForm(
                $"Search '{pattern}' - {result.Matches.Length} match(es)",
                new[] { "File", "Line", "Text" },
                result.Matches.Select(match => new[] { match.Path, match.Line.ToString(), match.Text }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private ListViewItem AddTransferItem(string name, string direction)
    {
        var item = new ListViewItem(name);
        item.SubItems.Add(direction);
        item.SubItems.Add("");
        item.SubItems.Add("queued");
        _transfers.Items.Insert(0, item);
        return item;
    }

    private void CancelSelectedTransfer()
    {
        if (_transfers.SelectedItems.Count == 0 || _transfers.SelectedItems[0].Tag is not Transfer transfer)
        {
            return;
        }

        transfer.Cancelled = true;
        _transfers.SelectedItems[0].SubItems[3].Text = "cancelling…";
    }

    /// <summary>Fills the local pane of the two-panel explorer.</summary>
    private void LoadLocalFiles()
    {
        try
        {
            var directory = new DirectoryInfo(_localPath.Text.Trim());
            if (!directory.Exists)
            {
                return;
            }

            _localList.BeginUpdate();
            _localList.Items.Clear();
            foreach (var sub in directory.EnumerateDirectories())
            {
                try
                {
                    var item = new ListViewItem(sub.Name) { Tag = sub.FullName };
                    item.SubItems.Add("<DIR>");
                    _localList.Items.Add(item);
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
                    var item = new ListViewItem(file.Name) { Tag = file.FullName };
                    item.SubItems.Add(FormatSize(file.Length));
                    _localList.Items.Add(item);
                }
                catch
                {
                    // Inaccessible entry.
                }
            }

            _localList.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task UploadLocalSelectionAsync()
    {
        if (_currentPath.Length == 0)
        {
            _filesStatus.Text = "Open the remote folder first.";
            return;
        }

        var selected = _localList.SelectedItems.Cast<ListViewItem>()
            .Select(item => item.Tag as string)
            .Where(path => path is not null && File.Exists(path))
            .Select(path => path!)
            .ToArray();
        if (selected.Length == 0)
        {
            _filesStatus.Text = "Select local files to upload.";
            return;
        }

        await UploadLocalFilesAsync(selected);
    }

    /// <summary>Starts/stops a read-only WebDAV endpoint on the current remote folder.</summary>
    private void ToggleWebDav()
    {
        if (_webDav is not null)
        {
            _webDav.Dispose();
            _webDav = null;
            _webDavButton.Text = "WebDAV";
            _filesStatus.Text = "WebDAV stopped.";
            return;
        }

        if (_currentPath.Length == 0)
        {
            _filesStatus.Text = "Open a folder first.";
            return;
        }

        try
        {
            _webDav = new WebDavServer(_connection, (int)_webDavPort.Value, _currentPath);
            _webDavButton.Text = "Stop WebDAV";
            _filesStatus.Text = $"WebDAV (read-only): {_webDav.Url} -> {_currentPath}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void CleanupFiles()
    {
        _webDav?.Dispose();
        _webDav = null;
    }

    private static Color ColorForEntry(FileEntryDto entry)
    {
        if (entry.IsDirectory)
        {
            return Theme.TextColor;
        }

        return Path.GetExtension(entry.Name).ToLowerInvariant() switch
        {
            ".exe" or ".dll" or ".msi" or ".bat" or ".cmd" or ".ps1" or ".vbs" => Color.IndianRed,
            ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => Color.DarkOrange,
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" => Color.MediumSeaGreen,
            ".mp3" or ".mp4" or ".wav" or ".avi" or ".mkv" => Color.MediumOrchid,
            ".txt" or ".md" or ".log" or ".json" or ".xml" or ".cs" or ".js" or ".py" => Color.CornflowerBlue,
            ".ini" or ".toml" or ".yaml" or ".yml" or ".config" => Color.CadetBlue,
            _ => Theme.TextColor
        };
    }

    private void RecordOperation(string text)
    {
        _operationHistory.Add($"{DateTime.Now:HH:mm:ss}  {text}");
        if (_operationHistory.Count > 500)
        {
            _operationHistory.RemoveAt(0);
        }
    }

    private void ShowOperationHistory()
    {
        using var dialog = new TextListForm(
            "File operation history",
            new[] { "Operation" },
            _operationHistory.Count == 0
                ? new[] { new[] { "(nothing yet)" } }
                : _operationHistory.AsEnumerable().Reverse().Select(entry => new[] { entry }).ToArray());
        dialog.ShowDialog(FindForm());
    }

    private async Task ShowDiskUsageAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        try
        {
            _filesStatus.Text = "Computing folder sizes…";
            var response = await RequestAsync(Commands.FileFolderSizes, new { path = _currentPath }, 300);
            var sizes = response.As<FolderSizesDto>() ?? throw new InvalidDataException("Invalid sizes response");
            var total = sizes.Folders.Sum(folder => folder.Size);
            using var dialog = new TextListForm(
                $"Disk usage - {_currentPath} ({FormatSize(total)} in folders)",
                new[] { "Folder", "Size" },
                sizes.Folders
                    .OrderByDescending(folder => folder.Size)
                    .Select(folder => new[] { folder.Name, FormatSize(folder.Size) })
                    .ToArray());
            dialog.ShowDialog(FindForm());
            _filesStatus.Text = $"Disk usage computed ({FormatSize(total)}).";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task CompareFoldersAsync()
    {
        if (_currentPath.Length == 0)
        {
            _filesStatus.Text = "Open the remote folder first.";
            return;
        }

        var localPath = _localPath.Text.Trim();
        if (!Directory.Exists(localPath))
        {
            _filesStatus.Text = "The local folder (left panel) does not exist.";
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileList, new { path = _currentPath }, 60);
            var remote = response.As<FileListDto>()?.Entries
                             .ToDictionary(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                         ?? new Dictionary<string, FileEntryDto>(StringComparer.OrdinalIgnoreCase);
            var local = new DirectoryInfo(localPath);
            var rows = new List<string[]>();
            foreach (var file in local.EnumerateFiles())
            {
                if (!remote.TryGetValue(file.Name, out var entry))
                {
                    rows.Add(new[] { file.Name, FormatSize(file.Length), "-", "only local" });
                }
                else if (!entry.IsDirectory && entry.Size != file.Length)
                {
                    rows.Add(new[] { file.Name, FormatSize(file.Length), FormatSize(entry.Size), "size differs" });
                }
                else
                {
                    rows.Add(new[] { file.Name, FormatSize(file.Length), entry.IsDirectory ? "<DIR>" : FormatSize(entry.Size), "same" });
                }
            }

            foreach (var entry in remote.Values)
            {
                var localItem = Path.Combine(localPath, entry.Name);
                if (!Directory.Exists(localItem) && !File.Exists(localItem))
                {
                    rows.Add(new[] { entry.Name, "-", entry.IsDirectory ? "<DIR>" : FormatSize(entry.Size), "only remote" });
                }
            }

            using var dialog = new TextListForm(
                $"Compare - {localPath} ↔ {_currentPath}",
                new[] { "Name", "Local", "Remote", "Status" },
                rows.ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task DiffSelectedAsync()
    {
        var entries = SelectedEntries().Where(entry => !entry.IsDirectory).ToArray();
        if (entries.Length != 2)
        {
            _filesStatus.Text = "Select exactly two files to compare.";
            return;
        }

        var temps = new List<string>();
        try
        {
            var texts = new List<(string Name, string[] Lines)>();
            foreach (var entry in entries)
            {
                var temp = Path.Combine(Path.GetTempPath(), "argus-diff-" + Guid.NewGuid().ToString("N"));
                temps.Add(temp);
                await DownloadStreamAsync(Path.Combine(_currentPath, entry.Name), temp, Commands.FileDownload);
                texts.Add((entry.Name, File.ReadLines(temp).Take(2000).ToArray()));
            }

            using var dialog = new DiffForm(
                $"Diff - {entries[0].Name} / {entries[1].Name}",
                texts[0].Name,
                texts[1].Name,
                texts[0].Lines,
                texts[1].Lines);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
        finally
        {
            foreach (var temp in temps)
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // Temp cleanup is best effort.
                }
            }
        }
    }

    private async Task CreateManifestAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileManifest, new { path = _currentPath }, 600);
            var result = response.As<ManifestResultDto>();
            _filesStatus.Text = $"manifest.sha256 written ({result?.Files} files).";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task VerifyManifestAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileVerifyManifest, new { path = _currentPath }, 600);
            var result = response.As<ManifestVerifyDto>() ?? throw new InvalidDataException("Invalid verify response");
            using var dialog = new TextListForm(
                $"Manifest verify - {result.Ok} OK, {result.Missing.Length} missing, {result.Mismatched.Length} modified",
                new[] { "State", "File" },
                result.Missing.Select(file => new[] { "missing", file })
                    .Concat(result.Mismatched.Select(file => new[] { "modified", file }))
                    .ToArray());
            dialog.ShowDialog(FindForm());
            _filesStatus.Text = $"Manifest verified: {result.Ok} OK, {result.Missing.Length} missing, {result.Mismatched.Length} modified.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ConcatSelectedAsync()
    {
        var files = SelectedEntries()
            .Where(entry => !entry.IsDirectory)
            .Select(entry => Path.Combine(_currentPath, entry.Name))
            .ToArray();
        if (files.Length < 2)
        {
            _filesStatus.Text = "Select at least two files.";
            return;
        }

        var outputName = PromptForm.Show(FindForm(), "Concatenate", "Output file name:", "combined.bin");
        if (string.IsNullOrWhiteSpace(outputName))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.FileConcat, new { paths = files, output = Path.Combine(_currentPath, outputName.Trim()) }, 300);
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SplitSelectedAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory)
        {
            _filesStatus.Text = "Select one file.";
            return;
        }

        var value = PromptForm.Show(FindForm(), "Split file", "Part size (MB):", "10");
        if (!int.TryParse(value, out var megabytes) || megabytes <= 0)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(
                Commands.FileSplit,
                new { path = Path.Combine(_currentPath, entries[0].Name), partSizeMb = megabytes },
                600);
            var parts = response.As<string[]>();
            _filesStatus.Text = $"{parts?.Length ?? 0} part(s) created.";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task BatchReplaceAsync()
    {
        var files = SelectedEntries()
            .Where(entry => !entry.IsDirectory)
            .Select(entry => Path.Combine(_currentPath, entry.Name))
            .ToArray();
        if (files.Length == 0)
        {
            _filesStatus.Text = "Select text files.";
            return;
        }

        var search = PromptForm.Show(FindForm(), "Batch replace", "Search:");
        if (string.IsNullOrEmpty(search))
        {
            return;
        }

        var replacement = PromptForm.Show(FindForm(), "Batch replace", "Replacement:");
        if (replacement is null)
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Replace '{search}' in {files.Length} file(s)?",
                "Batch replace",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileReplace, new { paths = files, search, replacement }, 300);
            var result = response.As<ReplaceResultDto>();
            _filesStatus.Text = $"{result?.Occurrences} occurrence(s) replaced in {result?.FilesChanged} file(s).";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ChangeAttributesAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1)
        {
            _filesStatus.Text = "Select one file or folder.";
            return;
        }

        var path = Path.Combine(_currentPath, entries[0].Name);
        using var dialog = new AttributesForm(entries[0].Attributes);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.FileAttributes, new { path, attributes = dialog.Attributes }, 30);
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task TouchSelectedAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1)
        {
            _filesStatus.Text = "Select one file or folder.";
            return;
        }

        var path = Path.Combine(_currentPath, entries[0].Name);
        var value = PromptForm.Show(FindForm(), "Touch", "Date (yyyy-MM-dd HH:mm:ss, empty = now):", "");
        DateTimeOffset? modified = null;
        if (!string.IsNullOrWhiteSpace(value))
        {
            if (!DateTimeOffset.TryParse(value, out var parsed))
            {
                MessageBox.Show(FindForm(), "Invalid date.", "Touch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            modified = parsed;
        }

        try
        {
            await RequestAsync(Commands.FileTouch, new { path, modified }, 30);
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task BatchRenameAsync()
    {
        var entries = SelectedEntries().Where(entry => !entry.IsDirectory).ToArray();
        if (entries.Length == 0)
        {
            _filesStatus.Text = "Select files to rename.";
            return;
        }

        var pattern = PromptForm.Show(FindForm(), "Batch rename", "Search (regex):");
        if (string.IsNullOrEmpty(pattern))
        {
            return;
        }

        var replacement = PromptForm.Show(FindForm(), "Batch rename", "Replace with:");
        if (replacement is null)
        {
            return;
        }

        System.Text.RegularExpressions.Regex regex;
        try
        {
            regex = new System.Text.RegularExpressions.Regex(pattern);
        }
        catch (Exception exception)
        {
            ShowError(exception);
            return;
        }

        var renamed = 0;
        foreach (var entry in entries)
        {
            var newName = regex.Replace(entry.Name, replacement);
            if (newName == entry.Name || newName.Length == 0)
            {
                continue;
            }

            try
            {
                await RequestAsync(
                    Commands.FileRename,
                    new { path = Path.Combine(_currentPath, entry.Name), newPath = Path.Combine(_currentPath, newName) },
                    60);
                renamed++;
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        await LoadFilesAsync(_currentPath);
        _filesStatus.Text = $"{renamed} file(s) renamed.";
    }

    private async Task OpenHexViewAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file to inspect.";
            return;
        }

        var remote = Path.Combine(_currentPath, entries[0].Name);
        var temp = Path.Combine(Path.GetTempPath(), "argus-hex-" + Guid.NewGuid().ToString("N"));
        try
        {
            await DownloadStreamAsync(remote, temp, Commands.FileDownload);
            const int maxBytes = 4 * 1024 * 1024;
            using var stream = File.OpenRead(temp);
            var length = (int)Math.Min(maxBytes, stream.Length);
            var bytes = new byte[length];
            stream.ReadExactly(bytes, 0, length);
            using var dialog = new HexViewForm(entries[0].Name, bytes);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }
    }

    private async Task InstallMsiAsync()    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || !entries[0].Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            _filesStatus.Text = "Select one .msi file.";
            return;
        }

        var path = Path.Combine(_currentPath, entries[0].Name);
        if (MessageBox.Show(
                FindForm(),
                $"Install {entries[0].Name} silently on the target (msiexec /qn)?",
                "Install MSI",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminMsiInstall, new { path }, 30);
            _filesStatus.Text = $"MSI installation started: {entries[0].Name}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void FindFileLocks(object? sender, EventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file to check its locks.";
            return;
        }

        var path = Path.Combine(_currentPath, entries[0].Name);
        try
        {
            var response = await RequestAsync(Commands.FileLocks, new { path }, 60);
            var locks = response.As<FileLockListDto>();
            var processes = locks?.Processes ?? Array.Empty<string>();
            MessageBox.Show(
                FindForm(),
                processes.Length == 0
                    ? $"No process holds this file open:\n{path}"
                    : $"Processes holding this file:\n\n{string.Join("\n", processes)}",
                "File locks",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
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
