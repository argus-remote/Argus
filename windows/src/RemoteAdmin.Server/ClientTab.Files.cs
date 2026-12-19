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

    /// <summary>Undoable operations, newest first: a label and the inverse action.</summary>
    private readonly Stack<(string Label, Func<Task> Action)> _undoStack = new();
    private ToolStripMenuItem? _undoMenuItem;

    /// <summary>One browsing session of the Files tab (restored when its tab is selected).</summary>
    private sealed class FileSession
    {
        public string Path { get; set; } = "";
        public string Filter { get; set; } = "";
        public List<string> History { get; set; } = new();
        public List<string> Forward { get; set; } = new();
    }

    private readonly List<FileSession> _fileSessions = new();
    private TabControl? _fileTabs;
    private int _activeFileSession;
    private bool _switchingFileSession;

    /// <summary>In-process drag format carrying remote entries from the target to the local pane.</summary>
    private const string RemoteFileDragFormat = "Argus.RemoteFiles";

    private sealed record RemoteDragEntry(string Path, bool IsDirectory, string Name);

    /// <summary>One transfer row: queue metadata (priority, pause) plus the live stream state.</summary>
    private sealed class Transfer
    {
        public volatile bool Cancelled;
        public volatile bool PauseRequested;
        public int Priority = 1;
        public bool Paused;
        public bool Running;
        public int Channel;
        public long Written;
        public long StartedAt = Environment.TickCount64;
        public Func<Task>? ResumeAction;
        public Func<Transfer, Task>? Work;
        public ListViewItem? Item;
        public TaskCompletionSource Completion { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>At most this many transfers stream at once; the rest wait in the queue.</summary>
    private const int MaxParallelTransfers = 2;

    private readonly List<Transfer> _transferQueue = new();
    private int _runningTransfers;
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
        _fileFilter.TextChanged += (_, _) =>
        {
            if (!_switchingFileSession)
            {
                RefreshFileList();
            }
        };

        var zipContents = new Button { Text = "Zip…", Width = 55 };
        zipContents.Click += (_, _) => _ = ShowZipContentsAsync();

        toolbar.Controls.AddRange(new Control[]
        {
            _filePath, go, back, forward, up, refresh, _driveCombo, _fileFilter,
            download, play, upload, uploadFolder, syncFolder, findInFiles, _favoriteFolders, addFavorite, history, _webDavPort, _webDavButton, _uploadLimit, _openAfterDownload, _compressTransfers, newFolder, rename, edit, newFile, find, delete, zipContents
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
            else if (entry.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && _currentPath.Length > 0)
            {
                // Mount the archive as a read-only folder: the agent browses zip entries.
                _ = LoadFilesAsync(Path.Combine(_currentPath, entry.Name));
            }
            else
            {
                OpenEditor(Path.Combine(_currentPath, entry.Name), false);
            }
        };
        _fileList.AllowDrop = true;
        _fileList.ItemDrag += (_, eventArgs) =>
        {
            // Reverse drag and drop: carry the selected remote entries to the local pane.
            if (eventArgs.Item is not ListViewItem { Tag: FileEntryDto } || _currentPath.Length == 0)
            {
                return;
            }

            var entries = SelectedEntries()
                .Select(entry => new RemoteDragEntry(Path.Combine(_currentPath, entry.Name), entry.IsDirectory, entry.Name))
                .ToArray();
            if (entries.Length == 0)
            {
                return;
            }

            var data = new DataObject();
            data.SetData(RemoteFileDragFormat, entries);
            _fileList.DoDragDrop(data, DragDropEffects.Copy);
        };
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
        fileMenu.Items.Add("Copy with ACL/timestamps", null, (_, _) => CopySelectedWithMetadata(null, EventArgs.Empty));
        fileMenu.Items.Add("Properties", null, (_, _) => ShowSelectedProperties(null, EventArgs.Empty));
        fileMenu.Items.Add("Metadata…", null, (_, _) => _ = ShowMetadataAsync());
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
                ClipboardHelper.SetText(Path.Combine(_currentPath, entries[0].Name));
            }
        });
        fileMenu.Items.Add("Copy selected paths", null, (_, _) =>
        {
            var entries = SelectedEntries();
            if (entries.Length > 0)
            {
                ClipboardHelper.SetText(string.Join(Environment.NewLine, entries.Select(entry => Path.Combine(_currentPath, entry.Name))));
            }
        });
        fileMenu.Items.Add("Copy current folder path", null, (_, _) =>
        {
            if (_currentPath.Length > 0)
            {
                ClipboardHelper.SetText(_currentPath);
            }
        });
        fileMenu.Items.Add("Copy path with size", null, (_, _) =>
        {
            var entries = SelectedEntries();
            if (entries.Length > 0)
            {
                ClipboardHelper.SetText($"{FormatSize(entries[0].Size)}  {Path.Combine(_currentPath, entries[0].Name)}");
            }
        });
        fileMenu.Items.Add("Batch rename (regex)…", null, (_, _) => _ = BatchRenameAsync());
        fileMenu.Items.Add("Attributes…", null, (_, _) => _ = ChangeAttributesAsync());
        fileMenu.Items.Add("Touch date…", null, (_, _) => _ = TouchSelectedAsync());
        fileMenu.Items.Add("Bookmark selected file", null, (_, _) => BookmarkSelectedFile());
        fileMenu.Items.Add(new ToolStripSeparator());
        var toolsMenu = new ToolStripMenuItem("Tools");
        _undoMenuItem = new ToolStripMenuItem("Undo last operation") { Enabled = false };
        _undoMenuItem.Click += (_, _) => _ = UndoLastOperationAsync();
        toolsMenu.DropDownItems.Add(_undoMenuItem);
        toolsMenu.DropDownItems.Add(new ToolStripSeparator());
        toolsMenu.DropDownItems.Add("Concatenate selected files…", null, (_, _) => _ = ConcatSelectedAsync());
        toolsMenu.DropDownItems.Add("Split file…", null, (_, _) => _ = SplitSelectedAsync());
        toolsMenu.DropDownItems.Add("Batch replace in selected files…", null, (_, _) => _ = BatchReplaceAsync());
        toolsMenu.DropDownItems.Add("Create manifest…", null, (_, _) => _ = CreateManifestAsync());
        toolsMenu.DropDownItems.Add("Verify manifest…", null, (_, _) => _ = VerifyManifestAsync());
        toolsMenu.DropDownItems.Add("Find duplicate files…", null, (_, _) => _ = FindDuplicatesAsync());
        toolsMenu.DropDownItems.Add("Convert selected images…", null, (_, _) => _ = ConvertSelectedImagesAsync());
        toolsMenu.DropDownItems.Add(new ToolStripSeparator());
        toolsMenu.DropDownItems.Add("Cross-mount with another agent…", null, (_, _) => ShowPeerMount());
        fileMenu.Items.Add(toolsMenu);
        fileMenu.Items.Add("Disk usage of this folder…", null, (_, _) => _ = ShowDiskUsageAsync());
        fileMenu.Items.Add("Delete (recycle bin)", null, (_, _) => DeleteSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Delete permanently", null, (_, _) => DeletePermanentlySelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Extract here", null, (_, _) => ExtractSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Snapshot folder (zip)…", null, (_, _) => _ = SnapshotFolderAsync());
        fileMenu.Items.Add("Restore snapshot (zip)…", null, (_, _) => _ = RestoreSnapshotAsync());
        fileMenu.Items.Add("Who locks this file?", null, (_, _) => FindFileLocks(null, EventArgs.Empty));
        fileMenu.Items.Add("Preview image", null, (_, _) => PreviewSelected(null, EventArgs.Empty));
        fileMenu.Items.Add("Preview video frames…", null, (_, _) => _ = PreviewVideoFramesAsync());
        fileMenu.Items.Add("Preview PDF (system viewer)", null, (_, _) => _ = PreviewPdfAsync());
        fileMenu.Items.Add("Permissions…", null, (_, _) => _ = ShowAclAsync());
        fileMenu.Items.Add("Install MSI silently", null, (_, _) => _ = InstallMsiAsync());
        fileMenu.Items.Add("Open locally", null, (_, _) => _ = OpenLocallyAsync());
        fileMenu.Items.Add("▶ Stream locally (browser)", null, (_, _) => StreamLocally());
        fileMenu.Items.Add("Hex view…", null, (_, _) => _ = OpenHexViewAsync());
        fileMenu.Items.Add("Diff two files…", null, (_, _) => _ = DiffSelectedAsync());
        fileMenu.Items.Add("Find by signature…", null, (_, _) => _ = SignatureSearchAsync());
        fileMenu.Items.Add("Compare binary…", null, (_, _) => _ = CompareBinaryAsync());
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
        transferMenu.Items.Add("Pause", null, (_, _) => PauseSelectedTransfer());
        transferMenu.Items.Add("Resume", null, (_, _) => ResumeSelectedTransfer());
        transferMenu.Items.Add("Priority: high", null, (_, _) => SetSelectedTransferPriority(2));
        transferMenu.Items.Add("Priority: normal", null, (_, _) => SetSelectedTransferPriority(1));
        transferMenu.Items.Add("Priority: low", null, (_, _) => SetSelectedTransferPriority(0));
        transferMenu.Items.Add(new ToolStripSeparator());
        transferMenu.Items.Add("Summary…", null, (_, _) => ShowTransferSummary());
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
        _localList.AllowDrop = true;
        _localList.DragEnter += (_, eventArgs) =>
        {
            if (eventArgs.Data?.GetDataPresent(RemoteFileDragFormat) == true)
            {
                eventArgs.Effect = DragDropEffects.Copy;
            }
        };
        _localList.DragDrop += (_, eventArgs) =>
        {
            if (eventArgs.Data?.GetData(RemoteFileDragFormat) is RemoteDragEntry[] entries
                && entries.Length > 0
                && Directory.Exists(_localPath.Text.Trim()))
            {
                _ = DownloadDroppedAsync(entries, _localPath.Text.Trim());
            }
        };
        _localList.ItemDrag += (_, eventArgs) =>
        {
            // The other direction: local files dragged onto the target's list are uploaded.
            if (_localList.SelectedItems.Count == 0)
            {
                return;
            }

            var paths = _localList.SelectedItems.Cast<ListViewItem>()
                .Select(item => item.Tag)
                .OfType<string>()
                .Where(File.Exists)
                .ToArray();
            if (paths.Length == 0)
            {
                return;
            }

            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, paths);
            _localList.DoDragDrop(data, DragDropEffects.Copy);
        };

        var localMenu = new ContextMenuStrip();
        localMenu.Items.Add("Upload to S3…", null, (_, _) => _ = UploadLocalToS3Async());
        _localList.ContextMenuStrip = localMenu;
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

        _fileTabs = new TabControl { Dock = DockStyle.Top, Height = 28 };
        _fileTabs.SelectedIndexChanged += (_, _) => SwitchFileSession();
        var fileTabMenu = new ContextMenuStrip();
        fileTabMenu.Items.Add("New tab", null, (_, _) => NewFileSession());
        fileTabMenu.Items.Add("Close tab", null, (_, _) => CloseFileSession());
        _fileTabs.ContextMenuStrip = fileTabMenu;
        LoadFileSessions();
        if (_fileSessions.Count == 0)
        {
            _fileSessions.Add(new FileSession());
        }

        foreach (var session in _fileSessions)
        {
            _fileTabs.TabPages.Add(new TabPage(session.Path.Length == 0 ? "Files" : ShortSessionTitle(session.Path)));
        }

        page.Controls.Add(_fileTabs);
        LoadLocalFiles();
        page.Enter += (_, _) =>
        {
            if (!_connection.IsClosed)
            {
                if (_currentPath.Length == 0
                    && _fileSessions.Count > _activeFileSession
                    && _fileSessions[_activeFileSession].Path.Length > 0)
                {
                    LoadSession(_fileSessions[_activeFileSession]);
                }
                else if (_currentPath.Length == 0 || _driveCombo.Items.Count == 0)
                {
                    _ = LoadDrivesAsync();
                }
            }
        };

        return page;
    }

    // ---------------------------------------------------------------- explorer sessions

    /// <summary>Per-machine file: two client tabs must not overwrite each other's sessions.</summary>
    private string FileSessionsPath => Path.Combine(
        AppContext.BaseDirectory,
        "file-sessions-"
        + string.Concat((_connection.Hello?.Name ?? "agent").Select(character => char.IsLetterOrDigit(character) ? character : '-'))
        + ".json");

    private static string ShortSessionTitle(string path) => path.Length > 28 ? "…" + path[^27..] : path;

    private void LoadFileSessions()
    {
        try
        {
            if (!File.Exists(FileSessionsPath))
            {
                return;
            }

            var sessions = System.Text.Json.JsonSerializer.Deserialize<List<FileSession>>(File.ReadAllText(FileSessionsPath));
            if (sessions is not null)
            {
                _fileSessions.AddRange(sessions.Where(session => session is not null));
            }
        }
        catch
        {
            // A malformed file starts fresh.
        }
    }

    private void SaveFileSessions()
    {
        try
        {
            SaveCurrentSession();
            File.WriteAllText(FileSessionsPath, System.Text.Json.JsonSerializer.Serialize(_fileSessions));
        }
        catch
        {
            // Persisting the tabs is best effort.
        }
    }

    private void SaveCurrentSession()
    {
        if (_activeFileSession < 0 || _activeFileSession >= _fileSessions.Count)
        {
            return;
        }

        var session = _fileSessions[_activeFileSession];
        session.Path = _currentPath;
        session.Filter = _fileFilter.Text;
        session.History = new List<string>(_fileHistory);
        session.Forward = new List<string>(_forwardHistory);
    }

    private void SwitchFileSession()
    {
        if (_switchingFileSession || _fileTabs is null)
        {
            return;
        }

        var selected = Math.Max(0, _fileTabs.SelectedIndex);
        if (selected == _activeFileSession || selected >= _fileSessions.Count)
        {
            return;
        }

        SaveCurrentSession();
        _activeFileSession = selected;
        LoadSession(_fileSessions[selected]);
    }

    /// <summary>Restores one session's path, filter and history, then reloads its listing.</summary>
    private void LoadSession(FileSession session)
    {
        _switchingFileSession = true;
        try
        {
            _currentPath = session.Path;
            _filePath.Text = session.Path;
            _fileFilter.Text = session.Filter;
            _fileHistory.Clear();
            _fileHistory.AddRange(session.History);
            _forwardHistory.Clear();
            _forwardHistory.AddRange(session.Forward);
            _currentEntries = Array.Empty<FileEntryDto>();
            RefreshFileList();
        }
        finally
        {
            _switchingFileSession = false;
        }

        if (session.Path.Length > 0 && !_connection.IsClosed)
        {
            _ = LoadFilesAsync(session.Path, recordHistory: false);
        }
    }

    private void NewFileSession()
    {
        if (_fileTabs is null)
        {
            return;
        }

        SaveCurrentSession();
        _fileSessions.Add(new FileSession());
        _fileTabs.TabPages.Add(new TabPage($"Files {_fileSessions.Count}"));
        _switchingFileSession = true;
        try
        {
            _fileTabs.SelectedIndex = _fileTabs.TabPages.Count - 1;
            _activeFileSession = _fileTabs.SelectedIndex;
        }
        finally
        {
            _switchingFileSession = false;
        }

        LoadSession(_fileSessions[_activeFileSession]);
        SaveFileSessions();
    }

    private void CloseFileSession()
    {
        if (_fileTabs is null || _fileTabs.TabPages.Count <= 1)
        {
            _filesStatus.Text = "Keep at least one explorer tab.";
            return;
        }

        var index = _fileTabs.SelectedIndex;
        _switchingFileSession = true;
        try
        {
            _fileSessions.RemoveAt(index);
            _fileTabs.TabPages.RemoveAt(index);
            _activeFileSession = Math.Min(index, _fileSessions.Count - 1);
        }
        finally
        {
            _switchingFileSession = false;
        }

        _fileTabs.SelectedIndex = _activeFileSession;
        LoadSession(_fileSessions[_activeFileSession]);
        SaveFileSessions();
    }

    /// <summary>Keeps the tab title in sync with the current folder.</summary>
    private void UpdateFileSessionTitle()
    {
        if (_fileTabs is null || _activeFileSession < 0 || _activeFileSession >= _fileTabs.TabPages.Count)
        {
            return;
        }

        _fileTabs.TabPages[_activeFileSession].Text =
            _currentPath.Length == 0 ? "Files" : ShortSessionTitle(_currentPath);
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

    /// <summary>Browses a remote path from another tab (used by the shell output menu).</summary>
    internal void ShowRemotePath(string path)
    {
        if (_filesPage is null || _connection.IsClosed)
        {
            return;
        }

        _tabs.SelectedTab = _filesPage;
        _filePath.Text = path;
        _ = LoadFilesAsync(path);
    }

    private async Task LoadFilesAsync(string path, bool recordHistory = true)    {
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
            UpdateFileSessionTitle();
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

            SaveFileSessions();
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
            var schedule = PromptForm.Show(FindForm(), "Schedule transfer", "Start at (HH:mm, empty = now):", "");
            var delay = TimeSpan.Zero;
            if (TimeSpan.TryParse(schedule, out var startAt))
            {
                var target = DateTime.Today + startAt;
                if (target < DateTime.Now)
                {
                    target = target.AddDays(1);
                }

                delay = target - DateTime.Now;
                transfer.SubItems[3].Text = $"scheduled at {target:HH:mm}";
            }

            var state = new Transfer();
            transfer.Tag = state;
            _ = RunScheduledAsync(
                transfer,
                delay,
                state,
                () => DownloadStreamAsync(Path.Combine(_currentPath, entries[0].Name), dialog.FileName, Commands.FileDownload, transfer, _compressTransfers.Checked));
            return;
        }

        using var folderDialog = new FolderBrowserDialog { SelectedPath = _currentPath };
        if (folderDialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        // Optional start time, so a big batch can run at night.
        var batchSchedule = PromptForm.Show(FindForm(), "Schedule transfers", "Start at (HH:mm, empty = now):", "");
        var batchDelay = ParseScheduleDelay(batchSchedule);
        if (batchDelay > TimeSpan.Zero)
        {
            var scheduled = AddTransferItem($"{entries.Length} files", "file");
            var state = new Transfer();
            scheduled.Tag = state;
            scheduled.SubItems[3].Text = $"scheduled in {batchDelay.TotalMinutes:0} min";
            _ = RunScheduledAsync(scheduled, batchDelay, state, async () =>
            {
                foreach (var entry in entries)
                {
                    await DownloadStreamAsync(
                        Path.Combine(_currentPath, entry.Name),
                        Path.Combine(folderDialog.SelectedPath, entry.Name),
                        Commands.FileDownload);
                }
            });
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

    /// <summary>Parses "HH:mm" into the delay until the next occurrence (zero when empty or invalid).</summary>
    private static TimeSpan ParseScheduleDelay(string? schedule)
    {
        if (!TimeSpan.TryParse(schedule, out var startAt))
        {
            return TimeSpan.Zero;
        }

        var target = DateTime.Today + startAt;
        if (target < DateTime.Now)
        {
            target = target.AddDays(1);
        }

        return target - DateTime.Now;
    }

    /// <summary>Reverse drag and drop: downloads entries dragged from the target into a local folder.</summary>
    private async Task DownloadDroppedAsync(RemoteDragEntry[] entries, string localFolder)
    {
        foreach (var entry in entries)
        {
            try
            {
                if (entry.IsDirectory)
                {
                    await DownloadStreamAsync(entry.Path, Path.Combine(localFolder, entry.Name + ".zip"), Commands.FileDownloadZip);
                }
                else
                {
                    await DownloadStreamAsync(
                        entry.Path,
                        Path.Combine(localFolder, entry.Name),
                        Commands.FileDownload,
                        null,
                        _compressTransfers.Checked);
                }
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        LoadLocalFiles();
    }

    /// <summary>Queues a download; it starts when a slot is free (see <see cref="PumpTransfers"/>).</summary>
    private Task DownloadStreamAsync(string remotePath, string localPath, string command, ListViewItem? transfer = null, bool compress = false, long offset = 0)
    {
        var item = transfer ?? AddTransferItem(Path.GetFileName(localPath), command == Commands.FileDownloadZip ? "zip" : "file");
        return QueueTransfer(item, state => DownloadStreamCoreAsync(remotePath, localPath, command, state, compress, offset));
    }

    private async Task DownloadStreamCoreAsync(string remotePath, string localPath, string command, Transfer transferState, bool compress, long offset)
    {
        var channel = _connection.AllocateChannel();
        transferState.Channel = channel;
        FileStream stream;
        try
        {
            stream = offset > 0
                ? new FileStream(localPath, FileMode.Append, FileAccess.Write, FileShare.Read)
                : File.Create(localPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
            return;
        }

        long written = offset;
        long lastReport = offset;
        var fileName = Path.GetFileName(localPath);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _connection.RegisterChannel(
            channel,
            data =>
            {
                try
                {
                    if (transferState.Cancelled || transferState.PauseRequested)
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
                        if (transferState.Item is { } row)
                        {
                            row.SubItems[3].Text = $"downloading {FormatSize(total)}";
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
                transferState.Written = Interlocked.Read(ref written);
                if (transferState.Cancelled)
                {
                    TryDeleteFile(localPath);
                    if (transferState.Item is { } row)
                    {
                        row.SubItems[3].Text = "cancelled";
                    }

                    SetFilesStatus($"Download cancelled: {fileName}");
                }
                else if (transferState.PauseRequested)
                {
                    // Keep the partial file: resuming restarts from the bytes already written.
                    transferState.PauseRequested = false;
                    transferState.Paused = true;
                    transferState.ResumeAction = () => ResumeDownloadAsync(remotePath, localPath, command, transferState, compress);
                    if (transferState.Item is { } row)
                    {
                        row.SubItems[3].Text = $"paused at {FormatSize(transferState.Written)}";
                    }

                    SetFilesStatus($"Download paused at {FormatSize(transferState.Written)}: {fileName}");
                }
                else
                {
                    var transferred = Interlocked.Read(ref written);
                    var seconds = Math.Max(0.001, (Environment.TickCount64 - transferState.StartedAt) / 1000.0);
                    var rate = FormatSize((long)(transferred / seconds));
                    SetFilesStatus($"Downloaded {fileName} ({FormatSize(transferred)} in {seconds:0.0} s, {rate}/s)");
                    RecordOperation($"Download {fileName} -> {localPath} ({FormatSize(transferred)})");
                    if (transferState.Item is { } row)
                    {
                        row.SubItems[2].Text = FormatSize(transferred);
                        row.SubItems[3].Text = $"done ({rate}/s)";
                    }

                    TransferCompleted?.Invoke($"{Path.GetFileName(remotePath)} saved - {FormatSize(transferred)} in {seconds:0.0} s ({rate}/s)");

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
                }

                finished.TrySetResult();
            });

        try
        {
            _filesStatus.Text = offset > 0 ? $"Resuming {fileName} at {FormatSize(offset)}…" : $"Downloading {fileName}…";
            await RequestAsync(command, new { path = remotePath, channel, compress, offset }, 600);
            if (transferState.Item is { } startedRow)
            {
                startedRow.SubItems[1].Text = command == Commands.FileDownloadZip ? "zip" : "file";
            }

            await finished.Task;
        }
        catch (Exception exception)
        {
            _connection.UnregisterChannel(channel);
            stream.Dispose();
            if (transferState.Item is { } row)
            {
                row.SubItems[3].Text = "error";
            }

            TryDeleteFile(localPath);
            ShowError(exception);
        }
    }

    private Task ResumeDownloadAsync(string remotePath, string localPath, string command, Transfer transferState, bool compress)
    {
        transferState.Paused = false;
        transferState.Cancelled = false;
        transferState.ResumeAction = null;
        return DownloadStreamAsync(remotePath, localPath, command, transferState.Item, compress, transferState.Written);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Nothing to clean up.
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

    /// <summary>Queues an upload; it starts when a slot is free (see <see cref="PumpTransfers"/>).</summary>
    private Task UploadSingleFileAsync(string local, string remotePath)
    {
        var item = AddTransferItem(Path.GetFileName(local), "upload");
        return QueueTransfer(item, state => UploadSingleFileCoreAsync(local, remotePath, state));
    }

    private async Task UploadSingleFileCoreAsync(string local, string remotePath, Transfer transferState)
    {
        var name = Path.GetFileName(local);
        var size = new FileInfo(local).Length;
        var offset = await GetRemoteSizeAsync(remotePath);
        if (offset > size)
        {
            offset = 0;
        }

        var remoteExisted = offset > 0;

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
                    if (transferState.Item is { } skippedRow)
                    {
                        skippedRow.SubItems[3].Text = "skipped (identical)";
                    }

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
        transferState.Channel = channel;
        var compress = _compressTransfers.Checked;
        await RequestAsync(Commands.FileUpload, new { path = remotePath, channel, size, offset, compress }, 60);

        if (transferState.Item is { } transfer)
        {
            transfer.SubItems[2].Text = FormatSize(size);
            transfer.SubItems[3].Text = offset > 0 ? $"resuming at {FormatSize(offset)}" : "uploading";
        }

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
            if (transferState.Cancelled || transferState.PauseRequested)
            {
                break;
            }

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
        transferState.Written = sent;
        if (transferState.Cancelled)
        {
            if (transferState.Item is { } cancelledRow)
            {
                cancelledRow.SubItems[3].Text = "cancelled";
            }

            _filesStatus.Text = $"Upload cancelled: {name} ({FormatSize(sent)} sent)";
            return;
        }

        if (transferState.PauseRequested)
        {
            // The remote file keeps what was sent: resuming continues from its size.
            transferState.PauseRequested = false;
            transferState.Paused = true;
            transferState.ResumeAction = () => ResumeUploadAsync(local, remotePath, transferState);
            if (transferState.Item is { } pausedRow)
            {
                pausedRow.SubItems[3].Text = $"paused at {FormatSize(sent)}";
            }

            _filesStatus.Text = $"Upload paused at {FormatSize(sent)}: {name}";
            return;
        }

        _filesStatus.Text = $"Uploaded {name} ({FormatSize(size)})";
        if (transferState.Item is { } doneRow)
        {
            doneRow.SubItems[3].Text = "done";
        }

        RecordOperation($"Upload {name} -> {remotePath} ({FormatSize(size)})");
        if (!remoteExisted)
        {
            PushUndo($"upload {name}", async () =>
                await RequestAsync(Commands.FileDelete, new { path = remotePath, permanent = true }));
        }
    }

    private Task ResumeUploadAsync(string local, string remotePath, Transfer transferState)
    {
        transferState.Paused = false;
        transferState.Cancelled = false;
        transferState.ResumeAction = null;
        if (transferState.Item is { } row && row.ListView is { } list)
        {
            list.Items.Remove(row);
        }

        return UploadSingleFileAsync(local, remotePath);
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

        var exclusions = PromptForm.Show(
            FindForm(),
            "Sync exclusions",
            "Excluded names or *.ext patterns, separated by ';' (empty = none):",
            "bin;obj;.vs;*.tmp");
        var patterns = (exclusions ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();

        var localRoot = dialog.SelectedPath;
        var remoteRoot = _currentPath;
        if (MessageBox.Show(
                FindForm(),
                $"Upload {localRoot} into {remoteRoot}?\n\nExisting files are updated, nothing is ever deleted."
                + (patterns.Length > 0 ? $"\nExcluded: {string.Join(", ", patterns)}" : ""),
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
                if (directory != localRoot && IsExcluded(directory, patterns))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(localRoot, directory);
                var remoteDirectory = relative == "." ? remoteRoot : Path.Combine(remoteRoot, relative);
                await RequestAsync(Commands.FileMkdir, new { path = remoteDirectory });
            }

            foreach (var local in Directory.EnumerateFiles(localRoot, "*", SearchOption.AllDirectories))
            {
                if (IsExcluded(local, patterns))
                {
                    continue;
                }

                await UploadSingleFileAsync(local, Path.Combine(remoteRoot, Path.GetRelativePath(localRoot, local)));
            }

            _filesStatus.Text = $"Synced {localRoot} into {remoteRoot}"
                               + (patterns.Length > 0 ? $" (excluded: {string.Join(", ", patterns)})" : "")
                               + ".";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>True when a path segment matches an exclusion name, or the file name a *.ext pattern.</summary>
    private static bool IsExcluded(string path, string[] patterns)
    {
        if (patterns.Length == 0)
        {
            return false;
        }

        var name = Path.GetFileName(path);
        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var pattern in patterns)
        {
            if (pattern.StartsWith('*'))
            {
                var suffix = pattern[1..];
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                    || segments.Any(segment => segment.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            else if (segments.Any(segment => segment.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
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
            var folder = Path.Combine(_currentPath, name.Trim());
            await RequestAsync(Commands.FileMkdir, new { path = folder });
            PushUndo($"create folder {name.Trim()}", async () =>
                await RequestAsync(Commands.FileDelete, new { path = folder, permanent = true }));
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
            var source = Path.Combine(_currentPath, entry.Name);
            var renamed = Path.Combine(_currentPath, newName.Trim());
            await RequestAsync(Commands.FileRename, new
            {
                path = source,
                newPath = renamed
            });
            PushUndo($"rename {entry.Name} → {newName.Trim()}", async () =>
                await RequestAsync(Commands.FileRename, new { path = renamed, newPath = source }));
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void CopySelected(object? sender, EventArgs e) => await CopySelectedAsync(false);

    private async void CopySelectedWithMetadata(object? sender, EventArgs e) => await CopySelectedAsync(true);

    private async Task CopySelectedAsync(bool preserveMetadata)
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
                var copyTarget = Path.Combine(destination.Trim(), entry.Name);
                await RequestAsync(Commands.FileCopy, new
                {
                    path = Path.Combine(_currentPath, entry.Name),
                    newPath = copyTarget,
                    overwrite = false,
                    preserveMetadata
                });
                PushUndo($"copy {entry.Name}", async () =>
                    await RequestAsync(Commands.FileDelete, new { path = copyTarget, permanent = true }));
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

    /// <summary>Zips the current folder on the target (kept next to it by default).</summary>
    private async Task SnapshotFolderAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var destination = PromptForm.Show(
            FindForm(),
            "Snapshot folder",
            "Zip file to create:",
            Path.Combine(_currentPath, $"snapshot-{DateTime.Now:yyyyMMdd-HHmmss}.zip"));
        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        var zip = destination.Trim().Replace("'", "''");
        try
        {
            _filesStatus.Text = "Creating snapshot…";
            await RequestAsync(
                Commands.AdminShell,
                new { command = $"Compress-Archive -Path '{_currentPath.Replace("'", "''")}\\*' -DestinationPath '{zip}' -Force" },
                900);
            _filesStatus.Text = $"Snapshot written to {destination.Trim()}";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Extracts a zip snapshot back into the current folder (overwrites).</summary>
    private async Task RestoreSnapshotAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var archive = PromptForm.Show(
            FindForm(),
            "Restore snapshot",
            "Zip file to extract:",
            Path.Combine(_currentPath, "snapshot.zip"));
        if (string.IsNullOrWhiteSpace(archive))
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Extract {archive.Trim()} into {_currentPath}?\n\nExisting files are overwritten.",
                "Restore snapshot",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _filesStatus.Text = "Restoring snapshot…";
            await RequestAsync(
                Commands.AdminShell,
                new { command = $"Expand-Archive -Path '{archive.Trim().Replace("'", "''")}' -DestinationPath '{_currentPath.Replace("'", "''")}' -Force" },
                900);
            _filesStatus.Text = "Snapshot restored.";
            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowMetadataAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file.";
            return;
        }

        try
        {
            var path = Path.Combine(_currentPath, entries[0].Name);
            var response = await RequestAsync(Commands.FileMetadata, new { path });
            var metadata = response.As<FileMetadataDto>() ?? throw new InvalidDataException("Invalid metadata response");
            using var dialog = new TextListForm(
                $"Metadata - {entries[0].Name}",
                new[] { "Field", "Value" },
                metadata.Fields.Select(field => new[] { field.Name, field.Value }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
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

        var values = Prompt(
            "Find files",
            ("Pattern (for example *.log)", "*"),
            ("Min size (KB, 0 = any)", "0"),
            ("Modified in the last N days (0 = any)", "0"),
            ("Attributes (Hidden, ReadOnly… - empty = any)", ""));
        if (values is null || string.IsNullOrWhiteSpace(values[0]))
        {
            return;
        }

        var pattern = values[0];
        _ = long.TryParse(values[1], out var minSizeKb);
        _ = int.TryParse(values[2], out var days);
        var attributes = values.Length > 3 ? values[3] : "";

        try
        {
            _filesStatus.Text = "Searching…";
            var response = await RequestAsync(
                Commands.FileSearch,
                new { path = _currentPath, pattern, maxResults = 1000, minSize = minSizeKb * 1024, modifiedWithinDays = days, attributes },
                120);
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

    /// <summary>Lists the entries of the selected .zip archive without extracting it.</summary>
    private async Task ShowZipContentsAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0
            || !entries[0].Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            _filesStatus.Text = "Select one .zip archive to inspect.";
            return;
        }

        try
        {
            var path = Path.Combine(_currentPath, entries[0].Name);
            var response = await RequestAsync(Commands.FileZipList, new { path }, 120);
            var archive = response.As<ZipEntryListDto>() ?? throw new InvalidDataException("Invalid archive listing");
            using var dialog = new TextListForm(
                $"Contents of {Path.GetFileName(archive.Path)} ({archive.Entries.Length})",
                new[] { "Name", "Size", "Compressed", "Modified" },
                archive.Entries.Select(entry => new[]
                {
                    entry.Name,
                    FormatSize(entry.Size),
                    FormatSize(entry.CompressedSize),
                    entry.Modified
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Finds files containing a binary signature in the current folder.</summary>
    private async Task SignatureSearchAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        var signature = PromptForm.Show(
            FindForm(),
            "Binary signature search",
            "Hex signature (e.g. 50 4B 03 04 for a zip):",
            "50 4B 03 04");
        if (string.IsNullOrWhiteSpace(signature))
        {
            return;
        }

        try
        {
            _filesStatus.Text = "Searching…";
            var response = await RequestAsync(
                Commands.FileSignatureSearch,
                new { path = _currentPath, signature, maxResults = 500 },
                300);
            var results = response.As<FileSearchDto>() ?? throw new InvalidDataException("Invalid signature search response");
            _filesStatus.Text = $"{results.Entries.Length} file(s) with signature {signature}";
            using var dialog = new SearchResultsForm(results.Entries);
            dialog.ShowDialog(FindForm());
            if (dialog.SelectedFolder is not null)
            {
                await LoadFilesAsync(dialog.SelectedFolder);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Byte-by-byte comparison of the two selected files.</summary>
    private async Task CompareBinaryAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 2 || entries.Any(entry => entry.IsDirectory) || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select exactly two files to compare.";
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.FileCompare, new
            {
                path = Path.Combine(_currentPath, entries[0].Name),
                otherPath = Path.Combine(_currentPath, entries[1].Name)
            }, 300);
            var result = response.As<BinaryCompareDto>() ?? throw new InvalidDataException("Invalid compare response");
            var rows = result.Equal
                ? new[]
                {
                    new[] { "Result", "The two files are identical", "" },
                    new[] { "Size", FormatSize(result.Length), "" }
                }
                : new[]
                {
                    new[] { "Result", "Files differ", "" },
                    new[] { "First difference", result.FirstDifference.ToString(), "byte offset" },
                    new[] { "Size", FormatSize(result.Length), "" },
                    new[] { entries[0].Name, result.LeftHex, "" },
                    new[] { entries[1].Name, result.RightHex, "" }
                };
            using var dialog = new TextListForm(
                $"Binary compare - {entries[0].Name} / {entries[1].Name}",
                new[] { "Item", "Value", "" },
                rows);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private static readonly HashSet<string> PreviewExtensions = new(StringComparer.OrdinalIgnoreCase)    {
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

    /// <summary>Steps through the frames of a remote MJPEG video (AVI) without a full player.</summary>
    private async Task PreviewVideoFramesAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one video file to preview.";
            return;
        }

        var extension = Path.GetExtension(entries[0].Name);
        var temp = Path.Combine(Path.GetTempPath(), "argus-video-" + Guid.NewGuid().ToString("N") + extension.ToLowerInvariant());
        try
        {
            await DownloadStreamAsync(Path.Combine(_currentPath, entries[0].Name), temp, Commands.FileDownload);
            using var preview = new VideoFrameForm(entries[0].Name, temp);
            preview.ShowDialog(FindForm());
        }
        finally
        {
            TryDeleteFile(temp);
        }
    }

    /// <summary>
    /// PDF preview: the file is fetched and handed to the system PDF viewer, which pages
    /// through it (no PDF engine is bundled with the dashboard).
    /// </summary>
    private async Task PreviewPdfAsync()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0
            || !entries[0].Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            _filesStatus.Text = "Select one PDF file to preview.";
            return;
        }

        var temp = Path.Combine(Path.GetTempPath(), "argus-pdf-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await DownloadStreamAsync(Path.Combine(_currentPath, entries[0].Name), temp, Commands.FileDownload);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(temp) { UseShellExecute = true });
            _filesStatus.Text = "PDF opened in the system viewer (page by page).";
        }
        catch (Exception exception)
        {
            ShowError(exception);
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

    /// <summary>Runs a transfer later, on the UI thread; cancelling the queued row skips it.</summary>
    private static async Task RunScheduledAsync(ListViewItem transfer, TimeSpan delay, Transfer state, Func<Task> action)
    {
        var deadline = Environment.TickCount64 + (long)delay.TotalMilliseconds;
        while ((Environment.TickCount64 < deadline || state.Paused) && !state.Cancelled)
        {
            await Task.Delay((int)Math.Clamp(deadline - Environment.TickCount64, 50, 1000));
        }

        if (state.Cancelled)
        {
            transfer.SubItems[3].Text = "cancelled";
            return;
        }

        state.Paused = false;
        await action();
        transfer.SubItems[3].Text = "done";
    }

    private ListViewItem AddTransferItem(string name, string direction)    {
        var item = new ListViewItem(name);
        item.SubItems.Add(direction);
        item.SubItems.Add("");
        item.SubItems.Add("queued");
        _transfers.Items.Insert(0, item);
        return item;
    }

    /// <summary>Adds a transfer to the queue; the returned task completes when it is over.</summary>
    private Task QueueTransfer(ListViewItem item, Func<Transfer, Task> work)
    {
        var state = item.Tag as Transfer ?? new Transfer();
        state.Item = item;
        state.Work = work;
        state.Paused = false;
        state.Cancelled = false;
        state.PauseRequested = false;
        state.Completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        item.Tag = state;
        item.SubItems[3].Text = "queued";
        _transferQueue.Add(state);
        PumpTransfers();
        return state.Completion.Task;
    }

    /// <summary>Starts queued transfers, highest priority first, while a slot is free.</summary>
    private async void PumpTransfers()
    {
        while (_runningTransfers < MaxParallelTransfers)
        {
            var next = _transferQueue
                .Where(candidate => !candidate.Running && !candidate.Paused && !candidate.Cancelled && candidate.Work is not null)
                .OrderByDescending(candidate => candidate.Priority)
                .FirstOrDefault();
            if (next is null)
            {
                return;
            }

            next.Running = true;
            _runningTransfers++;
            if (next.Item is { } runningRow)
            {
                runningRow.SubItems[3].Text = "running";
            }

            try
            {
                await next.Work!(next);
            }
            catch (Exception exception)
            {
                if (next.Item is { } failedRow)
                {
                    failedRow.SubItems[3].Text = "error: " + exception.Message;
                }
            }
            finally
            {
                next.Running = false;
                _runningTransfers--;
                _transferQueue.Remove(next);
                next.Completion.TrySetResult();
                PumpTransfers();
            }
        }
    }

    /// <summary>Aggregated view of the transfers of this session (counts and bytes by state).</summary>
    private void ShowTransferSummary()
    {
        var rows = _transfers.Items.Cast<ListViewItem>().ToArray();
        if (rows.Length == 0)
        {
            _filesStatus.Text = "No transfer yet.";
            return;
        }

        long BytesOf(IEnumerable<ListViewItem> items) => items.Sum(row => (row.Tag as Transfer)?.Written ?? 0);
        var done = rows.Where(row => row.SubItems[3].Text == "done").ToArray();
        var cancelled = rows.Where(row => row.SubItems[3].Text.Contains("cancel", StringComparison.OrdinalIgnoreCase)).ToArray();
        var errors = rows.Where(row => row.SubItems[3].Text.StartsWith("error", StringComparison.OrdinalIgnoreCase)).ToArray();
        var others = rows.Except(done).Except(cancelled).Except(errors).ToArray();

        var summary = new List<string[]>
        {
            new[] { "Completed", done.Length.ToString(), FormatSize(BytesOf(done)) },
            new[] { "Running / queued / paused", others.Length.ToString(), FormatSize(BytesOf(others)) },
            new[] { "Cancelled", cancelled.Length.ToString(), FormatSize(BytesOf(cancelled)) },
            new[] { "Errors", errors.Length.ToString(), FormatSize(BytesOf(errors)) },
            new[] { "Total", rows.Length.ToString(), FormatSize(BytesOf(rows)) }
        };
        summary.AddRange(rows
            .GroupBy(row => row.SubItems[1].Text)
            .Select(group => new[]
            {
                "Direction: " + (group.Key.Length == 0 ? "?" : group.Key),
                group.Count().ToString(),
                FormatSize(BytesOf(group))
            }));

        using var dialog = new TextListForm(
            $"Transfer summary ({_currentPath})",
            new[] { "State", "Count", "Bytes" },
            summary.ToArray());
        dialog.ShowDialog(FindForm());
    }

    private void CancelSelectedTransfer()
    {
        if (_transfers.SelectedItems.Count == 0 || _transfers.SelectedItems[0].Tag is not Transfer transfer)
        {
            return;
        }

        transfer.Cancelled = true;
        transfer.PauseRequested = false;
        if (!transfer.Running)
        {
            _transferQueue.Remove(transfer);
            _transfers.SelectedItems[0].SubItems[3].Text = "cancelled";
            transfer.Completion.TrySetResult();
            PumpTransfers();
            return;
        }

        _transfers.SelectedItems[0].SubItems[3].Text = "cancelling…";
        if (transfer.Channel > 0)
        {
            _ = CancelRemoteStreamAsync(transfer.Channel);
        }
    }

    /// <summary>Stops the agent's stream for one channel (download) instead of just dropping bytes.</summary>
    private async Task CancelRemoteStreamAsync(int channel)
    {
        try
        {
            await RequestAsync(Commands.FileCancel, new { channel }, 5);
        }
        catch
        {
            // Best effort: the transfer still ends by itself.
        }
    }

    /// <summary>Pauses a queued transfer, or a running one (the stream restarts from the saved offset on resume).</summary>
    private void PauseSelectedTransfer()
    {
        if (_transfers.SelectedItems.Count == 0 || _transfers.SelectedItems[0].Tag is not Transfer transfer)
        {
            return;
        }

        if (!transfer.Running)
        {
            transfer.Paused = true;
            _transfers.SelectedItems[0].SubItems[3].Text = "paused";
            return;
        }

        transfer.PauseRequested = true;
        _transfers.SelectedItems[0].SubItems[3].Text = "pausing…";
        if (transfer.Channel > 0)
        {
            _ = CancelRemoteStreamAsync(transfer.Channel);
        }
    }

    private void ResumeSelectedTransfer()
    {
        if (_transfers.SelectedItems.Count == 0 || _transfers.SelectedItems[0].Tag is not Transfer transfer)
        {
            return;
        }

        if (transfer.ResumeAction is { } resume)
        {
            _transfers.SelectedItems[0].SubItems[3].Text = "queued";
            _ = resume();
            return;
        }

        transfer.Paused = false;
        _transfers.SelectedItems[0].SubItems[3].Text = "queued";
        PumpTransfers();
    }

    private void SetSelectedTransferPriority(int priority)
    {
        if (_transfers.SelectedItems.Count == 0 || _transfers.SelectedItems[0].Tag is not Transfer transfer)
        {
            return;
        }

        transfer.Priority = priority;
        if (!transfer.Running)
        {
            _transfers.SelectedItems[0].SubItems[3].Text = priority switch
            {
                2 => "queued (high)",
                0 => "queued (low)",
                _ => "queued"
            };
            PumpTransfers();
        }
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

    /// <summary>True when path is the root or a descendant of it.</summary>
    private static bool IsUnderRoot(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd('\\');
        var fullPath = Path.GetFullPath(path).TrimEnd('\\');
        return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
               || fullPath.StartsWith(fullRoot + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Plays a remote media file locally without downloading it first: the loopback WebDAV
    /// endpoint serves byte ranges, so the browser/player reads it progressively.
    /// </summary>
    private void StreamLocally()
    {
        var entries = SelectedEntries();
        if (entries.Length != 1 || entries[0].IsDirectory || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one file to stream locally.";
            return;
        }

        try
        {
            if (_webDav is null || !IsUnderRoot(_webDav.Root, _currentPath))
            {
                _webDav?.Dispose();
                _webDav = new WebDavServer(_connection, (int)_webDavPort.Value, _currentPath);
                _webDavButton.Text = "Stop WebDAV";
            }

            var relative = Path.GetRelativePath(_webDav.Root, Path.Combine(_currentPath, entries[0].Name));
            var url = _webDav.Url + string.Join("/", relative.Split('\\').Select(Uri.EscapeDataString));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            _filesStatus.Text = $"Streaming {entries[0].Name} over HTTP ranges - nothing is downloaded first.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Pushes a local file (session export, capture…) to S3.</summary>
    private async Task UploadLocalToS3Async()
    {
        if (_localList.SelectedItems.Count == 0
            || _localList.SelectedItems[0].Tag is not string selected
            || !File.Exists(selected))
        {
            _filesStatus.Text = "Select one local file to upload.";
            return;
        }

        if (!S3Uploader.IsConfigured)
        {
            _filesStatus.Text = "S3 is not configured in server.json.";
            return;
        }

        var key = PromptForm.Show(FindForm(), "Upload to S3", "Object key:", "sessions/" + Path.GetFileName(selected));
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        try
        {
            _filesStatus.Text = $"Uploading {Path.GetFileName(selected)} to S3…";
            await S3Uploader.UploadAsync(selected, key.Trim());
            _filesStatus.Text = $"Uploaded to S3: {key.Trim()}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void CleanupFiles()
    {
        SaveFileSessions();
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

    /// <summary>Opens the cross-mount window with the other connected agents.</summary>
    private void ShowPeerMount()
    {
        var peers = PeersProvider?.Invoke()?.Where(peer => !ReferenceEquals(peer, _connection) && !peer.IsClosed).ToArray()
                    ?? Array.Empty<AgentConnection>();
        if (peers.Length == 0)
        {
            _filesStatus.Text = "No other agent is connected - open another client first.";
            return;
        }

        var form = new PeerMountForm(_connection, peers);
        form.Show(FindForm());
    }

    private void RecordOperation(string text)
    {
        _operationHistory.Add($"{DateTime.Now:HH:mm:ss}  {text}");
        if (_operationHistory.Count > 500)
        {
            _operationHistory.RemoveAt(0);
        }
    }

    // ---------------------------------------------------------------- undo
    /// <summary>Records the inverse of a just-completed operation in the undo stack.</summary>
    private void PushUndo(string label, Func<Task> action)
    {
        _undoStack.Push((label, action));
        UpdateUndoMenu();
    }

    private void UpdateUndoMenu()
    {
        if (_undoMenuItem is null)
        {
            return;
        }

        _undoMenuItem.Enabled = _undoStack.Count > 0;
        _undoMenuItem.Text = _undoStack.Count > 0
            ? $"Undo: {_undoStack.Peek().Label}"
            : "Undo last operation";
    }

    private async Task UndoLastOperationAsync()
    {
        if (_undoStack.Count == 0)
        {
            _filesStatus.Text = "Nothing to undo.";
            return;
        }

        var (label, action) = _undoStack.Pop();
        try
        {
            await action();
            _filesStatus.Text = $"Undone: {label}";
            RecordOperation($"Undo: {label}");
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
        finally
        {
            UpdateUndoMenu();
            if (_currentPath.Length > 0 && !_connection.IsClosed)
            {
                await LoadFilesAsync(_currentPath);
            }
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

    private async Task ConvertSelectedImagesAsync()
    {
        var images = SelectedEntries()
            .Where(entry => !entry.IsDirectory && PreviewExtensions.Contains(Path.GetExtension(entry.Name)))
            .ToArray();
        if (images.Length == 0 || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select image files first.";
            return;
        }

        var format = PromptForm.Show(FindForm(), "Convert images", "Target format (PNG/JPEG/BMP/GIF):", "PNG");
        if (string.IsNullOrWhiteSpace(format))
        {
            return;
        }

        var qualityText = PromptForm.Show(FindForm(), "Convert images", "JPEG quality (10-100):", "85");
        var quality = int.TryParse(qualityText, out var parsed) ? parsed : 85;
        try
        {
            var response = await RequestAsync(
                Commands.FileConvertImages,
                new
                {
                    paths = images.Select(image => Path.Combine(_currentPath, image.Name)).ToArray(),
                    format = format.Trim(),
                    quality
                },
                600);
            var result = response.As<ImageConvertResultDto>() ?? throw new InvalidDataException("Invalid convert response");
            _filesStatus.Text = $"{result.Converted} image(s) converted to {format.Trim().ToUpperInvariant()}.";
            if (result.Errors.Length > 0)
            {
                ShowError(new InvalidOperationException(string.Join(Environment.NewLine, result.Errors)));
            }

            await LoadFilesAsync(_currentPath);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task FindDuplicatesAsync()
    {
        if (_currentPath.Length == 0)
        {
            return;
        }

        try
        {
            _filesStatus.Text = "Hashing files…";
            var response = await RequestAsync(Commands.FileDuplicates, new { path = _currentPath }, 600);
            var duplicates = response.As<DuplicateListDto>() ?? throw new InvalidDataException("Invalid duplicate list");
            _filesStatus.Text = $"{duplicates.Groups.Length} duplicate group(s), {FormatSize(duplicates.WastedBytes)} wasted";
            using var dialog = new TextListForm(
                $"Duplicates in {_currentPath} - {FormatSize(duplicates.WastedBytes)} wasted",
                new[] { "Size", "Count", "Hash", "Paths" },
                duplicates.Groups.Select(group => new[]
                {
                    FormatSize(group.Size),
                    group.Paths.Length.ToString(),
                    group.Hash[..Math.Min(16, group.Hash.Length)],
                    string.Join(" | ", group.Paths)
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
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
        var msiFiles = SelectedEntries()
            .Where(entry => !entry.IsDirectory && entry.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (msiFiles.Length == 0 || _currentPath.Length == 0)
        {
            _filesStatus.Text = "Select one or more .msi files.";
            return;
        }

        var question = msiFiles.Length == 1
            ? $"Install {msiFiles[0].Name} silently on the target (msiexec /qn)?"
            : $"Install {msiFiles.Length} MSI packages silently on the target?\n\n{string.Join("\n", msiFiles.Select(file => "  " + file.Name))}";
        if (MessageBox.Show(
                FindForm(),
                question,
                "Install MSI",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var errors = new List<string>();
        foreach (var file in msiFiles)
        {
            try
            {
                await RequestAsync(Commands.AdminMsiInstall, new { path = Path.Combine(_currentPath, file.Name) }, 30);
            }
            catch (Exception exception)
            {
                errors.Add($"{file.Name}: {exception.Message}");
            }
        }

        _filesStatus.Text = $"{msiFiles.Length - errors.Count} MSI installation(s) started.";
        if (errors.Count > 0)
        {
            ShowError(new InvalidOperationException(string.Join(Environment.NewLine, errors)));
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
