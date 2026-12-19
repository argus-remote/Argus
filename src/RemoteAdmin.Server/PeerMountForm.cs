using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Cross-mount: the current agent and another connected agent side by side, to browse both
/// file systems and copy files between them through the dashboard.
/// </summary>
internal sealed class PeerMountForm : Form
{
    private sealed record PeerItem(AgentConnection Connection)
    {
        public override string ToString() => $"{Connection.Hello?.Name} ({Connection.RemoteAddress})";
    }

    private readonly AgentConnection _local;
    private readonly ComboBox _peerCombo = new();
    private AgentConnection? _peer;
    private readonly TextBox _peerPath = new();
    private readonly TextBox _localPath = new();
    private readonly ListView _peerList = new();
    private readonly ListView _localList = new();
    private readonly Label _status = new();
    private bool _busy;

    public PeerMountForm(AgentConnection local, IEnumerable<AgentConnection> peers)
    {
        _local = local;
        Text = "Cross-mount - copy between two agents";
        Size = new Size(1100, 700);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34 };
        top.Controls.Add(new Label { Text = "Peer:", AutoSize = true, Padding = new Padding(4, 9, 0, 0) });
        _peerCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _peerCombo.Width = 340;
        foreach (var peer in peers.Where(peer => !ReferenceEquals(peer, local) && !peer.IsClosed))
        {
            _peerCombo.Items.Add(new PeerItem(peer));
        }

        if (_peerCombo.Items.Count > 0)
        {
            _peerCombo.SelectedIndex = 0;
            _peer = (_peerCombo.SelectedItem as PeerItem)?.Connection;
        }

        _peerCombo.SelectedIndexChanged += (_, _) =>
        {
            _peer = (_peerCombo.SelectedItem as PeerItem)?.Connection;
            _ = LoadDrivesAsync();
        };
        top.Controls.Add(_peerCombo);
        top.Controls.Add(_status);

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 540 };

        ConfigureList(_peerList);
        ConfigureList(_localList);
        _peerList.DoubleClick += (_, _) => _ = OpenSelectedAsync(true);
        _localList.DoubleClick += (_, _) => _ = OpenSelectedAsync(false);

        split.Panel1.Controls.Add(_peerList);
        split.Panel1.Controls.Add(BuildPaneBar(_peerPath, true));
        split.Panel2.Controls.Add(_localList);
        split.Panel2.Controls.Add(BuildPaneBar(_localPath, false));

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36 };
        var copyToLocal = new Button { Text = "Copy to this agent →", Width = 170 };
        copyToLocal.Click += (_, _) => _ = CopyAsync(fromPeer: true);
        var copyToPeer = new Button { Text = "← Copy to peer", Width = 150 };
        copyToPeer.Click += (_, _) => _ = CopyAsync(fromPeer: false);
        bottom.Controls.AddRange(new Control[] { copyToLocal, copyToPeer });

        Controls.Add(split);
        Controls.Add(top);
        Controls.Add(bottom);

        Shown += (_, _) => _ = LoadDrivesAsync();
        Theme.Apply(this);
    }

    private static void ConfigureList(ListView list)
    {
        list.Dock = DockStyle.Fill;
        list.View = View.Details;
        list.FullRowSelect = true;
        list.GridLines = true;
        list.Columns.Add("Name", 320);
        list.Columns.Add("Size", 100);
        list.Columns.Add("Type", 90);
    }

    private Control BuildPaneBar(TextBox path, bool isPeer)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        var up = new Button { Text = "Up", Width = 50 };
        up.Click += (_, _) => _ = NavigateAsync(isPeer, Path.GetDirectoryName(path.Text.Trim()) ?? path.Text.Trim());
        path.Width = 700;
        path.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                _ = NavigateAsync(isPeer, path.Text.Trim());
            }
        };
        var go = new Button { Text = "Go", Width = 50 };
        go.Click += (_, _) => _ = NavigateAsync(isPeer, path.Text.Trim());
        bar.Controls.AddRange(new Control[] { up, path, go });
        return bar;
    }

    private async Task LoadDrivesAsync()
    {
        try
        {
            if (_peer is not null)
            {
                var peerResponse = await _peer.RequestAsync(Commands.FileDrives, null, TimeSpan.FromSeconds(15));
                if (peerResponse.As<DriveListDto>()?.Drives.FirstOrDefault() is { } peerDrive)
                {
                    await LoadAsync(_peer, peerDrive.Name, _peerList, _peerPath);
                }
            }

            if (_localPath.Text.Length == 0)
            {
                var localResponse = await _local.RequestAsync(Commands.FileDrives, null, TimeSpan.FromSeconds(15));
                if (localResponse.As<DriveListDto>()?.Drives.FirstOrDefault() is { } localDrive)
                {
                    await LoadAsync(_local, localDrive.Name, _localList, _localPath);
                }
            }
        }
        catch (Exception exception)
        {
            _status.Text = exception.Message;
        }
    }

    private async Task NavigateAsync(bool isPeer, string path)
    {
        if (path.Length == 0)
        {
            return;
        }

        if (isPeer)
        {
            if (_peer is not null)
            {
                await LoadAsync(_peer, path, _peerList, _peerPath);
            }
        }
        else
        {
            await LoadAsync(_local, path, _localList, _localPath);
        }
    }

    private async Task LoadAsync(AgentConnection connection, string path, ListView list, TextBox pathBox)
    {
        try
        {
            var response = await connection.RequestAsync(Commands.FileList, new { path }, TimeSpan.FromSeconds(30));
            var listing = response.As<FileListDto>() ?? throw new InvalidDataException("Invalid listing");
            pathBox.Text = listing.Path;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in listing.Entries)
                {
                    var item = new ListViewItem(entry.Name) { Tag = entry };
                    item.SubItems.Add(entry.IsDirectory ? "<DIR>" : FormatSize(entry.Size));
                    item.SubItems.Add(entry.IsDirectory ? "Folder" : Path.GetExtension(entry.Name));
                    list.Items.Add(item);
                }
            }
            finally
            {
                list.EndUpdate();
            }
        }
        catch (Exception exception)
        {
            _status.Text = exception.Message;
        }
    }

    private async Task OpenSelectedAsync(bool isPeer)
    {
        var list = isPeer ? _peerList : _localList;
        if (list.SelectedItems.Count != 1
            || list.SelectedItems[0].Tag is not FileEntryDto entry
            || !entry.IsDirectory)
        {
            return;
        }

        var basePath = isPeer ? _peerPath.Text : _localPath.Text;
        await NavigateAsync(isPeer, Path.Combine(basePath, entry.Name));
    }

    /// <summary>Copies the selected files through a temp file: download from one agent, upload to the other.</summary>
    private async Task CopyAsync(bool fromPeer)
    {
        if (_busy)
        {
            return;
        }

        var from = fromPeer ? _peer : _local;
        var to = fromPeer ? _local : _peer;
        var fromFolder = fromPeer ? _peerPath.Text : _localPath.Text;
        var toFolder = fromPeer ? _localPath.Text : _peerPath.Text;
        var list = fromPeer ? _peerList : _localList;
        if (from is null || to is null || fromFolder.Length == 0 || toFolder.Length == 0)
        {
            _status.Text = "Mount both sides first.";
            return;
        }

        var entries = list.SelectedItems.Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<FileEntryDto>()
            .Where(entry => !entry.IsDirectory)
            .ToArray();
        if (entries.Length == 0)
        {
            _status.Text = "Select files to copy (folders are skipped).";
            return;
        }

        _busy = true;
        try
        {
            foreach (var entry in entries)
            {
                var temp = Path.Combine(Path.GetTempPath(), "argus-xmount-" + Guid.NewGuid().ToString("N"));
                try
                {
                    _status.Text = $"Fetching {entry.Name}…";
                    await DownloadToFileAsync(from, Path.Combine(fromFolder, entry.Name), temp);
                    _status.Text = $"Sending {entry.Name}…";
                    await UploadFileAsync(to, temp, Path.Combine(toFolder, entry.Name));
                    _status.Text = $"{entry.Name} copied ({FormatSize(entry.Size)}).";
                }
                catch (Exception exception)
                {
                    _status.Text = $"{entry.Name}: {exception.Message}";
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

            await LoadAsync(to, toFolder, fromPeer ? _localList : _peerList, fromPeer ? _localPath : _peerPath);
        }
        finally
        {
            _busy = false;
        }
    }

    private static async Task DownloadToFileAsync(AgentConnection connection, string remotePath, string localPath)
    {
        var channel = connection.AllocateChannel();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var stream = File.Create(localPath);
        connection.RegisterChannel(
            channel,
            data => stream.Write(data, 0, data.Length),
            () => finished.TrySetResult());
        await connection.RequestAsync(Commands.FileDownload, new { path = remotePath, channel }, TimeSpan.FromSeconds(30));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(120));
    }

    private static async Task UploadFileAsync(AgentConnection connection, string localPath, string remotePath)
    {
        var size = new FileInfo(localPath).Length;
        var channel = connection.AllocateChannel();
        await connection.RequestAsync(
            Commands.FileUpload,
            new { path = remotePath, channel, size, offset = 0, compress = false },
            TimeSpan.FromSeconds(30));
        await using var stream = File.OpenRead(localPath);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            await connection.SendBinaryAsync(channel, buffer.AsMemory(0, read));
        }

        await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }
}
