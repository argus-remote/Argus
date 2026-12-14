using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

public sealed class MainForm : Form
{
    private readonly TabControl _tabs = new();
    private readonly TabPage _clientsPage = new("Clients");
    private readonly TabPage _logPage = new("Log");
    private readonly RichTextBox _serverLog = new();
    private readonly ListView _clients = new();
    private readonly NumericUpDown _port = new();
    private readonly Button _startButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _settingsButton = new();
    private readonly Button _themeButton = new();
    private readonly TextBox _filter = new();
    private readonly ToolStripStatusLabel _serverStatus = new("Server stopped");
    private readonly ToolStripStatusLabel _clientCount = new("0 clients");
    private readonly ServerConfig _config;
    private readonly string _certificatePath;
    private readonly List<(AgentConnection Connection, ListViewItem Item)> _clientEntries = new();
    private X509Certificate2 _certificate;
    private AgentListener? _listener;
    private NotifyIcon? _trayIcon;

    public MainForm()
    {
        Text = "RemoteAdmin Server";
        MinimumSize = new Size(1000, 600);
        Size = new Size(1280, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);

        _config = ServerConfig.Load();
        _certificatePath = Path.Combine(AppContext.BaseDirectory, "server.pfx");
        _certificate = Certificates.LoadOrCreate(_certificatePath);

        Theme.SetDark(_config.DarkTheme);
        BuildUi();
        Theme.Apply(this);

        Shown += (_, _) =>
        {
            if (_config.AutoStart && _listener is null)
            {
                StartServer();
            }

            if (_config.StartWithWindows)
            {
                ApplyStartupShortcut(false);
            }
        };

        FormClosing += (_, _) =>
        {
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            try
            {
                _listener?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Shutting down anyway.
            }

            _certificate.Dispose();
        };

        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                ShowTrayIcon();
            }
        };
    }

    /// <summary>Adds a tray icon while minimized, without hiding the window from the taskbar.</summary>
    private void ShowTrayIcon()
    {
        if (_trayIcon is null)
        {
            _trayIcon = new NotifyIcon { Text = "RemoteAdmin Server", Icon = SystemIcons.Application };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open dashboard", null, (_, _) => RestoreFromTray());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => Close());
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        }

        _trayIcon.Visible = true;
    }

    private void RestoreFromTray()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
        }

        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void BuildUi()
    {
        _tabs.Dock = DockStyle.Fill;
        _clientsPage.Controls.Add(_clients);
        _tabs.TabPages.Add(_clientsPage);

        _serverLog.Dock = DockStyle.Fill;
        _serverLog.ReadOnly = true;
        _serverLog.BackColor = Color.Black;
        _serverLog.ForeColor = Color.Gainsboro;
        _serverLog.Font = new Font("Consolas", 9f);
        _serverLog.WordWrap = false;
        _serverLog.ScrollBars = RichTextBoxScrollBars.Both;
        _logPage.Controls.Add(_serverLog);
        _tabs.TabPages.Add(_logPage);
        Controls.Add(_tabs);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            Padding = new Padding(8, 10, 8, 4),
            WrapContents = false
        };

        var portLabel = new Label { Text = "Port", AutoSize = true, Padding = new Padding(0, 6, 2, 0) };
        _port.Minimum = 1;
        _port.Maximum = 65535;
        _port.Value = Math.Clamp(_config.Port, 1, 65535);
        _port.Width = 70;
        _port.Margin = new Padding(2, 0, 8, 0);

        _startButton.Text = "▶  Start";
        _startButton.Width = 85;
        _startButton.Click += (_, _) => StartServer();

        _stopButton.Text = "■  Stop";
        _stopButton.Width = 85;
        _stopButton.Enabled = false;
        _stopButton.Click += (_, _) => StopServer();

        _settingsButton.Text = "⚙  Settings…";
        _settingsButton.AutoSize = true;
        _settingsButton.Click += (_, _) => OpenSettings();

        var buildClientButton = new Button { Text = "🛠  Build client…", AutoSize = true };
        buildClientButton.Click += (_, _) =>
        {
            using var builder = new ClientBuilderForm(
                (int)_port.Value,
                _config.Psk,
                Certificates.Fingerprint(_certificate),
                fingerprint =>
                {
                    if (_config.AllowedClientFingerprints.Contains(fingerprint, StringComparer.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    _config.AllowedClientFingerprints.Add(fingerprint);
                    _config.Save();
                    AppendLog($"Client certificate registered: {fingerprint[..16]}… (restart the listener to apply).");
                });
            builder.ShowDialog(this);
        };

        _themeButton.Text = "🌓  Theme";
        _themeButton.AutoSize = true;
        _themeButton.Click += (_, _) =>
        {
            Theme.Toggle();
            _config.DarkTheme = Theme.IsDark;
            _config.Save();
            Theme.Apply(this);
            RefreshServerStatus();
        };

        toolbar.Controls.AddRange(new Control[]
        {
            portLabel, _port, _startButton, _stopButton, _settingsButton, buildClientButton, _themeButton
        });
        Controls.Add(toolbar);

        var statusStrip = new StatusStrip();
        statusStrip.Items.AddRange(new ToolStripItem[]
        {
            _serverStatus,
            new ToolStripStatusLabel { Spring = true },
            _clientCount
        });
        Controls.Add(statusStrip);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 34,
            Padding = new Padding(6, 4, 6, 4),
            WrapContents = false
        };

        var filterLabel = new Label { Text = "Filter", AutoSize = true, Padding = new Padding(0, 6, 4, 0) };
        _filter.Width = 200;
        _filter.PlaceholderText = "machine, user, address…";
        _filter.TextChanged += (_, _) => ApplyFilter();

        var openButton = new Button { Text = "Open", Width = 70, Margin = new Padding(8, 0, 4, 0) };
        openButton.Click += (_, _) => OpenSelectedClient();

        var disconnectButton = new Button { Text = "Disconnect", Width = 90, Margin = new Padding(4, 0, 4, 0) };
        disconnectButton.Click += (_, _) => DisconnectSelected();

        var removeButton = new Button { Text = "Remove", Width = 75, Margin = new Padding(4, 0, 4, 0) };
        removeButton.Click += (_, _) => RemoveSelected();

        var uninstallButton = new Button { Text = "Uninstall…", Width = 90, Margin = new Padding(4, 0, 4, 0) };
        uninstallButton.Click += (_, _) => UninstallSelected();

        var copyButton = new Button { Text = "Copy address", Width = 100, Margin = new Padding(4, 0, 4, 0) };
        copyButton.Click += (_, _) => CopySelectedAddress();

        var exportButton = new Button { Text = "Export CSV", Width = 90, Margin = new Padding(4, 0, 4, 0) };
        exportButton.Click += (_, _) => ExportClients();

        actions.Controls.AddRange(new Control[]
        {
            filterLabel, _filter, openButton, disconnectButton, removeButton, uninstallButton, copyButton, exportButton
        });
        _clientsPage.Controls.Add(actions);

        _clients.View = View.Details;
        _clients.FullRowSelect = true;
        _clients.GridLines = true;
        _clients.HideSelection = false;
        _clients.BorderStyle = BorderStyle.None;
        _clients.Dock = DockStyle.Fill;
        _clients.Columns.Add("Machine", 180);
        _clients.Columns.Add("User", 140);
        _clients.Columns.Add("Address", 170);
        _clients.Columns.Add("OS", 330);
        _clients.Columns.Add("Version", 70);
        _clients.Columns.Add("Admin", 55);
        _clients.Columns.Add("Connected", 110);
        _clients.DoubleClick += (_, _) => OpenSelectedClient();

        var clientMenu = new ContextMenuStrip();
        clientMenu.Items.Add("Open dashboard", null, (_, _) => OpenSelectedClient());
        clientMenu.Items.Add("Close dashboard tab", null, (_, _) => CloseSelectedDashboardTab());
        clientMenu.Items.Add("Copy address", null, (_, _) => CopySelectedAddress());
        clientMenu.Items.Add(new ToolStripSeparator());
        clientMenu.Items.Add("Disconnect", null, (_, _) => DisconnectSelected());
        clientMenu.Items.Add("Remove from list", null, (_, _) => RemoveSelected());
        clientMenu.Items.Add("Uninstall client from target…", null, (_, _) => UninstallSelected());
        _clients.ContextMenuStrip = clientMenu;

        var tabMenu = new ContextMenuStrip();
        tabMenu.Items.Add("Close tab", null, (_, _) => CloseTab(_tabs.SelectedTab));
        _tabs.ContextMenuStrip = tabMenu;
        _tabs.MouseDown += (_, eventArgs) =>
        {
            if (eventArgs.Button != MouseButtons.Middle)
            {
                return;
            }

            for (var index = 0; index < _tabs.TabCount; index++)
            {
                if (_tabs.GetTabRect(index).Contains(eventArgs.Location))
                {
                    CloseTab(_tabs.TabPages[index]);
                    break;
                }
            }
        };
    }

    private void AppendLog(string text)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(text));
            return;
        }

        if (_serverLog.TextLength > 200_000)
        {
            _serverLog.Clear();
        }

        _serverLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        _serverLog.ScrollToCaret();
    }

    private void ApplyFilter()
    {
        var text = _filter.Text.Trim();
        _clients.BeginUpdate();
        try
        {
            _clients.Items.Clear();
            foreach (var (_, item) in _clientEntries)
            {
                if (text.Length == 0
                    || item.Text.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || item.SubItems.Cast<ListViewItem.ListViewSubItem>()
                        .Any(subItem => subItem.Text.Contains(text, StringComparison.OrdinalIgnoreCase)))
                {
                    _clients.Items.Add(item);
                }
            }
        }
        finally
        {
            _clients.EndUpdate();
        }
    }

    private void UpdateClientCount() =>
        _clientCount.Text = _clientEntries.Count == 1 ? "1 client" : $"{_clientEntries.Count} clients";

    private void RefreshServerStatus()
    {
        if (_listener is null)
        {
            _serverStatus.Text = "Server stopped";
            _serverStatus.ForeColor = Theme.MutedText;
        }
        else
        {
            _serverStatus.Text = $"Listening on port {_port.Value}";
            _serverStatus.ForeColor = Theme.IsDark ? Color.LightGreen : Color.DarkGreen;
        }
    }

    private void OpenSettings()
    {
        using var dialog = new SettingsForm(_config, Certificates.Fingerprint(_certificate), _certificatePath);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var previousPort = _config.Port;
        var previousPsk = _config.Psk;
        var previousStartWithWindows = _config.StartWithWindows;

        _config.Port = dialog.Port;
        _config.Psk = dialog.Psk;
        _config.AutoStart = dialog.AutoStart;
        _config.OpenOnConnect = dialog.OpenOnConnect;
        _config.StartWithWindows = dialog.StartWithWindows;
        _config.Save();
        _port.Value = Math.Clamp(dialog.Port, 1, 65535);

        if (previousStartWithWindows != _config.StartWithWindows)
        {
            ApplyStartupShortcut(true);
        }

        var listenerNeedsRestart = _listener is not null
            && (dialog.RegenerateCertificate || dialog.Port != previousPort || dialog.Psk != previousPsk);

        if (dialog.RegenerateCertificate)
        {
            try
            {
                var renewed = Certificates.CreateSelfSigned();
                File.WriteAllBytes(_certificatePath, renewed.Export(X509ContentType.Pfx));
                _certificate.Dispose();
                _certificate = renewed;
                MessageBox.Show(
                    this,
                    "A new certificate was generated. Clients must update their pinned fingerprint.",
                    "Certificate renewed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "Could not renew certificate", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        if (listenerNeedsRestart)
        {
            StopServer();
            MessageBox.Show(this, "Settings changed: the server was stopped. Press Start to listen again.", "Settings applied", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private static bool PskMatches(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return true;
        }

        if (provided is null)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(provided));
    }

    private void ApplyStartupShortcut(bool showError)
    {
        try
        {
            ShortcutHelper.SetStartupShortcut("RemoteAdmin Server", _config.StartWithWindows, Application.ExecutablePath);
            AppendLog(_config.StartWithWindows
                ? "Startup shortcut installed in the Start menu Startup folder."
                : "Startup shortcut removed.");
        }
        catch (Exception exception)
        {
            if (showError)
            {
                MessageBox.Show(this, exception.Message, "Could not update startup shortcut", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                AppendLog("Startup shortcut error: " + exception.Message);
            }
        }
    }

    private void StartServer()
    {
        try
        {
            var psk = _config.Psk;
            var allowedClients = _config.AllowedClientFingerprints.ToArray();
            _listener = new AgentListener(
                _certificate,
                hello => PskMatches(psk, hello.Psk),
                allowedClients.Length == 0
                    ? null
                    : certificate =>
                    {
                        var fingerprint = Certificates.Fingerprint(certificate);
                        return allowedClients.Any(allowed =>
                            string.Equals(allowed, fingerprint, StringComparison.OrdinalIgnoreCase));
                    });
            _listener.AgentConnected += OnAgentConnected;
            _listener.Start((int)_port.Value);

            _config.Port = (int)_port.Value;
            _config.Save();

            _startButton.Enabled = false;
            _stopButton.Enabled = true;
            _port.Enabled = false;
            RefreshServerStatus();
            AppendLog($"Server listening on port {_port.Value}.");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Could not start server", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void StopServer()
    {
        var listener = _listener;
        _listener = null;
        if (listener is not null)
        {
            try
            {
                listener.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Listener already stopped.
            }
        }

        _startButton.Enabled = true;
        _stopButton.Enabled = false;
        _port.Enabled = true;
        RefreshServerStatus();
        AppendLog("Server stopped.");
    }

    private void OnAgentConnected(AgentConnection connection)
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

            var hello = connection.Hello!;
            var item = new ListViewItem(hello.Name) { Tag = connection };
            item.SubItems.Add(hello.User);
            item.SubItems.Add(connection.RemoteAddress);
            item.SubItems.Add(hello.Os);
            item.SubItems.Add(hello.Version);
            item.SubItems.Add(hello.Elevated ? "yes" : "");
            item.SubItems.Add(DateTime.Now.ToString("HH:mm:ss"));
            _clientEntries.Add((connection, item));
            ApplyFilter();
            UpdateClientCount();
            AppendLog($"{hello.Name} ({hello.User}) connected from {connection.RemoteAddress}.");

            connection.Closed += _ =>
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

                    item.SubItems[5].Text = "disconnected";
                    item.ForeColor = Color.Gray;
                    AppendLog($"{hello.Name} disconnected.");
                });
            };

            if (_config.OpenOnConnect)
            {
                OpenClientTab(connection);
            }
        });
    }

    private void OpenSelectedClient()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        OpenClientTab(connection);
    }

    private void OpenClientTab(AgentConnection connection)
    {
        foreach (TabPage page in _tabs.TabPages)
        {
            if (ReferenceEquals(page.Tag, connection))
            {
                _tabs.SelectedTab = page;
                return;
            }
        }

        var tab = new TabPage(connection.Hello?.Name ?? "Client") { Tag = connection };
        tab.Controls.Add(new ClientTab(connection) { Dock = DockStyle.Fill });
        _tabs.TabPages.Add(tab);
        _tabs.SelectedTab = tab;
    }

    private void CloseSelectedDashboardTab()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        foreach (TabPage page in _tabs.TabPages)
        {
            if (ReferenceEquals(page.Tag, connection))
            {
                CloseTab(page);
                return;
            }
        }
    }

    private void CopySelectedAddress()
    {
        if (_clients.SelectedItems.Count > 0 && _clients.SelectedItems[0].Tag is AgentConnection connection)
        {
            Clipboard.SetText(connection.RemoteAddress);
        }
    }

    private void ExportClients()
    {
        if (_clientEntries.Count == 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "remoteadmin-clients.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var lines = new List<string> { "Machine,User,Address,OS,Version,Admin,Connected" };
        lines.AddRange(_clientEntries.Select(entry =>
            string.Join(",", entry.Item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(subItem => Csv(subItem.Text)))));
        File.WriteAllLines(dialog.FileName, lines);
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private void DisconnectSelected()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        if (connection.IsClosed)
        {
            return;
        }

        if (MessageBox.Show(this, $"Disconnect {connection.Hello?.Name}?", "Disconnect", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        _ = connection.DisposeAsync();
    }

    private void RemoveSelected()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        var question = connection.IsClosed
            ? $"Remove {connection.Hello?.Name} from the list?"
            : $"Disconnect and remove {connection.Hello?.Name} from the list?";
        if (MessageBox.Show(this, question, "Remove client", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        if (!connection.IsClosed)
        {
            _ = connection.DisposeAsync();
        }

        _clientEntries.RemoveAll(entry => ReferenceEquals(entry.Connection, connection));
        ApplyFilter();
        UpdateClientCount();
    }

    private async void UninstallSelected()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        var name = connection.Hello?.Name ?? "client";
        if (MessageBox.Show(
                this,
                $"Uninstall the RemoteAdmin client from {name}?{Environment.NewLine}{Environment.NewLine}" +
                "The agent will be stopped, its autostart removed and its files deleted on the target machine.",
                "Uninstall client",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await connection.RequestAsync(Commands.SelfUninstall, timeout: TimeSpan.FromSeconds(10));
            AppendLog($"Uninstall requested on {name}.");
            _clientEntries.RemoveAll(entry => ReferenceEquals(entry.Connection, connection));
            ApplyFilter();
            UpdateClientCount();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Uninstall failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void CloseTab(TabPage? page)
    {
        if (page is null || page == _clientsPage)
        {
            return;
        }

        _tabs.TabPages.Remove(page);
        page.Dispose();
    }
}
