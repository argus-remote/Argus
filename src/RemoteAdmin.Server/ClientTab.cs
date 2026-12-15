using System.Diagnostics;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>One dashboard tab per connected client, with a page for each administration area.</summary>
public sealed partial class ClientTab : UserControl
{
    private readonly AgentConnection _connection;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label _connectionStatus = new();
    private readonly Button _disconnectButton = new();
    private readonly Button _closeTabButton = new();
    private readonly TextBox _globalSearch = new();
    private readonly Button _globalSearchFind = new();
    private readonly Label _globalSearchStatus = new();
    private readonly Panel _trafficGraph = new() { Dock = DockStyle.Right, Width = 140 };
    private readonly List<long> _trafficHistory = new();
    private long _lastTrafficSample;    private readonly System.Windows.Forms.Timer _latencyTimer = new() { Interval = 5000 };
    private bool _latencyBusy;
    private bool _cleanedUp;

    public ClientTab(AgentConnection connection)
    {
        _connection = connection;
        Dock = DockStyle.Fill;
        _tabs.Alignment = UiSettings.TabAlignment;

        var bottomBar = new Panel { Dock = DockStyle.Bottom, Height = 28 };

        _connectionStatus.Dock = DockStyle.Fill;
        _connectionStatus.TextAlign = ContentAlignment.MiddleLeft;
        _connectionStatus.Padding = new Padding(8, 0, 0, 0);
        _connectionStatus.Text = $"Connected to {connection.Hello?.Name} ({connection.RemoteAddress})";
        _connectionStatus.ForeColor = Color.DarkGreen;

        _disconnectButton.Text = "Disconnect";
        _disconnectButton.AutoSize = true;
        _disconnectButton.Click += (_, _) => _ = _connection.DisposeAsync();

        _closeTabButton.Text = "Close tab";
        _closeTabButton.AutoSize = true;
        _closeTabButton.Click += (_, _) => CloseTab();

        var statsButton = new Button { Text = "Stats", AutoSize = true };
        statsButton.Click += (_, _) => ShowChannelStats();

        var bottomButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 260,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };
        bottomButtons.Controls.Add(statsButton);
        bottomButtons.Controls.Add(_disconnectButton);
        bottomButtons.Controls.Add(_closeTabButton);

        bottomBar.Controls.Add(_connectionStatus);
        bottomBar.Controls.Add(bottomButtons);
        bottomBar.Controls.Add(_trafficGraph);

        _trafficGraph.Paint += (_, eventArgs) =>
        {
            var graphics = eventArgs.Graphics;
            graphics.Clear(Theme.Surface);
            if (_trafficHistory.Count == 0)
            {
                return;
            }

            var max = Math.Max(1, _trafficHistory.Max());
            var barWidth = Math.Max(1, _trafficGraph.Width / Math.Max(1, _trafficHistory.Count));
            using var brush = new SolidBrush(Theme.Accent);
            for (var i = 0; i < _trafficHistory.Count; i++)
            {
                var height = (int)(_trafficHistory[i] * (_trafficGraph.Height - 3) / max);
                graphics.FillRectangle(
                    brush,
                    i * barWidth,
                    _trafficGraph.Height - height - 1,
                    Math.Max(1, barWidth - 1),
                    height);
            }
        };

        _tabs.TabPages.Add(CreateDesktopTab());
        _tabs.TabPages.Add(CreateFilesTab());
        _tabs.TabPages.Add(CreateProcessesTab());
        _tabs.TabPages.Add(CreateServicesTab());
        _tabs.TabPages.Add(CreateStartupTab());
        _tabs.TabPages.Add(CreateSoftwareTab());
        _tabs.TabPages.Add(CreateShellTab());
        _tabs.TabPages.Add(CreateRegistryTab());
        _tabs.TabPages.Add(CreateNetworkTab());
        _tabs.TabPages.Add(CreateSystemTab());
        _tabs.TabPages.Add(CreateAdminTab());

        Controls.Add(_tabs);
        Controls.Add(bottomBar);

        _globalSearch.PlaceholderText = "Search all tabs…";
        _globalSearch.Width = 260;
        _globalSearch.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                FindInTabs();
            }
        };
        _globalSearchFind.Text = "Find";
        _globalSearchFind.Width = 60;
        _globalSearchFind.Click += (_, _) => FindInTabs();
        _globalSearchStatus.AutoSize = true;
        _globalSearchStatus.Padding = new Padding(8, 6, 0, 0);
        var searchBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 28, WrapContents = false };
        searchBar.Controls.AddRange(new Control[] { _globalSearch, _globalSearchFind, _globalSearchStatus });
        Controls.Add(searchBar);

        _connection.BinaryReceived += OnBinaryReceived;
        _connection.Closed += OnConnectionClosed;

        _latencyTimer.Tick += async (_, _) => await UpdateLatencyAsync();
        _latencyTimer.Start();

        Disposed += (_, _) => Cleanup();
        Theme.Apply(this);
        Localization.Translate(this);
    }

    private void SampleTraffic()
    {
        var total = _connection.BytesSent + _connection.BytesReceived;
        var delta = Math.Max(0, total - _lastTrafficSample);
        _lastTrafficSample = total;
        _trafficHistory.Add(delta);
        if (_trafficHistory.Count > 60)
        {
            _trafficHistory.RemoveAt(0);
        }

        _trafficGraph.Invalidate();
    }

    private void ShowChannelStats()
    {
        var rows = _connection.ChannelBytes
            .OrderByDescending(pair => pair.Value)
            .Select(pair => new[] { ChannelName(pair.Key), pair.Value.ToString(), FormatSize(pair.Value) })
            .ToArray();
        using var dialog = new TextListForm("Channel statistics", new[] { "Channel", "Bytes", "Size" }, rows);
        dialog.ShowDialog(this);
    }

    private static string ChannelName(int channel) => channel switch
    {
        Commands.ScreenChannel => "Screen",
        Commands.AudioSystemChannel => "Audio (system)",
        Commands.AudioMicrophoneChannel => "Audio (microphone)",
        _ when channel >= Commands.FirstFileChannel => $"File transfer #{channel}",
        _ => $"Channel {channel}"
    };

    private void FindInTabs()
    {
        var query = _globalSearch.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        foreach (TabPage page in _tabs.TabPages)
        {
            if (!FindInControl(page, query))
            {
                continue;
            }

            _tabs.SelectedTab = page;
            _globalSearchStatus.Text = $"Found in {page.Text}";
            return;
        }

        _globalSearchStatus.Text = "Not found";
    }

    /// <summary>Looks for the query in list views, grids, text boxes and rich text boxes, depth first.</summary>
    private bool FindInControl(Control control, string query)
    {
        if (ReferenceEquals(control, _globalSearch))
        {
            return false;
        }

        switch (control)
        {
            case ListView list:
                foreach (ListViewItem item in list.Items)
                {
                    if (!item.SubItems.Cast<ListViewItem.ListViewSubItem>()
                            .Any(subItem => subItem.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    list.SelectedItems.Clear();
                    item.Selected = true;
                    item.EnsureVisible();
                    return true;
                }

                break;

            case DataGridView grid:
                foreach (DataGridViewRow row in grid.Rows)
                {
                    if (!row.Cells.Cast<DataGridViewCell>()
                            .Any(cell => (cell.Value?.ToString() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    grid.ClearSelection();
                    row.Selected = true;
                    if (row.Index >= 0)
                    {
                        grid.FirstDisplayedScrollingRowIndex = row.Index;
                    }

                    return true;
                }

                break;

            case RichTextBox rich:
                var richIndex = rich.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (richIndex >= 0)
                {
                    rich.Focus();
                    rich.Select(richIndex, query.Length);
                    return true;
                }

                break;

            case TextBox text:
                var textIndex = text.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (textIndex >= 0)
                {
                    text.Focus();
                    text.Select(textIndex, query.Length);
                    return true;
                }

                break;
        }

        foreach (Control child in control.Controls)
        {
            if (FindInControl(child, query))
            {
                return true;
            }
        }

        return false;
    }

    private void CloseTab()
    {
        if (Parent is TabPage page && page.Parent is TabControl tabs)
        {
            tabs.TabPages.Remove(page);
            page.Dispose();
        }
    }

    private async Task UpdateLatencyAsync()
    {
        if (_latencyBusy || _connection.IsClosed)
        {
            return;
        }

        _latencyBusy = true;
        var started = Stopwatch.GetTimestamp();
        try
        {
            await _connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5));
            var milliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            _connectionStatus.Text =
                $"Connected to {_connection.Hello?.Name} ({_connection.RemoteAddress}) · {milliseconds:0} ms"
                + $" · ↑ {FormatSize(_connection.BytesSent)} ↓ {FormatSize(_connection.BytesReceived)}";
            SampleTraffic();
        }
        catch
        {
            // A missed ping is not fatal; keep the previous status.
        }
        finally
        {
            _latencyBusy = false;
        }
    }

    private async Task<Message> RequestAsync(string command, object? payload = null, int timeoutSeconds = 30)
    {
        if (RoleContext.ReadOnly && RoleContext.IsWriteCommand(command))
        {
            throw new InvalidOperationException("Read-only mode: this action is blocked.");
        }

        return await _connection.RequestAsync(command, payload, TimeSpan.FromSeconds(timeoutSeconds));
    }

    private void ShowError(Exception exception)
    {
        if (IsDisposed)
        {
            return;
        }

        MessageBox.Show(FindForm(), exception.Message, "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void OnConnectionClosed(AgentConnection connection)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (IsDisposed)
            {
                return;
            }

            _latencyTimer.Stop();
            _disconnectButton.Enabled = false;
            _connectionStatus.Text = "Disconnected";
            _connectionStatus.ForeColor = Color.Firebrick;
            _tabs.Enabled = false;
        });
    }

    private void Cleanup()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;
        _latencyTimer.Stop();
        _latencyTimer.Dispose();
        _connection.BinaryReceived -= OnBinaryReceived;
        _connection.Closed -= OnConnectionClosed;
        CleanupDesktop();
        CleanupShell();
        CleanupNetwork();
        CleanupFiles();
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
