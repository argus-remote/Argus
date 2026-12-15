using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
    private readonly ComboBox _filterPresets = new();
    private readonly CheckBox _groupByTag = new();
    private readonly CheckBox _favoritesOnly = new();
    private readonly CheckBox _silent = new();
    private int _sortColumn = -1;
    private bool _sortAscending = true;
    private readonly PictureBox _thumbnail = new();
    private readonly Label _thumbnailStatus = new();
    private bool _thumbnailBusy;
    private readonly ToolStripStatusLabel _serverStatus = new("Server stopped");
    private readonly ToolStripStatusLabel _clientCount = new("0 clients");
    private readonly ToolStripStatusLabel _uptime = new("");
    private readonly ToolStripStatusLabel _connectionsToday = new("0 today");
    private readonly ServerConfig _config;
    private readonly string _certificatePath;
    private readonly List<(AgentConnection Connection, ListViewItem Item)> _clientEntries = new();
    private X509Certificate2 _certificate;
    private X509Certificate2? _clientAuthority;
    private AgentListener? _listener;
    private TcpListener? _honeypot;
    private NotifyIcon? _trayIcon;

    public MainForm()
    {
        Text = "RemoteAdmin Server";
        MinimumSize = new Size(1000, 600);
        Size = new Size(1280, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);

        _config = ServerConfig.Load();
        _tabs.Alignment = UiSettings.TabAlignment;
        _certificatePath = Path.Combine(AppContext.BaseDirectory, "server.pfx");
        _certificate = Certificates.LoadOrCreate(_certificatePath);
        if (_config.UseClientCa)
        {
            _clientAuthority = LoadOrCreateAuthority();
        }

        Theme.SetDark(_config.FollowSystemTheme ? Theme.IsSystemDark() : _config.DarkTheme);
        BuildUi();
        Theme.Apply(this);
        Localization.Translate(this);
        if (UiSettings.Compact)
        {
            UiSettings.ApplyCompact(this);
        }
        AppendLog($"Server certificate expires on {_certificate.NotAfter:yyyy-MM-dd}.");

        // Auto-lock after 10 idle minutes when a dashboard password is set.
        _idleTimer.Tick += (_, _) =>
        {
            if (_config.DashboardPasswordHash is not null
                && _lockOverlay is null
                && IdleTime() > TimeSpan.FromMinutes(AutoLockMinutes))
            {
                LockDashboard();
            }
        };
        _idleTimer.Start();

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

            var daysLeft = (_certificate.NotAfter - DateTime.Now).TotalDays;
            if (daysLeft < 30)
            {
                MessageBox.Show(
                    this,
                    $"The server certificate expires in {Math.Max(0, (int)daysLeft)} day(s). Regenerate it in Settings when you can update the clients.",
                    "Certificate expiring",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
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
    private TabPage CreateHomePage()
    {
        var page = new TabPage("Home");
        var title = new Label
        {
            Text = "Argus",
            Font = new Font("Segoe UI", 22f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(24, 20)
        };
        var subtitle = new Label
        {
            Text = "Self-hosted remote administration dashboard",
            AutoSize = true,
            Location = new Point(28, 68),
            Tag = "muted"
        };
        var status = new Label { AutoSize = true, Location = new Point(28, 110) };
        var clients = new Label { AutoSize = true, Location = new Point(28, 136) };
        var certificate = new Label { AutoSize = true, Location = new Point(28, 162) };

        var buttons = new FlowLayoutPanel { Location = new Point(24, 204), Size = new Size(620, 120), WrapContents = true };
        var start = new Button { Text = "Start server", Width = 110 };
        start.Click += (_, _) => StartServer();
        var stop = new Button { Text = "Stop server", Width = 110 };
        stop.Click += (_, _) => StopServer();
        var settings = new Button { Text = "Settings…", Width = 110 };
        settings.Click += (_, _) => OpenSettings();
        var build = new Button { Text = "Build client…", Width = 110 };
        build.Click += (_, _) => OpenClientBuilder();
        var palette = new Button { Text = "Command palette", Width = 130 };
        palette.Click += (_, _) => ShowCommandPalette();
        buttons.Controls.AddRange(new Control[] { start, stop, settings, build, palette });

        void RefreshHome()
        {
            status.Text = _listener is null ? "Server: stopped" : $"Server: listening on port {_port.Value}";
            clients.Text = $"{_clientEntries.Count} client(s) connected · {CountTodayConnections()} connection(s) today";
            certificate.Text = $"Certificate expires: {_certificate.NotAfter:yyyy-MM-dd}";
        }

        page.Enter += (_, _) => RefreshHome();
        RefreshHome();
        page.Controls.AddRange(new Control[] { title, subtitle, status, clients, certificate, buttons });
        return page;
    }

    private void ShowTrayIcon()
    {
        if (_trayIcon is null)
        {
            _trayIcon = new NotifyIcon
            {
                Text = "RemoteAdmin Server",
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application
            };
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
        _tabs.TabPages.Add(CreateHomePage());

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

        var upnpButton = new Button { Text = "UPnP port", AutoSize = true };
        upnpButton.Click += (_, _) => OpenPortUpnp();

        var buildClientButton = new Button { Text = "🛠  Build client…", AutoSize = true };
        buildClientButton.Click += (_, _) => OpenClientBuilder();

        _themeButton.Text = "🌓  Theme";
        _themeButton.AutoSize = true;
        _themeButton.Click += (_, _) => ToggleTheme();

        var menuButton = new Button { Text = "☰", Width = 30 };
        var quickMenu = new ContextMenuStrip();
        quickMenu.Items.Add("Toggle theme", null, (_, _) => ToggleTheme());
        var muteItem = new ToolStripMenuItem("Mute notifications") { CheckOnClick = true, Checked = _config.SilentNotifications };
        muteItem.CheckedChanged += (_, _) => _silent.Checked = muteItem.Checked;
        quickMenu.Items.Add(muteItem);
        var readOnlyItem = new ToolStripMenuItem("Read-only mode") { CheckOnClick = true, Checked = _config.ReadOnly };
        readOnlyItem.CheckedChanged += (_, _) =>
        {
            _config.ReadOnly = readOnlyItem.Checked;
            RoleContext.ReadOnly = readOnlyItem.Checked;
            _config.Save();
            AppendLog(readOnlyItem.Checked ? "Read-only mode enabled." : "Administrator mode enabled.");
        };
        quickMenu.Items.Add(readOnlyItem);
        var languageMenu = new ToolStripMenuItem("Language");
        languageMenu.DropDownItems.Add("English", null, (_, _) => SetLanguage("en"));
        languageMenu.DropDownItems.Add("Français", null, (_, _) => SetLanguage("fr"));
        quickMenu.Items.Add(languageMenu);
        quickMenu.Items.Add(new ToolStripSeparator());
        quickMenu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        menuButton.Click += (_, _) => quickMenu.Show(menuButton, new Point(0, menuButton.Height));

        toolbar.Controls.AddRange(new Control[]
        {
            portLabel, _port, _startButton, _stopButton, _settingsButton, buildClientButton, _themeButton, menuButton, upnpButton
        });
        Controls.Add(toolbar);

        var statusStrip = new StatusStrip();
        statusStrip.Items.AddRange(new ToolStripItem[]
        {
            _serverStatus,
            new ToolStripStatusLabel { Spring = true },
            _uptime,
            _connectionsToday,
            _clientCount
        });
        Controls.Add(statusStrip);

        var uptimeTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        uptimeTimer.Tick += (_, _) =>
        {
            var uptime = DateTime.Now - Process.GetCurrentProcess().StartTime;
            _uptime.Text = $"up {uptime.Days}d {uptime.Hours:00}:{uptime.Minutes:00}";
        };
        uptimeTimer.Start();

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
        _filter.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                RememberFilter(_filter.Text);
            }
        };

        _filterPresets.Width = 160;
        _filterPresets.DropDownStyle = ComboBoxStyle.DropDownList;
        _filterPresets.SelectedIndexChanged += (_, _) =>
        {
            if (_filterPresets.SelectedItem is string preset)
            {
                _filter.Text = preset;
                ApplyFilter();
            }
        };
        LoadFilterPresets();

        _groupByTag.Text = "Group by tag";
        _groupByTag.AutoSize = true;
        _groupByTag.Padding = new Padding(8, 6, 0, 0);
        _groupByTag.CheckedChanged += (_, _) => ApplyFilter();

        _favoritesOnly.Text = "★";
        _favoritesOnly.AutoSize = true;
        _favoritesOnly.Padding = new Padding(8, 6, 0, 0);
        _favoritesOnly.CheckedChanged += (_, _) => ApplyFilter();

        _silent.Text = "Mute";
        _silent.AutoSize = true;
        _silent.Padding = new Padding(8, 6, 0, 0);
        _silent.Checked = _config.SilentNotifications;
        _silent.CheckedChanged += (_, _) =>
        {
            _config.SilentNotifications = _silent.Checked;
            _config.Save();
        };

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

        var exportLogButton = new Button { Text = "Export log", Width = 90, Margin = new Padding(4, 0, 4, 0) };
        exportLogButton.Click += (_, _) => ExportServerLog();

        actions.Controls.AddRange(new Control[]
        {
            filterLabel, _filter, _filterPresets, _groupByTag, _favoritesOnly, _silent, openButton, disconnectButton, removeButton, uninstallButton, copyButton, exportButton, exportLogButton
        });
        _clientsPage.Controls.Add(actions);

        KeyPreview = true;
        KeyDown += (_, eventArgs) =>
        {
            var key = eventArgs.KeyData;
            if (key == ShortcutStore.Get("refresh"))
            {
                ApplyFilter();
                eventArgs.Handled = true;
            }
            else if (key == ShortcutStore.Get("filter"))
            {
                _filter.Focus();
                _filter.SelectAll();
                eventArgs.Handled = true;
            }
            else if (key == ShortcutStore.Get("lock"))
            {
                LockDashboard();
                eventArgs.Handled = true;
            }
            else if (key == ShortcutStore.Get("help"))
            {
                ShowShortcuts();
                eventArgs.Handled = true;
            }
            else if (key == ShortcutStore.Get("palette"))
            {
                ShowCommandPalette();
                eventArgs.Handled = true;
            }
            else if (key == ShortcutStore.Get("clearFilter") && _filter.Focused)
            {
                _filter.Clear();
                ApplyFilter();
                eventArgs.Handled = true;
            }
        };

        _clients.View = View.Details;
        _clients.FullRowSelect = true;
        _clients.GridLines = true;
        _clients.HideSelection = false;
        _clients.ShowItemToolTips = true;
        _clients.BorderStyle = BorderStyle.None;
        _clients.Dock = DockStyle.Fill;
        _clients.Columns.Add("Machine", 180);
        _clients.Columns.Add("User", 140);
        _clients.Columns.Add("Address", 170);
        _clients.Columns.Add("OS", 330);
        _clients.Columns.Add("Version", 70);
        _clients.Columns.Add("Admin", 55);
        _clients.Columns.Add("Connected", 110);
        _clients.Columns.Add("Tag", 70);
        _clients.Columns.Add("Note", 140);
        _clients.DoubleClick += (_, _) => OpenSelectedClient();
        _clients.ColumnClick += (_, eventArgs) =>
        {
            if (_sortColumn == eventArgs.Column)
            {
                _sortAscending = !_sortAscending;
            }
            else
            {
                _sortColumn = eventArgs.Column;
                _sortAscending = true;
            }

            ApplyFilter();
        };

        var clientMenu = new ContextMenuStrip();
        clientMenu.Items.Add("Open dashboard", null, (_, _) => OpenSelectedClient());
        clientMenu.Items.Add("Close dashboard tab", null, (_, _) => CloseSelectedDashboardTab());
        clientMenu.Items.Add("Copy address", null, (_, _) => CopySelectedAddress());
        clientMenu.Items.Add(new ToolStripSeparator());
        clientMenu.Items.Add("Disconnect", null, (_, _) => DisconnectSelected());
        clientMenu.Items.Add("Remove from list", null, (_, _) => RemoveSelected());
        clientMenu.Items.Add("Uninstall client from target…", null, (_, _) => UninstallSelected());
        clientMenu.Items.Add("Update agent…", null, (_, _) => _ = UpdateSelectedAgentAsync());
        clientMenu.Items.Add("Edit tag / note…", null, (_, _) => EditSelectedMeta());
        clientMenu.Items.Add("Revoke certificate", null, (_, _) => RevokeSelectedCertificate());
        _clients.ContextMenuStrip = clientMenu;
        _clients.SelectedIndexChanged += (_, _) => _ = RefreshThumbnailAsync();

        var thumbnailPanel = new Panel { Dock = DockStyle.Bottom, Height = 150 };
        _thumbnail.Dock = DockStyle.Fill;
        _thumbnail.SizeMode = PictureBoxSizeMode.Zoom;
        _thumbnail.BackColor = Color.Black;
        _thumbnailStatus.Dock = DockStyle.Bottom;
        _thumbnailStatus.Height = 20;
        _thumbnailStatus.TextAlign = ContentAlignment.MiddleLeft;
        _thumbnailStatus.Padding = new Padding(6, 0, 0, 0);
        _thumbnailStatus.Tag = "muted";
        thumbnailPanel.Controls.Add(_thumbnail);
        thumbnailPanel.Controls.Add(_thumbnailStatus);
        _clientsPage.Controls.Add(thumbnailPanel);

        var tabMenu = new ContextMenuStrip();
        tabMenu.Items.Add("Pin tab", null, (_, _) => PinTab(_tabs.SelectedTab));
        tabMenu.Items.Add("Move left", null, (_, _) => MoveTab(_tabs.SelectedTab, -1));
        tabMenu.Items.Add("Move right", null, (_, _) => MoveTab(_tabs.SelectedTab, 1));
        tabMenu.Items.Add(new ToolStripSeparator());
        tabMenu.Items.Add("Detach tab", null, (_, _) => DetachTab(_tabs.SelectedTab));
        tabMenu.Items.Add("Duplicate tab", null, (_, _) => DuplicateTab(_tabs.SelectedTab));
        tabMenu.Items.Add(new ToolStripSeparator());
        tabMenu.Items.Add("Close tab", null, (_, _) => CloseTab(_tabs.SelectedTab));
        _tabs.ContextMenuStrip = tabMenu;
        _tabs.KeyDown += (_, eventArgs) =>
        {
            if (!eventArgs.Control || !eventArgs.Shift)
            {
                return;
            }

            if (eventArgs.KeyCode == Keys.Left)
            {
                MoveTab(_tabs.SelectedTab, -1);
                eventArgs.Handled = true;
            }
            else if (eventArgs.KeyCode == Keys.Right)
            {
                MoveTab(_tabs.SelectedTab, 1);
                eventArgs.Handled = true;
            }
        };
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

        // Never write a secret to the log, even by accident.
        if (_config.Psk is { Length: > 0 } psk)
        {
            text = text.Replace(psk, "***", StringComparison.Ordinal);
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
            var entries = _groupByTag.Checked
                ? _clientEntries
                    .OrderBy(entry => ClientMetaStore.Get(entry.Connection.Hello?.Name ?? "").Tag, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.Item.Text, StringComparer.OrdinalIgnoreCase)
                : (IEnumerable<(AgentConnection Connection, ListViewItem Item)>)_clientEntries;
            if (_sortColumn >= 0)
            {
                string? ValueOf(ListViewItem item) => _sortColumn == 0
                    ? item.Text
                    : _sortColumn < item.SubItems.Count ? item.SubItems[_sortColumn].Text : null;
                entries = _sortAscending
                    ? entries.OrderBy(entry => ValueOf(entry.Item), StringComparer.OrdinalIgnoreCase)
                    : entries.OrderByDescending(entry => ValueOf(entry.Item), StringComparer.OrdinalIgnoreCase);
            }
            foreach (var (connection, item) in entries)
            {
                if (_favoritesOnly.Checked
                    && !ClientMetaStore.Get(connection.Hello?.Name ?? "").Favorite)
                {
                    continue;
                }

                if (MatchesFilter(item, connection, text))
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

    private void LoadFilterPresets()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "filters.txt");
            if (!File.Exists(path))
            {
                return;
            }

            foreach (var line in File.ReadAllLines(path).Where(line => line.Trim().Length > 0).Distinct())
            {
                _filterPresets.Items.Add(line.Trim());
            }
        }
        catch
        {
            // Presets are best effort.
        }
    }

    private void RememberFilter(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (!_filterPresets.Items.Contains(text))
        {
            _filterPresets.Items.Add(text);
        }

        try
        {
            File.WriteAllLines(
                Path.Combine(AppContext.BaseDirectory, "filters.txt"),
                _filterPresets.Items.Cast<object>().Select(item => item.ToString() ?? ""));
        }
        catch
        {
            // Presets are best effort.
        }
    }

    /// <summary>
    /// Filter text, with optional operators: tag:web, admin:yes, fav:yes.
    /// Plain words match any column.
    /// </summary>
    private static bool MatchesFilter(ListViewItem item, AgentConnection connection, string text)
    {
        if (text.Length == 0)
        {
            return true;
        }

        var meta = ClientMetaStore.Get(connection.Hello?.Name ?? "");
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
            {
                if (!meta.Tag.Contains(token[4..], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else if (token.StartsWith("admin:", StringComparison.OrdinalIgnoreCase))
            {
                if ((connection.Hello?.Elevated == true) != token[6..].Equals("yes", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else if (token.StartsWith("fav:", StringComparison.OrdinalIgnoreCase))
            {
                if (meta.Favorite != token[4..].Equals("yes", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else if (!item.Text.Contains(token, StringComparison.OrdinalIgnoreCase)
                     && !item.SubItems.Cast<ListViewItem.ListViewSubItem>()
                         .Any(subItem => subItem.Text.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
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
            var days = (_certificate.NotAfter - DateTime.Now).TotalDays;
            if (days < 30)
            {
                _serverStatus.Text += $" - certificate expires in {Math.Max(0, (int)days)} day(s)";
                _serverStatus.ForeColor = Color.OrangeRed;
            }
        }
    }

    private void OpenPortUpnp()
    {
        try
        {
            var natType = Type.GetTypeFromProgID("HNetCfg.NATUPnP")
                          ?? throw new InvalidOperationException("UPnP is not available on this machine.");
            dynamic nat = Activator.CreateInstance(natType)!;
            dynamic? mappings = nat.StaticPortMappingCollection;
            if (mappings is null)
            {
                throw new InvalidOperationException(
                    "UPnP is not enabled on the router (or not supported). Open the port manually in the box settings.");
            }

            var port = (int)_port.Value;
            var local = System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName())
                            .FirstOrDefault(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        ?? throw new InvalidOperationException("No local IPv4 address found.");
            mappings.Add(port, "TCP", port, local.ToString(), true, "RemoteAdmin Server");
            AppendLog($"UPnP: external port {port} mapped to {local}:{port}.");
            AuditLog.Write("upnp.open", $"{port} -> {local}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "UPnP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
        var previousClients = _config.AllowedClientFingerprints.ToArray();
        var previousUseCa = _config.UseClientCa;
        var previousHttpPort = _config.HttpPort;
        var previousHoneypotPort = _config.HoneypotPort;
        var previousRevoked = _config.RevokedClientFingerprints.ToArray();

        _config.Port = dialog.Port;
        _config.HttpPort = dialog.HttpPort;
        _config.HoneypotPort = dialog.HoneypotPort;
        var previousLanguage = _config.Language;
        _config.Language = dialog.Language;
        _config.AccentColor = dialog.AccentColor;
        _config.FollowSystemTheme = dialog.FollowSystemTheme;
        _config.Tls13Only = dialog.Tls13Only;
        _config.CompactUi = dialog.CompactUi;
        UiSettings.Compact = _config.CompactUi;
        _config.TabPosition = dialog.TabPosition;
        _config.SyslogServer = dialog.SyslogServer;
        UiSettings.TabAlignment = (TabAlignment)_config.TabPosition;
        _tabs.Alignment = UiSettings.TabAlignment;
        AuditLog.SyslogServer = _config.SyslogServer;
        _config.Psk = dialog.Psk;
        _config.AutoStart = dialog.AutoStart;
        _config.OpenOnConnect = dialog.OpenOnConnect;
        _config.StartWithWindows = dialog.StartWithWindows;
        _config.StrictVersions = dialog.StrictVersions;
        _config.ReadOnly = dialog.ReadOnly;
        RoleContext.ReadOnly = _config.ReadOnly;
        _config.UseClientCa = dialog.UseClientCa;
        if (_config.UseClientCa && _clientAuthority is null)
        {
            _clientAuthority = LoadOrCreateAuthority();
        }

        _config.AllowedClientFingerprints = dialog.AllowedClientFingerprints.ToList();
        _config.RevokedClientFingerprints = dialog.RevokedClientFingerprints.ToList();
        _config.DashboardPasswordHash = dialog.DashboardPasswordHash;
        _config.DashboardTotpSecret = dialog.DashboardTotpSecret;
        _config.TotpBackupCodeHashes = dialog.TotpBackupCodeHashes;
        _config.TemporaryAccessCodeHash = dialog.TemporaryAccessCodeHash;
        _config.Save();
        AuditLog.Write(
            "settings.change",
            $"port {previousPort}->{_config.Port}, http {previousHttpPort}->{_config.HttpPort}, psk changed={previousPsk != _config.Psk}, clients changed={!previousClients.SequenceEqual(_config.AllowedClientFingerprints)}");
        _port.Value = Math.Clamp(dialog.Port, 1, 65535);

        if (previousStartWithWindows != _config.StartWithWindows)
        {
            ApplyStartupShortcut(true);
        }

        var listenerNeedsRestart = _listener is not null
            && (dialog.RegenerateCertificate
                || dialog.Port != previousPort
                || dialog.HttpPort != previousHttpPort
                || dialog.HoneypotPort != previousHoneypotPort
                || dialog.Psk != previousPsk
                || previousUseCa != _config.UseClientCa
                || !previousRevoked.SequenceEqual(_config.RevokedClientFingerprints, StringComparer.OrdinalIgnoreCase)
                || !previousClients.SequenceEqual(_config.AllowedClientFingerprints, StringComparer.OrdinalIgnoreCase));

        if (dialog.RegenerateCertificate)
        {
            _config.CertificateHistory.Add($"{DateTime.Now:yyyy-MM-dd HH:mm} {Certificates.Fingerprint(_certificate)}");
            if (_config.CertificateHistory.Count > 20)
            {
                _config.CertificateHistory.RemoveAt(0);
            }

            _config.Save();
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

        if (!string.Equals(previousLanguage, _config.Language, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Language change applies after restarting the dashboard.", "Language", MessageBoxButtons.OK, MessageBoxIcon.Information);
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

        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        try
        {
            return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
        }
        finally
        {
            // Do not leave the secret in memory longer than needed.
            CryptographicOperations.ZeroMemory(expectedBytes);
            CryptographicOperations.ZeroMemory(providedBytes);
        }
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

    /// <summary>Remembers hello nonces for a few minutes so a captured Hello cannot be replayed.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> SeenNonces = new();

    private static bool AcceptNonce(string nonce)
    {
        if (string.IsNullOrEmpty(nonce))
        {
            return true; // older agents do not send one
        }

        var now = Environment.TickCount64;
        foreach (var entry in SeenNonces)
        {
            if (now - entry.Value > 600_000)
            {
                SeenNonces.TryRemove(entry.Key, out _);
            }
        }

        return SeenNonces.TryAdd(nonce, now);
    }

    private static string ClientAuthorityPath => Path.Combine(AppContext.BaseDirectory, "client-ca.pfx");

    /// <summary>Loads the internal client CA, creating it on first use.</summary>
    private static X509Certificate2 LoadOrCreateAuthority()
    {
        if (File.Exists(ClientAuthorityPath))
        {
            return new X509Certificate2(ClientAuthorityPath, (string?)null, X509KeyStorageFlags.Exportable);
        }

        var authority = Certificates.CreateCertificateAuthority();
        File.WriteAllBytes(ClientAuthorityPath, authority.Export(X509ContentType.Pfx));
        return authority;
    }

    /// <summary>Decoy port: any connection is logged (and audited), nothing is answered.</summary>
    private void StartHoneypot(int port)
    {
        if (port <= 0)
        {
            return;
        }

        try
        {
            _honeypot = new TcpListener(IPAddress.Any, port);
            _honeypot.Start();
            _ = Task.Run(() => HoneypotLoopAsync(_honeypot));
            AppendLog($"Honeypot listening on port {port}.");
        }
        catch (Exception exception)
        {
            AppendLog("Honeypot unavailable: " + exception.Message);
        }
    }

    private async Task HoneypotLoopAsync(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync();
            }
            catch
            {
                break;
            }

            try
            {
                var address = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
                AppendLog($"⚠ Honeypot hit from {address}.");
                AuditLog.Write("honeypot", address);
            }
            catch
            {
                // Ignore and close.
            }
            finally
            {
                client.Close();
            }
        }
    }

    private void StartServer()
    {
        try
        {
            var allowedClients = _config.AllowedClientFingerprints.ToArray();
            var revokedClients = _config.RevokedClientFingerprints.ToArray();
            var authority = _clientAuthority;
            Func<X509Certificate2, bool>? clientValidator = null;
            if (authority is not null || allowedClients.Length > 0)
            {
                clientValidator = certificate =>
                {
                    if (certificate.NotAfter < DateTime.Now)
                    {
                        AppendLog($"Client certificate expired on {certificate.NotAfter:yyyy-MM-dd} - rejected.");
                        return false;
                    }

                    var fingerprint = Certificates.Fingerprint(certificate);
                    if (revokedClients.Any(revoked =>
                            string.Equals(revoked, fingerprint, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }

                    if (authority is not null && Certificates.ChainsTo(certificate, authority))
                    {
                        return true;
                    }

                    if (allowedClients.Length == 0)
                    {
                        return false;
                    }

                    return allowedClients.Any(allowed =>
                        string.Equals(allowed, fingerprint, StringComparison.OrdinalIgnoreCase));
                };
            }

            _listener = new AgentListener(
                _certificate,
                hello =>
                {
                    if (_config.StrictVersions && !string.Equals(hello.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase))
                    {
                        AppendLog($"Agent {hello.Name} rejected: version {hello.Version} (expected {Versions.Agent}).");
                        return false;
                    }

                    if (!AcceptNonce(hello.Nonce))
                    {
                        AppendLog($"Agent {hello.Name} rejected: replayed nonce.");
                        return false;
                    }

                    return PskMatches(_config.Psk, hello.Psk);
                },
                clientValidator);
            _listener.AgentConnected += OnAgentConnected;
            _listener.Tls13Only = _config.Tls13Only;
            _listener.HandshakeFailed += message =>
            {
                AppendLog(message);
                AuditLog.Write("agent.handshakeFailed", message);
            };
            _listener.Start((int)_port.Value);
            StartHoneypot(_config.HoneypotPort);
            if (_config.HttpPort > 0)
            {
                try
                {
                    _listener.StartWebSocket(_config.HttpPort);
                    AppendLog($"WebSocket (HTTP) listener on port {_config.HttpPort}.");
                }
                catch (Exception exception)
                {
                    AppendLog($"WebSocket listener unavailable: {exception.Message}");
                }
            }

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
        _honeypot?.Stop();
        _honeypot = null;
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
            if (!string.Equals(hello.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase))
            {
                item.ToolTipText = $"Agent version {hello.Version} (latest {Versions.Agent})";
            }
            else
            {
                item.ToolTipText = hello.Elevated ? "Elevated agent" : "Standard agent";
            }

            item.ToolTipText += hello.Verified ? " - binary verified" : " - BINARY NOT VERIFIED";
            item.SubItems.Add(hello.User);
            item.SubItems.Add(connection.RemoteAddress);
            item.SubItems.Add(hello.Os);
            item.SubItems.Add(hello.Version);
            item.SubItems.Add(hello.Elevated ? "yes" : "");
            item.SubItems.Add(DateTime.Now.ToString("HH:mm:ss"));
            var meta = ClientMetaStore.Get(hello.Name);
            item.Text = ClientPrefix(meta, hello) + hello.Name;
            item.SubItems.Add(meta.Tag);
            item.SubItems.Add(meta.Note);
            if (ClientMetaForm.ParseColor(meta.Color) is { } metaColor)
            {
                item.ForeColor = metaColor;
            }
            _clientEntries.Add((connection, item));
            ApplyFilter();
            UpdateClientCount();
            AppendLog($"{hello.Name} ({hello.User}) connected from {connection.RemoteAddress}.");
            if (KnownAddressStore.Add(hello.Name, connection.RemoteAddress))
            {
                var known = KnownAddressStore.Get(hello.Name).Where(address => !string.Equals(address, connection.RemoteAddress, StringComparison.OrdinalIgnoreCase));
                AppendLog($"⚠ {hello.Name} connected from a NEW address: {connection.RemoteAddress} (previously: {string.Join(", ", known)}).");
                Notify("New connection address", $"{hello.Name}: {connection.RemoteAddress}", ToolTipIcon.Warning);
            }

            AuditLog.Write("agent.connect", $"{hello.Name} ({hello.User}) from {connection.RemoteAddress}");
            _connectionsToday.Text = $"{CountTodayConnections()} today";
            _ = CheckDiskAlertsAsync(connection, hello.Name);
            if (_trayIcon is not null)
            {
                Notify("Client connected", $"{hello.Name} ({hello.User}) is online.", ToolTipIcon.Info);
            }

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

                    item.SubItems[6].Text = "disconnected";
                    item.ForeColor = Color.Gray;
                    AppendLog($"{hello.Name} disconnected.");
                    AuditLog.Write("agent.disconnect", hello.Name);
                    if (_trayIcon is not null)
                    {
                        Notify("Client disconnected", hello.Name, ToolTipIcon.Warning);
                    }
                });
            };

            if (_config.OpenOnConnect)
            {
                OpenClientTab(connection);
            }
        });
    }

    /// <summary>Captures one small screen frame for the selected client, unless a dashboard tab is open for it.</summary>
    private async Task RefreshThumbnailAsync()
    {
        if (_thumbnailBusy)
        {
            return;
        }

        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection || connection.IsClosed)
        {
            SetThumbnail(null, "");
            return;
        }

        if (_tabs.TabPages.Cast<TabPage>().Any(page => ReferenceEquals(page.Tag, connection)))
        {
            SetThumbnail(null, "Dashboard tab open for this client - close it to see a preview.");
            return;
        }

        _thumbnailBusy = true;
        try
        {
            var frame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnBinary(int channel, byte[] data)
            {
                if (channel == Commands.ScreenChannel && data.Length > 0)
                {
                    frame.TrySetResult(data);
                }
            }

            connection.BinaryReceived += OnBinary;
            try
            {
                await connection.RequestAsync(
                    Commands.ScreenStart,
                    new { monitor = 0, maxWidth = 640, quality = 30, fps = 1 },
                    TimeSpan.FromSeconds(10));
                var jpeg = await frame.Task.WaitAsync(TimeSpan.FromSeconds(10));
                using var stream = new MemoryStream(jpeg);
                var image = Image.FromStream(stream);
                if (_clients.SelectedItems.Count > 0 && ReferenceEquals(_clients.SelectedItems[0].Tag, connection))
                {
                    SetThumbnail(image, $"{connection.Hello?.Name} - live preview");
                }
                else
                {
                    image.Dispose();
                }
            }
            finally
            {
                connection.BinaryReceived -= OnBinary;
                try
                {
                    await connection.RequestAsync(Commands.ScreenStop, null, TimeSpan.FromSeconds(3));
                }
                catch
                {
                    // The connection may have gone.
                }
            }
        }
        catch (Exception exception)
        {
            SetThumbnail(null, "Preview unavailable: " + exception.Message);
        }
        finally
        {
            _thumbnailBusy = false;
        }
    }

    private void SetThumbnail(Image? image, string status)
    {
        var previous = _thumbnail.Image;
        _thumbnail.Image = image;
        previous?.Dispose();
        _thumbnailStatus.Text = status;
    }

    /// <summary>Captures one small screen frame from the agent (screen stream started then stopped).</summary>
    private static async Task<Image?> CaptureThumbnailAsync(AgentConnection connection, int maxWidth = 640, int quality = 30)
    {
        if (connection.IsClosed)
        {
            return null;
        }

        var frame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnBinary(int channel, byte[] data)
        {
            if (channel == Commands.ScreenChannel && data.Length > 0)
            {
                frame.TrySetResult(data);
            }
        }

        connection.BinaryReceived += OnBinary;
        try
        {
            await connection.RequestAsync(
                Commands.ScreenStart,
                new { monitor = 0, maxWidth, quality, fps = 1 },
                TimeSpan.FromSeconds(10));
            var jpeg = await frame.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var stream = new MemoryStream(jpeg);
            return Image.FromStream(stream);
        }
        finally
        {
            connection.BinaryReceived -= OnBinary;
            try
            {
                await connection.RequestAsync(Commands.ScreenStop, null, TimeSpan.FromSeconds(3));
            }
            catch
            {
                // The connection may have gone.
            }
        }
    }

    /// <summary>Window with one live-capture tile per connected client.</summary>
    private void ShowScreensWall()
    {
        var layout = LoadWallLayout();
        var wall = new Form
        {
            Text = "Screens",
            Size = new Size(layout.Width, layout.Height),
            StartPosition = FormStartPosition.CenterScreen,
            MinimumSize = new Size(400, 300)
        };
        wall.FormClosing += (_, _) => SaveWallLayout(wall.Width, wall.Height);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        var refresh = new Button { Text = "Refresh all", Width = 120 };
        var interval = new NumericUpDown { Minimum = 5, Maximum = 600, Value = 30, Width = 60 };
        bar.Controls.Add(refresh);
        bar.Controls.Add(new Label { Text = "Auto refresh (s)", AutoSize = true, Padding = new Padding(8, 7, 4, 0) });
        bar.Controls.Add(interval);
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(6)
        };

        var tiles = new List<(AgentConnection Connection, PictureBox Picture)>();
        foreach (var (connection, _) in _clientEntries)
        {
            var tile = new Panel { Size = new Size(210, 150), Margin = new Padding(4) };
            var picture = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Black
            };
            var label = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 20,
                Text = connection.Hello?.Name ?? "client"
            };
            tile.Controls.Add(picture);
            tile.Controls.Add(label);
            var tileConnection = connection;
            void OpenTile(object? sender, EventArgs args)
            {
                wall.Close();
                OpenClientTab(tileConnection);
            }

            tile.Cursor = Cursors.Hand;
            tile.Click += OpenTile;
            picture.Click += OpenTile;
            label.Click += OpenTile;
            panel.Controls.Add(tile);
            tiles.Add((connection, picture));
        }

        refresh.Click += async (_, _) =>
        {
            refresh.Enabled = false;
            try
            {
                foreach (var (connection, picture) in tiles)
                {
                    if (connection.IsClosed
                        || _tabs.TabPages.Cast<TabPage>().Any(page => ReferenceEquals(page.Tag, connection)))
                    {
                        continue;
                    }

                    try
                    {
                        var image = await CaptureThumbnailAsync(connection, 320, 25);
                        if (image is not null && !wall.IsDisposed)
                        {
                            var previous = picture.Image;
                            picture.Image = image;
                            previous?.Dispose();
                        }
                        else
                        {
                            image?.Dispose();
                        }
                    }
                    catch
                    {
                        // Skip a client that cannot be captured.
                    }
                }
            }
            finally
            {
                refresh.Enabled = true;
            }
        };

        wall.Controls.Add(panel);
        wall.Controls.Add(bar);

        var timer = new System.Windows.Forms.Timer { Interval = (int)interval.Value * 1000 };
        timer.Tick += (_, _) => refresh.PerformClick();
        interval.ValueChanged += (_, _) => timer.Interval = (int)interval.Value * 1000;
        wall.FormClosing += (_, _) => timer.Stop();
        timer.Start();
        wall.Show(this);
        refresh.PerformClick();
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

        var lines = new List<string> { "Machine,User,Address,OS,Version,Admin,Connected,Tag,Note,SentBytes,ReceivedBytes" };
        lines.AddRange(_clientEntries.Select(entry =>
        {
            var connection = entry.Item.Tag as AgentConnection;
            var columns = entry.Item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(subItem => Csv(subItem.Text));
            return string.Join(",", columns) + $",{connection?.BytesSent ?? 0},{connection?.BytesReceived ?? 0}";
        }));
        File.WriteAllLines(dialog.FileName, lines);
    }

    private void ExportServerLog()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Text file|*.txt|Log file|*.log",
            FileName = $"remoteadmin-{DateTime.Now:yyyyMMdd-HHmmss}.log"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        File.WriteAllText(dialog.FileName, _serverLog.Text);
        AppendLog($"Activity log exported to {Path.GetFileName(dialog.FileName)}.");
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
        if (RoleContext.ReadOnly)
        {
            MessageBox.Show(this, "Read-only mode: uninstall is blocked.", "Read-only", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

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
            AuditLog.Write("agent.uninstall", name);
            Notify("Sensitive action", $"Uninstall requested on {name}", ToolTipIcon.Warning);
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

    private void EditSelectedMeta()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        var name = connection.Hello?.Name ?? "client";
        var meta = ClientMetaStore.Get(name);
        using var dialog = new ClientMetaForm(name, meta.Tag, meta.Note, meta.Color, meta.Favorite, meta.DiskAlertPercent);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ClientMetaStore.Set(name, new ClientMeta
        {
            Tag = dialog.TagText,
            Note = dialog.Note,
            Color = dialog.Color,
            Favorite = dialog.Favorite,
            DiskAlertPercent = dialog.DiskAlertPercent,
            Annotation = meta.Annotation
        });
        var item = _clients.SelectedItems[0];
        item.SubItems[7].Text = dialog.TagText;
        item.SubItems[8].Text = dialog.Note;
        item.ForeColor = ClientMetaForm.ParseColor(dialog.Color) ?? _clients.ForeColor;
        item.Text = ClientPrefix(ClientMetaStore.Get(name), connection.Hello) + name;
        ApplyFilter();
    }

    private void OpenClientBuilder()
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
            },
            _config.UseClientCa ? _clientAuthority : null);
        builder.ShowDialog(this);
    }

    private void SetLanguage(string language)
    {
        _config.Language = language;
        _config.Save();
        MessageBox.Show(
            this,
            "Language change applies after restarting the dashboard.",
            "Language",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ToggleTheme()    {
        Theme.Toggle();
        _config.DarkTheme = Theme.IsDark;
        _config.Save();
        Theme.Apply(this);
        RefreshServerStatus();
    }

    private void ShowCommandPalette()
    {
        var actions = new List<(string Label, Action Run)>
        {
            ("Open selected client", OpenSelectedClient),
            ("Disconnect selected client", DisconnectSelected),
            ("Remove selected client", RemoveSelected),
            ("Uninstall client from target", UninstallSelected),
            ("Edit tag / note", EditSelectedMeta),
            ("Copy client address", CopySelectedAddress),
            ("Top clients by traffic", ShowTopTraffic),
            ("Screens wall", ShowScreensWall),
            ("Export clients (CSV)", ExportClients),
            ("Export activity log", ExportServerLog),
            ("Server settings", OpenSettings),
            ("Open audit log", OpenAuditLog),
            ("View audit log…", ShowAuditLog),
            ("Verify audit log", VerifyAuditLog),
            ("Export audit log (encrypted + signed)…", ExportAuditLog),
            ("Export audit as CSV…", ExportAuditCsv),
            ("Toggle theme", ToggleTheme),
            ("Keyboard shortcuts", ShowShortcuts),
            ("Edit shortcuts…", EditShortcuts),
            ("Security compliance report", ShowComplianceReport),
            ("Today's summary", ShowTodaySummary),
            ("Verify a file signature…", VerifyFileSignature),
            ("Lock dashboard", LockDashboard),
            ("Export settings…", ExportSettings),
            ("Import settings…", ImportSettings),
            ("Save UI profile…", SaveUiProfile),
            ("Load UI profile…", LoadUiProfile),
            ("Restore settings backup", RestoreSettingsBackup),
            ("Start server", StartServer),
            ("Stop server", StopServer),
            ("Build client", OpenClientBuilder)
        };

        using var palette = new CommandPaletteForm(actions);
        if (palette.ShowDialog(this) == DialogResult.OK && palette.SelectedAction is { } action)
        {
            action();
        }
    }

    private void PinTab(TabPage? page)
    {
        if (page is null || page == _clientsPage)
        {
            return;
        }

        var index = _tabs.TabPages.IndexOf(page);
        if (index <= 1)
        {
            return;
        }

        _tabs.TabPages.Remove(page);
        _tabs.TabPages.Insert(1, page);
        _tabs.SelectedTab = page;
    }

    private void MoveTab(TabPage? page, int direction)
    {
        if (page is null || page == _clientsPage)
        {
            return;
        }

        var index = _tabs.TabPages.IndexOf(page);
        var newIndex = Math.Clamp(index + direction, 1, _tabs.TabCount - 1);
        if (newIndex == index)
        {
            return;
        }

        _tabs.TabPages.Remove(page);
        _tabs.TabPages.Insert(newIndex, page);
        _tabs.SelectedTab = page;
    }

    private void EditShortcuts()
    {
        using var dialog = new ShortcutForm();
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            ShortcutStore.Update(dialog.Result);
        }
    }

    private void ShowShortcuts()    {
        MessageBox.Show(
            this,
            "F5                 refresh the client list\r\n" +
            "Ctrl+F             focus the filter\r\n" +
            "Esc                clear the filter\r\n" +
            "Ctrl+K             command palette\r\n" +
            "Ctrl+Shift+← / →   reorder dashboard tabs\r\n" +
            "Ctrl+wheel         zoom the remote desktop\r\n" +
            "Ctrl+C / Ctrl+V    clipboard exchange (desktop, when enabled)\r\n" +
            "Ctrl+F             search the shell output\r\n" +
            "Space (PTT)        push-to-talk key (configurable)",
            "Keyboard shortcuts",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ExportSettings()
    {
        using var dialog = new SaveFileDialog { Filter = "JSON file|*.json", FileName = "argus-server-settings.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        File.Copy(Path.Combine(AppContext.BaseDirectory, "server.json"), dialog.FileName, true);
        AppendLog($"Settings exported to {Path.GetFileName(dialog.FileName)}.");
    }

    private void ImportSettings()
    {
        using var dialog = new OpenFileDialog { Filter = "JSON file|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                "Replace server.json with this file? The dashboard must be restarted to apply it.",
                "Import settings",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        File.Copy(dialog.FileName, Path.Combine(AppContext.BaseDirectory, "server.json"), true);
        AppendLog("Settings imported - restart the dashboard to apply them.");
    }

    private static string UiProfilesDirectory => Path.Combine(AppContext.BaseDirectory, "ui-profiles");

    private void SaveUiProfile()
    {
        var name = PromptForm.Show(this, "Save UI profile", "Profile name:");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(UiProfilesDirectory);
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "server.json"),
                Path.Combine(UiProfilesDirectory, name.Trim() + ".json"),
                true);
            AppendLog($"UI profile saved: {name.Trim()}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "UI profile", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LoadUiProfile()
    {
        var names = Directory.Exists(UiProfilesDirectory)
            ? Directory.GetFiles(UiProfilesDirectory, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToArray()
            : Array.Empty<string>();
        if (names.Length == 0)
        {
            MessageBox.Show(this, "No saved UI profile.", "UI profile", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var name = PromptForm.Show(this, "Load UI profile", $"Profile ({string.Join(", ", names)}):", names[0]);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var path = Path.Combine(UiProfilesDirectory, name.Trim() + ".json");
        if (!File.Exists(path))
        {
            MessageBox.Show(this, $"Profile '{name}' not found.", "UI profile", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (MessageBox.Show(
                this,
                "Replace server.json with this profile? Restart the dashboard to apply it.",
                "UI profile",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        File.Copy(path, Path.Combine(AppContext.BaseDirectory, "server.json"), true);
        AppendLog("UI profile loaded - restart the dashboard to apply it.");
    }

    private void RestoreSettingsBackup()    {
        var backup = Path.Combine(AppContext.BaseDirectory, "server.json.bak");
        if (!File.Exists(backup))
        {
            MessageBox.Show(this, "No backup yet (it is written on every settings save).", "Restore", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(
                this,
                "Restore server.json from the last backup? The dashboard must be restarted to apply it.",
                "Restore settings",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        File.Copy(backup, Path.Combine(AppContext.BaseDirectory, "server.json"), true);
        AppendLog("Settings restored from the backup - restart the dashboard to apply them.");
    }

    /// <summary>Quick security posture summary of the current settings.</summary>
    /// <summary>Counts today's audit entries per action.</summary>
    private void ShowTodaySummary()
    {
        try
        {
            var today = DateTime.UtcNow.Date;
            var rows = File.Exists(AuditLog.FilePath)
                ? File.ReadLines(AuditLog.FilePath)
                    .Select(line => line.Split('\t'))
                    .Where(parts => parts.Length >= 2
                                    && DateTimeOffset.TryParse(parts[0], out var time)
                                    && time.UtcDateTime.Date == today)
                    .GroupBy(parts => parts[1])
                    .OrderByDescending(group => group.Count())
                    .Select(group => new[] { group.Key, group.Count().ToString() })
                    .ToArray()
                : Array.Empty<string[]>();
            using var dialog = new TextListForm("Today's activity", new[] { "Action", "Count" }, rows);
            dialog.ShowDialog(this);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Summary", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowComplianceReport()
    {
        var lines = new List<string>
        {
            _config.Psk is { Length: > 0 } ? "[OK]  Pre-shared key set" : "[!]   No PSK",
            _config.AllowedClientFingerprints.Count > 0 || _config.UseClientCa
                ? "[OK]  Client certificates required"
                : "[!]   No client certificate check",
            _config.DashboardPasswordHash is not null ? "[OK]  Dashboard password set" : "[!]   No dashboard password",
            _config.DashboardTotpSecret is not null ? "[OK]  2FA enabled" : "[!]   2FA disabled",
            _config.StrictVersions ? "[OK]  Strict agent versions" : "[i]   Agent versions not enforced",
            _config.ReadOnly ? "[i]   Role: read-only" : "[i]   Role: administrator",
            _config.HoneypotPort > 0 ? $"[OK]  Honeypot on port {_config.HoneypotPort}" : "[i]   Honeypot disabled",
            _config.HttpPort > 0 ? $"[i]   WebSocket listener on port {_config.HttpPort}" : "[i]   WebSocket listener off",
            $"[i]   Revoked certificates: {_config.RevokedClientFingerprints.Count}",
            $"[i]   Server certificate expires: {_certificate.NotAfter:yyyy-MM-dd}"
        };

        MessageBox.Show(this, string.Join(Environment.NewLine, lines), "Security compliance", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private Panel? _lockOverlay;
    private readonly System.Windows.Forms.Timer _idleTimer = new() { Interval = 30_000 };
    private const int AutoLockMinutes = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Time since the last keyboard/mouse input on this machine.</summary>
    private static TimeSpan IdleTime()
    {
        var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info)
            ? TimeSpan.FromMilliseconds(Environment.TickCount64 - info.dwTime)
            : TimeSpan.Zero;
    }

    /// <summary>Locks the dashboard behind the password without closing it (Ctrl+L).</summary>
    private void LockDashboard()
    {
        if (_config.DashboardPasswordHash is null)
        {
            MessageBox.Show(this, "Set a dashboard password first.", "Lock", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_lockOverlay is not null)
        {
            return;
        }

        var overlay = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
        var title = new Label
        {
            Text = "🔒 Dashboard locked",
            Font = new Font("Segoe UI", 18f),
            AutoSize = true,
            ForeColor = Theme.TextColor
        };
        var input = new TextBox { UseSystemPasswordChar = true, Width = 260 };
        var unlock = new Button { Text = "Unlock", Width = 80 };

        void TryUnlock()
        {
            if (ServerConfig.HashPassword(input.Text) == _config.DashboardPasswordHash)
            {
                Controls.Remove(overlay);
                overlay.Dispose();
                _lockOverlay = null;
            }
            else
            {
                input.Clear();
                title.Text = "🔒 Wrong password";
                input.Focus();
            }
        }

        unlock.Click += (_, _) => TryUnlock();
        input.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                TryUnlock();
            }
        };

        var center = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        center.Controls.AddRange(new Control[] { title, input, unlock });
        overlay.Controls.Add(center);
        overlay.Layout += (_, _) =>
        {
            center.Location = new Point(
                Math.Max(0, (overlay.Width - center.Width) / 2),
                Math.Max(0, (overlay.Height - center.Height) / 2));
        };
        Controls.Add(overlay);
        overlay.BringToFront();
        _lockOverlay = overlay;
        input.Focus();
    }

    private void VerifyFileSignature()
    {
        using var dialog = new OpenFileDialog { Title = "File to verify" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            using var certificate = X509Certificate.CreateFromSignedFile(dialog.FileName);
            using var certificate2 = new X509Certificate2(certificate);
            using var chain = new X509Chain();
            var valid = chain.Build(certificate2);
            MessageBox.Show(
                this,
                $"File: {Path.GetFileName(dialog.FileName)}{Environment.NewLine}" +
                $"Signer: {certificate2.Subject}{Environment.NewLine}" +
                $"Issuer: {certificate2.Issuer}{Environment.NewLine}" +
                $"Expires: {certificate2.NotAfter:yyyy-MM-dd}{Environment.NewLine}" +
                $"Chain valid: {(valid ? "yes" : "no")}",
                "Signature",
                MessageBoxButtons.OK,
                valid ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                "Not signed or unreadable:" + Environment.NewLine + exception.Message,
                "Signature",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ExportAuditCsv()
    {
        if (!File.Exists(AuditLog.FilePath))
        {
            MessageBox.Show(this, "No audit entry yet.", "Audit", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = $"argus-audit-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { "Time,Action,Details,Hash" };
        lines.AddRange(File.ReadLines(AuditLog.FilePath).Select(line =>
        {
            var parts = line.Split('\t');
            return parts.Length >= 5
                ? string.Join(",", new[] { parts[0], parts[1], parts[2], parts[4] }.Select(Quote))
                : Quote(line);
        }));
        File.WriteAllLines(dialog.FileName, lines);
        AppendLog($"Audit exported as CSV: {Path.GetFileName(dialog.FileName)}");
    }

    private void ShowAuditLog()
    {
        try
        {
            if (!File.Exists(AuditLog.FilePath))
            {
                MessageBox.Show(this, "No audit entry yet.", "Audit", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var rows = File.ReadLines(AuditLog.FilePath)
                .Reverse()
                .Take(500)
                .Select(line =>
                {
                    var parts = line.Split('\t');
                    return parts.Length >= 3
                        ? new[] { parts[0], parts[1], parts[2] }
                        : new[] { line, "", "" };
                })
                .ToArray();
            using var dialog = new TextListForm("Audit log (last 500 entries)", new[] { "Time", "Action", "Details" }, rows);
            dialog.ShowDialog(this);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Audit", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void VerifyAuditLog()
    {
        var (ok, message) = AuditLog.Verify();
        MessageBox.Show(this, message, "Audit log", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void ShowTopTraffic()
    {
        var rows = _clientEntries
            .OrderByDescending(entry => entry.Connection.BytesSent + entry.Connection.BytesReceived)
            .Select(entry => new[]
            {
                entry.Connection.Hello?.Name ?? "?",
                FormatSizeStatic(entry.Connection.BytesSent),
                FormatSizeStatic(entry.Connection.BytesReceived),
                FormatSizeStatic(entry.Connection.BytesSent + entry.Connection.BytesReceived)
            })
            .ToArray();
        using var dialog = new TextListForm("Top clients by traffic", new[] { "Client", "Sent", "Received", "Total" }, rows);
        dialog.ShowDialog(this);
    }

    private static string FormatSizeStatic(long bytes)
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

    private void OpenAuditLog()
    {
        Process.Start(new ProcessStartInfo(AuditLog.FilePath) { UseShellExecute = true });
    }

    /// <summary>Exports audit.log DPAPI-encrypted (current user) with an RSA-SHA256 signature from server.pfx.</summary>
    private void ExportAuditLog()
    {
        if (!File.Exists(AuditLog.FilePath))
        {
            MessageBox.Show(this, "No audit entry yet.", "Audit", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "Audit export|*.audit",
            FileName = $"argus-audit-{DateTime.Now:yyyyMMdd-HHmmss}.audit"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var encrypted = System.Security.Cryptography.ProtectedData.Protect(
                File.ReadAllBytes(AuditLog.FilePath),
                null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            File.WriteAllBytes(dialog.FileName, encrypted);

            using var rsa = _certificate.GetRSAPrivateKey()
                            ?? throw new InvalidOperationException("The server certificate has no RSA private key.");
            var signature = rsa.SignData(encrypted, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            File.WriteAllText(dialog.FileName + ".sig", Convert.ToHexString(signature));
            AppendLog($"Audit log exported (encrypted + signed): {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Audit export", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task UpdateSelectedAgentAsync()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Filter = "Agent executable|RemoteAdmin.Client.exe;*.exe",
            Title = "New agent executable"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var name = connection.Hello?.Name ?? "client";
        if (RoleContext.ReadOnly)
        {
            MessageBox.Show(this, "Read-only mode: agent update is blocked.", "Read-only", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(
                this,
                $"Replace the agent on {name} with {Path.GetFileName(dialog.FileName)}?\n\nThe agent restarts with the new version (the old exe is kept as *.previous).",
                "Update agent",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            string hash;
            await using (var hashStream = File.OpenRead(dialog.FileName))
            {
                hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(hashStream));
            }

            var channel = connection.AllocateChannel();
            await connection.RequestAsync(
                Commands.SelfUpdate,
                new { channel, size = new FileInfo(dialog.FileName).Length, hash },
                TimeSpan.FromSeconds(30));
            await using var stream = File.OpenRead(dialog.FileName);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                await connection.SendBinaryAsync(channel, buffer.AsMemory(0, read));
            }

            await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
            AuditLog.Write("agent.update", name);
            Notify("Sensitive action", $"Agent update sent to {name}", ToolTipIcon.Warning);
            AppendLog($"Agent update sent to {name}.");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Update failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Number of agent connections recorded today in the audit log.</summary>
    private static int CountTodayConnections()
    {
        try
        {
            if (!File.Exists(AuditLog.FilePath))
            {
                return 0;
            }

            var today = DateTime.UtcNow.Date;
            return File.ReadLines(AuditLog.FilePath).Count(line =>
            {
                var parts = line.Split('\t');
                return parts.Length > 1
                       && parts[1] == "agent.connect"
                       && DateTimeOffset.TryParse(parts[0], out var time)
                       && time.UtcDateTime.Date == today;
            });
        }
        catch
        {
            return 0;
        }
    }

    private static string ClientPrefix(ClientMeta meta, ClientHello? hello)
    {
        var prefix = meta.Favorite ? "★ " : "";
        if (hello is not null && !string.Equals(hello.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase))
        {
            prefix += "⚠ ";
        }

        return prefix;
    }

    /// <summary>Balloon notification unless silent mode is on.</summary>
    private void Notify(string title, string text, ToolTipIcon icon)
    {
        if (_silent.Checked)
        {
            return;
        }

        _trayIcon?.ShowBalloonTip(3000, title, text, icon);
        try
        {
            System.Media.SystemSounds.Asterisk.Play();
        }
        catch
        {
            // Sound is optional.
        }
    }

    /// <summary>Warns (log + tray balloon) when a drive of the client has less than 10 % free space.</summary>
    private async Task CheckDiskAlertsAsync(AgentConnection connection, string name)
    {
        try
        {
            var response = await connection.RequestAsync(Commands.FileDrives, null, TimeSpan.FromSeconds(10));
            var drives = response.As<DriveListDto>();
            if (drives is null)
            {
                return;
            }

            var threshold = ClientMetaStore.Get(name).DiskAlertPercent;
            if (threshold <= 0)
            {
                return;
            }

            foreach (var drive in drives.Drives)
            {
                if (drive.TotalBytes <= 0)
                {
                    continue;
                }

                var freePercent = drive.FreeBytes * 100.0 / drive.TotalBytes;
                if (freePercent >= threshold)
                {
                    continue;
                }

                var gigabytes = drive.FreeBytes / (1024.0 * 1024 * 1024);
                AppendLog($"⚠ {name}: low disk space on {drive.Name} ({freePercent:0}% free, {gigabytes:0.0} GB).");
                Notify("Low disk space", $"{name} - {drive.Name}: {freePercent:0}% free", ToolTipIcon.Warning);
            }
        }
        catch
        {
            // The alert check is best effort.
        }
    }

    private sealed class WallLayout
    {
        public int Width { get; set; } = 1000;

        public int Height { get; set; } = 700;
    }

    private static string WallLayoutPath => Path.Combine(AppContext.BaseDirectory, "wall-layout.json");

    private static WallLayout LoadWallLayout()
    {
        try
        {
            if (File.Exists(WallLayoutPath))
            {
                return System.Text.Json.JsonSerializer.Deserialize<WallLayout>(File.ReadAllText(WallLayoutPath)) ?? new WallLayout();
            }
        }
        catch
        {
            // Defaults.
        }

        return new WallLayout();
    }

    private static void SaveWallLayout(int width, int height)
    {
        try
        {
            File.WriteAllText(
                WallLayoutPath,
                System.Text.Json.JsonSerializer.Serialize(new WallLayout { Width = width, Height = height }));
        }
        catch
        {
            // Best effort.
        }
    }

    private void RevokeSelectedCertificate()
    {
        if (_clients.SelectedItems.Count == 0
            || _clients.SelectedItems[0].Tag is not AgentConnection connection
            || string.IsNullOrEmpty(connection.Hello?.CertificateFingerprint))
        {
            MessageBox.Show(this, "This client did not present a certificate fingerprint.", "Revoke", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var name = connection.Hello!.Name;
        var fingerprint = connection.Hello.CertificateFingerprint;
        if (MessageBox.Show(
                this,
                $"Revoke the certificate of {name}?\n\n{fingerprint}\n\nIt will be rejected on its next connection.",
                "Revoke certificate",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        if (!_config.RevokedClientFingerprints.Contains(fingerprint, StringComparer.OrdinalIgnoreCase))
        {
            _config.RevokedClientFingerprints.Add(fingerprint);
            _config.Save();
        }

        AuditLog.Write("agent.revoke", $"{name} {fingerprint}");
        Notify("Sensitive action", $"Certificate revoked for {name}", ToolTipIcon.Warning);
        AppendLog($"Certificate revoked for {name} (applies to its next connection).");
        if (!connection.IsClosed)
        {
            _ = connection.DisposeAsync();
            AppendLog($"Active connection to {name} closed.");
        }
    }

    /// <summary>Moves the selected dashboard tab into its own window (no reattach).</summary>
    private void DetachTab(TabPage? page)
    {
        if (page is null || page == _clientsPage || page.Controls.Count == 0)
        {
            return;
        }

        var content = page.Controls[0];
        page.Controls.Remove(content);
        var form = new Form
        {
            Text = page.Text,
            Size = new Size(1100, 700),
            StartPosition = FormStartPosition.CenterScreen
        };
        content.Dock = DockStyle.Fill;
        form.Controls.Add(content);
        _tabs.TabPages.Remove(page);
        page.Dispose();
        form.Show();
    }

    /// <summary>
    /// Opens a second dashboard tab for the same client. Each tab has its own shell,
    /// file browser and desktop view, so this is also a way to run several shells at once.
    /// </summary>
    private void DuplicateTab(TabPage? page)
    {
        if (page is null || page == _clientsPage || page.Tag is not AgentConnection connection)
        {
            return;
        }

        var tab = new TabPage(page.Text + " (2)") { Tag = connection };
        tab.Controls.Add(new ClientTab(connection) { Dock = DockStyle.Fill });
        _tabs.TabPages.Add(tab);
        _tabs.SelectedTab = tab;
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
