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
    private readonly Label _filterHint = new();
    private readonly ComboBox _filterPresets = new();
    private readonly CheckBox _groupByTag = new();
    private readonly CheckBox _groupByOs = new();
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
    private readonly System.Windows.Forms.Timer _replicaTimer = new();
    private readonly System.Windows.Forms.Timer _auditTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _connectionsPerAgent = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AgentConnection> _closedTabs = new();
    private readonly Dictionary<string, long> _lastDiskAlerts = new();
    private bool _demoMode;
    private readonly HashSet<string> _sessionClients = new(LoadSessionClients(), StringComparer.OrdinalIgnoreCase);
    private X509Certificate2 _certificate;
    private X509Certificate2? _clientAuthority;
    private AgentListener? _listener;
    private WebDashboard? _webDashboard;
    private LanDiscoveryResponder? _discoveryResponder;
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
        TelegramNotifier.BotToken = _config.TelegramBotToken;
        TelegramNotifier.ChatId = _config.TelegramChatId;
        S3Uploader.Endpoint = _config.S3Endpoint;
        S3Uploader.Region = string.IsNullOrWhiteSpace(_config.S3Region) ? "us-east-1" : _config.S3Region;
        S3Uploader.Bucket = _config.S3Bucket;
        S3Uploader.AccessKey = _config.S3AccessKey;
        S3Uploader.SecretKey = _config.S3SecretKey;
        StateReplicator.TargetFolder = _config.ReplicaFolder;
        if (StateReplicator.IsConfigured)
        {
            _replicaTimer.Interval = Math.Clamp(_config.ReplicaIntervalSeconds, 30, 86_400) * 1000;
            _replicaTimer.Tick += (_, _) => ReplicateState(quiet: true);
            _replicaTimer.Start();
        }
        _tabs.Alignment = UiSettings.TabAlignment;
        _certificatePath = Path.Combine(AppContext.BaseDirectory, "server.pfx");
        _certificate = Certificates.LoadOrCreate(_certificatePath);
        if (_config.UseClientCa)
        {
            _clientAuthority = LoadOrCreateAuthority();
        }

        Theme.SetDark(_config.FollowSystemTheme ? Theme.IsSystemDark() : _config.DarkTheme);
        BuildUi();
        ClientTab.PeersProvider = () => _tabs.TabPages.Cast<TabPage>()
            .SelectMany(page => page.Controls.OfType<ClientTab>())
            .Select(tab => tab.Connection)
            .ToArray();
        Theme.Apply(this);
        Localization.Translate(this);
        if (UiSettings.Compact)
        {
            UiSettings.ApplyCompact(this);
        }

        if (UiSettings.Touch)
        {
            UiSettings.ApplyTouch(this);
        }
        AppendLog($"Server certificate expires on {_certificate.NotAfter:yyyy-MM-dd}.");

        // A broken audit chain means the log was edited outside the server: say so loudly.
        var (auditOk, auditMessage) = AuditLog.Verify();
        if (!auditOk)
        {
            AppendLog($"WARNING: audit log verification failed - {auditMessage}");
        }

        AuditLog.ApplyRetention(_config.AuditRetentionDays);
        if (_config.AuditRotateMb > 0)
        {
            AuditLog.RotateBytes = _config.AuditRotateMb * 1024L * 1024;
        }
        _auditTimer.Tick += (_, _) =>
        {
            var (ok, message) = AuditLog.Verify();
            if (!ok)
            {
                AppendLog($"WARNING: audit log verification failed - {message}");
                _auditTimer.Stop();
            }
        };
        _auditTimer.Start();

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

        // Periodic disk-threshold check for every connected agent (10 minutes, max one alert per drive per hour).
        var diskAlertTimer = new System.Windows.Forms.Timer { Interval = 600_000 };
        diskAlertTimer.Tick += (_, _) =>
        {
            foreach (var (connection, _) in _clientEntries.ToArray())
            {
                if (!connection.IsClosed)
                {
                    _ = CheckDiskAlertsAsync(connection, connection.Hello?.Name ?? "client");
                }
            }
        };
        diskAlertTimer.Start();

        // Lock the dashboard when the workstation locks or the RDP session disconnects.
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        FormClosed += (_, _) => Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;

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
        var touchItem = new ToolStripMenuItem("Touch mode (tablet)") { CheckOnClick = true, Checked = UiSettings.Touch };
        touchItem.CheckedChanged += (_, _) =>
        {
            _config.TouchMode = touchItem.Checked;
            _config.Save();
            UiSettings.Touch = touchItem.Checked;
            if (touchItem.Checked)
            {
                UiSettings.ApplyTouch(this);
            }

            AppendLog(touchItem.Checked
                ? "Touch mode enabled (restart for the full effect)."
                : "Touch mode disabled (restart to restore the layout).");
        };
        quickMenu.Items.Add(touchItem);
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
        quickMenu.Items.Add("Multi-agent shell…", null, (_, _) => OpenMultiAgentShell());
        var languageMenu = new ToolStripMenuItem("Language");
        languageMenu.DropDownItems.Add("English", null, (_, _) => SetLanguage("en"));
        languageMenu.DropDownItems.Add("Français", null, (_, _) => SetLanguage("fr"));
        quickMenu.Items.Add(languageMenu);

        // Live tab placement (top / bottom / left / right), remembered in server.json.
        var tabPosition = new ToolStripMenuItem("Tab position");
        var tabPositionItems = new List<ToolStripMenuItem>();
        foreach (var (name, alignment) in new[]
                 {
                     ("Top", TabAlignment.Top),
                     ("Bottom", TabAlignment.Bottom),
                     ("Left", TabAlignment.Left),
                     ("Right", TabAlignment.Right)
                 })
        {
            var item = new ToolStripMenuItem(name) { Checked = _tabs.Alignment == alignment };
            item.Click += (_, _) =>
            {
                _tabs.Alignment = alignment;
                UiSettings.TabAlignment = alignment;
                _config.TabPosition = (int)alignment;
                _config.Save();
                foreach (var other in tabPositionItems)
                {
                    other.Checked = false;
                }

                item.Checked = true;
            };
            tabPositionItems.Add(item);
            tabPosition.DropDownItems.Add(item);
        }

        quickMenu.Items.Add(tabPosition);
        var demoMode = new ToolStripMenuItem("Demo mode (fake clients)") { CheckOnClick = true };
        demoMode.CheckedChanged += (_, _) =>
        {
            _demoMode = demoMode.Checked;
            ApplyFilter();
        };
        quickMenu.Items.Add(demoMode);
        quickMenu.Items.Add(new ToolStripSeparator());
        quickMenu.Items.Add("Save window screenshot…", null, (_, _) => SaveWindowScreenshot());
        quickMenu.Items.Add("Recently seen clients…", null, (_, _) => ShowRecentlySeen());
        quickMenu.Items.Add("Agent versions…", null, (_, _) => ShowAgentVersions());
        quickMenu.Items.Add("Fleet inventory…", null, (_, _) => ShowFleetInventory());
        quickMenu.Items.Add("Bandwidth per agent…", null, (_, _) => ShowBandwidthReport());
        quickMenu.Items.Add("Incident report…", null, (_, _) => ShowIncidentReport());
        quickMenu.Items.Add("Agent update journal…", null, (_, _) => ShowUpdateJournal());
        quickMenu.Items.Add("Compare selected agent…", null, (_, _) => ShowConfigurationComparison());
        quickMenu.Items.Add("Compliance report…", null, (_, _) => SaveComplianceReport());
        quickMenu.Items.Add("Fleet report (Excel)…", null, (_, _) => SaveFleetReport());
        quickMenu.Items.Add("Update outdated agents…", null, (_, _) => _ = UpdateOutdatedAgentsAsync());
        quickMenu.Items.Add("Operator statistics…", null, (_, _) => ShowOperatorStatistics());
        quickMenu.Items.Add("Export fleet report (Excel)…", null, (_, _) => ExportFleetReport());
        quickMenu.Items.Add("Prune agent data…", null, (_, _) => PruneAgentData());
        quickMenu.Items.Add("Replicate state now (HA)…", null, (_, _) => ReplicateState());
        quickMenu.Items.Add("Help assistant…", null, (_, _) => new HelpAssistantForm().ShowDialog(this));
        quickMenu.Items.Add("Guided tour…", null, (_, _) =>
        {
            var firstTab = _tabs.TabPages.Cast<TabPage>()
                .SelectMany(page => page.Controls.OfType<ClientTab>())
                .FirstOrDefault();
            using var tour = new GuidedTourForm(firstTab, OpenClientBuilder);
            tour.ShowDialog(this);
        });
        quickMenu.Items.Add("Import known addresses…", null, (_, _) => ImportKnownAddresses());
        quickMenu.Items.Add("Prune cached data…", null, (_, _) => PruneCachedData());
        quickMenu.Items.Add("Secrets inventory…", null, (_, _) => ShowSecretsInventory());
        quickMenu.Items.Add("Documentation…", null, (_, _) => ShowDocumentation());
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
        _filter.PlaceholderText = "tag:web, online:yes, or « windows hors ligne »…";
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
        _filterPresets.DropDownStyle = ComboBoxStyle.DropDownList;        _filterPresets.SelectedIndexChanged += (_, _) =>
        {
            if (_filterPresets.SelectedItem is string preset)
            {
                _filter.Text = preset;
                ApplyFilter();
            }
        };
        _filterHint.AutoSize = true;
        _filterHint.Padding = new Padding(4, 6, 0, 0);
        _filterHint.ForeColor = Theme.MutedText;
        LoadFilterPresets();

        _groupByTag.Text = "Group by tag";
        _groupByTag.AutoSize = true;
        _groupByTag.Padding = new Padding(8, 6, 0, 0);
        _groupByTag.CheckedChanged += (_, _) =>
        {
            if (_groupByTag.Checked)
            {
                _groupByOs.Checked = false;
            }

            ApplyFilter();
        };

        _groupByOs.Text = "Group by OS";
        _groupByOs.AutoSize = true;
        _groupByOs.Padding = new Padding(8, 6, 0, 0);
        _groupByOs.CheckedChanged += (_, _) =>
        {
            if (_groupByOs.Checked)
            {
                _groupByTag.Checked = false;
            }

            ApplyFilter();
        };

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
            filterLabel, _filter, _filterHint, _filterPresets, _groupByTag, _groupByOs, _favoritesOnly, _silent, openButton, disconnectButton, removeButton, uninstallButton, copyButton, exportButton, exportLogButton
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
        _clients.MultiSelect = true;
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
        _clients.Columns.Add("Ping", 60);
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
        clientMenu.Items.Add("Open in a new tab (multi-operator)…", null, (_, _) => OpenSelectedClientInNewTab());
        clientMenu.Items.Add("Open in a new window (same session)…", null, (_, _) => OpenSelectedClientInNewWindow());
        clientMenu.Items.Add("Close dashboard tab", null, (_, _) => CloseSelectedDashboardTab());
        clientMenu.Items.Add("Copy address", null, (_, _) => CopySelectedAddress());
        clientMenu.Items.Add(new ToolStripSeparator());
        clientMenu.Items.Add("Disconnect", null, (_, _) => DisconnectSelected());
        clientMenu.Items.Add("Remove from list", null, (_, _) => RemoveSelected());
        clientMenu.Items.Add("Uninstall client from target…", null, (_, _) => UninstallSelected());
        clientMenu.Items.Add("Update agent…", null, (_, _) => _ = UpdateSelectedAgentAsync());
        clientMenu.Items.Add("Edit tag / note…", null, (_, _) => EditSelectedMeta());
        clientMenu.Items.Add("Revoke certificate", null, (_, _) => RevokeSelectedCertificate());
        clientMenu.Items.Add("Copy to another agent…", null, (_, _) => _ = CopyBetweenAgentsAsync());
        clientMenu.Items.Add("Move agent to server…", null, (_, _) => _ = MoveSelectedAgentAsync());
        clientMenu.Items.Add("Run command on selected agents…", null, (_, _) => _ = RunOnSelectedAgentsAsync());
        clientMenu.Items.Add("Compare two clients…", null, (_, _) => _ = CompareSelectedClientsAsync());
        clientMenu.Items.Add("Merge duplicate rows", null, (_, _) => MergeDuplicateRows());
        clientMenu.Items.Add("Client tree (tag → OS)…", null, (_, _) => ShowClientTree());
        clientMenu.Items.Add("Fleet inventory & alerts…", null, (_, _) => _ = ShowFleetInventoryAsync());
        clientMenu.Items.Add("Agent versions (heat map)…", null, (_, _) => ShowAgentVersionHeatMap());
        clientMenu.Items.Add("Audit history…", null, (_, _) => ShowAuditHistory());
        clientMenu.Items.Add("Traffic report…", null, (_, _) => ShowTrafficReport());
        clientMenu.Items.Add("Incidents report…", null, (_, _) => ShowIncidentsReport());
        var muteClientItem = new ToolStripMenuItem("Mute notifications for this client") { CheckOnClick = true };
        clientMenu.Opening += (_, _) =>
        {
            muteClientItem.Checked = _clients.SelectedItems.Count > 0
                               && _clients.SelectedItems[0].Tag is AgentConnection selectedConnection
                               && ClientMetaStore.Get(selectedConnection.Hello?.Name ?? "").MuteNotifications;
        };
        muteClientItem.Click += (_, _) =>
        {
            if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection selectedConnection)
            {
                return;
            }

            var name = selectedConnection.Hello?.Name ?? "";
            var meta = ClientMetaStore.Get(name);
            meta.MuteNotifications = muteClientItem.Checked;
            ClientMetaStore.Set(name, meta);
        };
        clientMenu.Items.Add(muteClientItem);
        clientMenu.Items.Add(new ToolStripSeparator());
        clientMenu.Items.Add("Import clients CSV…", null, (_, _) => ImportClientsCsv());
        clientMenu.Items.Add("Columns…", null, (_, _) => ChooseClientColumns());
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
        tabMenu.Items.Add("Close other tabs", null, (_, _) => CloseOtherTabs(_tabs.SelectedTab));
        tabMenu.Items.Add("Reopen closed tab", null, (_, _) => ReopenClosedTab());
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
        var query = NaturalQuery.Translate(text);
        _filterHint.Text = query == text ? "" : $"→ {query}";
        _clients.BeginUpdate();
        try
        {
            _clients.Items.Clear();
            _clients.Groups.Clear();
            _clients.ShowGroups = _groupByTag.Checked || _groupByOs.Checked;
            IEnumerable<(AgentConnection Connection, ListViewItem Item)> entries = _clientEntries;
            if (_groupByOs.Checked)
            {
                entries = entries
                    .OrderBy(entry => entry.Connection.Hello?.Os ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.Item.Text, StringComparer.OrdinalIgnoreCase);
            }
            else if (_groupByTag.Checked)
            {
                entries = entries
                    .OrderBy(entry => ClientMetaStore.Get(entry.Connection.Hello?.Name ?? "").Tag, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.Item.Text, StringComparer.OrdinalIgnoreCase);
            }
            if (_sortColumn >= 0)
            {
                string? ValueOf(ListViewItem item) => _sortColumn == 0
                    ? item.Text
                    : _sortColumn < item.SubItems.Count ? item.SubItems[_sortColumn].Text : null;
                entries = _sortAscending
                    ? entries.OrderBy(entry => ValueOf(entry.Item), StringComparer.OrdinalIgnoreCase)
                    : entries.OrderByDescending(entry => ValueOf(entry.Item), StringComparer.OrdinalIgnoreCase);
            }
            var groups = new Dictionary<string, ListViewGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var (connection, item) in entries)
            {
                if (_favoritesOnly.Checked
                    && !ClientMetaStore.Get(connection.Hello?.Name ?? "").Favorite)
                {
                    continue;
                }

                if (!MatchesFilter(item, connection, query))
                {
                    continue;
                }

                if (_clients.ShowGroups)
                {
                    var key = _groupByOs.Checked
                        ? connection.Hello?.Os ?? "unknown"
                        : ClientMetaStore.Get(connection.Hello?.Name ?? "").Tag;
                    if (key.Length == 0)
                    {
                        key = "(no tag)";
                    }

                    // Hierarchical tags ("site/rack/room") group by their first segment.
                    var slash = key.IndexOf('/');
                    if (!_groupByOs.Checked && slash > 0)
                    {
                        key = key[..slash] + "/…";
                    }

                    if (!groups.TryGetValue(key, out var group))
                    {
                        group = new ListViewGroup(key);
                        groups[key] = group;
                        _clients.Groups.Add(group);
                    }

                    item.Group = group;
                }
                else
                {
                    item.Group = null;
                }

                _clients.Items.Add(item);
            }

            if (_demoMode)
            {
                AddDemoRow("DEMO-WS01", "alice", "10.0.0.21", "Windows 11 Pro", Versions.Agent);
                AddDemoRow("DEMO-SRV02", "svc_backup", "10.0.0.22", "Windows Server 2022", Versions.Agent);
            }
        }
        finally
        {
            _clients.EndUpdate();
        }
    }

    /// <summary>Purple sample row used by demo mode; it has no AgentConnection behind it.</summary>
    private void AddDemoRow(string machine, string user, string address, string os, string version)
    {
        var item = new ListViewItem(machine) { ForeColor = Color.MediumPurple };
        item.SubItems.Add(user);
        item.SubItems.Add(address);
        item.SubItems.Add(os);
        item.SubItems.Add(version);
        item.SubItems.Add("yes");
        item.SubItems.Add(DateTime.Now.ToString("HH:mm:ss"));
        item.SubItems.Add("demo");
        item.SubItems.Add("Sample row (demo mode)");
        item.SubItems.Add("12 ms");
        _clients.Items.Add(item);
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
    /// Filter text, with optional operators: tag:web, admin:yes, fav:yes, online:yes,
    /// os:windows, seen:7d / seen:&gt;7d / seen:today. Plain words match any column.
    /// Natural-language phrases are first translated by <see cref="NaturalQuery"/>.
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
            else if (token.StartsWith("online:", StringComparison.OrdinalIgnoreCase))
            {
                if ((!connection.IsClosed) != token[7..].Equals("yes", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else if (token.StartsWith("os:", StringComparison.OrdinalIgnoreCase))
            {
                if (!(connection.Hello?.Os ?? "").Contains(token[3..], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else if (token.StartsWith("seen:", StringComparison.OrdinalIgnoreCase))
            {
                if (!MatchesLastSeen(meta.LastSeen, token[5..]))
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

    /// <summary>Matches a last-seen timestamp against "today", "7d" (within 7 days) or "&gt;7d".</summary>
    private static bool MatchesLastSeen(string lastSeen, string value)
    {
        if (!DateTime.TryParse(lastSeen, out var seen))
        {
            return false; // never seen
        }

        var age = DateTime.Now - seen;
        if (value.Equals("today", StringComparison.OrdinalIgnoreCase))
        {
            return seen.Date == DateTime.Today;
        }

        var olderThan = value.StartsWith(">");
        var raw = (olderThan ? value[1..] : value).TrimEnd('d', 'j');
        if (!double.TryParse(raw, out var days))
        {
            return false;
        }

        return olderThan ? age.TotalDays > days : age.TotalDays <= days;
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
        var previousRunAsAdmin = _config.RunAsAdmin;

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
        _config.RunAsAdmin = dialog.RunAsAdmin;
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

        if (previousRunAsAdmin != _config.RunAsAdmin)
        {
            MessageBox.Show(
                this,
                _config.RunAsAdmin
                    ? "Administrator rights will be requested (UAC) the next time the server starts."
                    : "The server will start without requesting administrator rights next time.",
                "Run as admin",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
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

    /// <summary>
    /// Starts the listener and the web dashboard without showing the main window (--headless):
    /// the browser dashboard is then the only UI.
    /// </summary>
    public void StartHeadless()
    {
        ShowInTaskbar = false;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
        }

        StartServer();
    }

    private void StartServer()
    {
        if (_listener is not null)
        {
            AppendLog("Server already running.");
            return;
        }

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

                    if (_config.MaxConnectionsPerAgent > 0
                        && _connectionsPerAgent.TryGetValue(hello.Name, out var agentConnections)
                        && agentConnections >= _config.MaxConnectionsPerAgent)
                    {
                        AppendLog($"Agent {hello.Name} rejected: connection cap reached ({_config.MaxConnectionsPerAgent}).");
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
            _listener.MaxConnections = _config.MaxConnections;
            _listener.AllowedNetworks = _config.AllowedAgentNetworks;
            if (_config.AgentAttemptsPerMinute > 0)
            {
                _listener.MaxAttemptsPerMinute = _config.AgentAttemptsPerMinute;
            }

            if (_config.AgentBanMinutes > 0)
            {
                _listener.BanMilliseconds = _config.AgentBanMinutes * 60_000L;
            }

            if (_config.AgentHandshakeSeconds > 0)
            {
                _listener.HandshakeTimeout = TimeSpan.FromSeconds(_config.AgentHandshakeSeconds);
            }

            if (_config.AgentMaxPerAddress > 0)
            {
                _listener.MaxConcurrentPerAddress = _config.AgentMaxPerAddress;
            }
            _listener.HandshakeFailed += message =>
            {
                AppendLog(message);
                AuditLog.Write("agent.handshakeFailed", message);
            };
            _listener.Start((int)_port.Value);
            StartHoneypot(_config.HoneypotPort);
            try
            {
                _discoveryResponder = new LanDiscoveryResponder((int)_port.Value, _config.WebPort);
                AppendLog($"LAN discovery answering on UDP {RemoteAdmin.Shared.LanDiscovery.Port}.");
            }
            catch (Exception exception)
            {
                AppendLog("LAN discovery unavailable: " + exception.Message);
            }
            if (_config.WebPort > 0)
            {
                var webPassword = _config.WebAccessKeyHash ?? _config.DashboardPasswordHash;
                if (webPassword is null)
                {
                    AppendLog("Web dashboard not started: set a web access key (or a dashboard password) first.");
                }
                else
                {
                    try
                    {
                        _webDashboard = new WebDashboard(
                            _certificate,
                            _config.WebPort,
                            webPassword,
                            () => _clientEntries.Select(entry => entry.Connection).ToArray(),
                            connection => _tabs.TabPages.Cast<TabPage>().Any(page => ReferenceEquals(page.Tag, connection)),
                            _config.AgentPackagePath,
                            _clientAuthority,
                            fingerprint =>
                            {
                                if (_config.AllowedClientFingerprints.Contains(fingerprint, StringComparer.OrdinalIgnoreCase))
                                {
                                    return;
                                }

                                _config.AllowedClientFingerprints.Add(fingerprint);
                                _config.Save();
                                AppendLog($"Client certificate registered: {fingerprint[..16]}…");
                            },
                            _config.DashboardTotpSecret);
                        _webDashboard.SlackSigningSecret = _config.SlackSigningSecret;
                        AppendLog($"Web dashboard started on https://0.0.0.0:{_config.WebPort}/ (password protected).");
                    }
                    catch (Exception exception)
                    {
                        AppendLog("Web dashboard unavailable: " + exception.Message);
                    }
                }
            }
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
            AuditLog.Write("server.start", $"v{Versions.Agent} port {_port.Value}");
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
        _discoveryResponder?.Dispose();
        _discoveryResponder = null;
        _webDashboard?.Dispose();
        _webDashboard = null;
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
            if (_config.RequireApproval
                && !_config.ApprovedAgents.Contains(hello.Name, StringComparer.OrdinalIgnoreCase))
            {
                var answer = MessageBox.Show(
                    this,
                    $"New agent \"{hello.Name}\" ({hello.Os}) from {connection.RemoteAddress}.\n\nApprove this agent?",
                    "Agent approval",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                {
                    AppendLog($"Agent \"{hello.Name}\" refused: not approved.");
                    AuditLog.Write("agent.refused", $"{hello.Name} from {connection.RemoteAddress}");
                    _ = connection.DisposeAsync();
                    return;
                }

                _config.ApprovedAgents.Add(hello.Name);
                _config.Save();
                AuditLog.Write("agent.approved", hello.Name);
            }

            _connectionsPerAgent.AddOrUpdate(hello.Name, 1, (_, count) => count + 1);

            // A reconnecting machine replaces its stale "disconnected" row.
            foreach (var stale in _clientEntries
                         .Where(entry => entry.Connection.IsClosed
                                         && string.Equals(entry.Connection.Hello?.Name, hello.Name, StringComparison.OrdinalIgnoreCase))
                         .ToArray())
            {
                _clientEntries.Remove(stale);
                _clients.Items.Remove(stale.Item);
            }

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
            meta.ConnectionCount++;
            meta.LastSeen = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ClientMetaStore.Set(hello.Name, meta);
            item.Text = ClientPrefix(meta, hello) + hello.Name;
            if (meta.ConnectionCount > 1)
            {
                item.ToolTipText += $"\nSeen {meta.ConnectionCount} times, last {meta.LastSeen}";
            }
            if (meta.Tag.Length > 0)
            {
                item.ToolTipText += $"\nTag: {meta.Tag}";
            }

            if (meta.Note.Length > 0)
            {
                item.ToolTipText += $"\nNote: {meta.Note}";
            }

            if (meta.TicketStatus.Length > 0)
            {
                item.ToolTipText += $"\nTicket: {meta.TicketStatus}";
            }
            item.SubItems.Add(meta.Tag);
            item.SubItems.Add(meta.Note);
            if (ClientMetaForm.ParseColor(meta.Color) is { } metaColor)
            {
                item.ForeColor = EnsureContrast(metaColor, _clients.BackColor);
            }

            item.SubItems.Add(""); // Ping, filled by the client tab's periodic measurement
            ColorSubItems(item);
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
            _webDashboard?.NotifyAgentConnected(connection);
            _connectionsToday.Text = $"{CountTodayConnections()} today";
            _ = CheckDiskAlertsAsync(connection, hello.Name);
            if (_trayIcon is not null && !meta.MuteNotifications)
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
                    ColorSubItems(item);
                    _connectionsPerAgent.AddOrUpdate(hello.Name, 0, (_, count) => Math.Max(0, count - 1));
                    AppendLog($"{hello.Name} disconnected.");
                    WriteSessionReport(connection, hello);
                    AuditLog.Write("agent.disconnect", hello.Name);
                    _webDashboard?.NotifyAgentDisconnected(hello.Name);
                    if (_trayIcon is not null && !ClientMetaStore.Get(hello.Name).MuteNotifications)
                    {
                        Notify("Client disconnected", hello.Name, ToolTipIcon.Warning);
                    }
                });
            };

            if (_config.OpenOnConnect || _sessionClients.Contains(hello.Name))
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
        var tileSize = new NumericUpDown { Minimum = 120, Maximum = 640, Value = 210, Width = 60, Increment = 20 };
        bar.Controls.Add(refresh);
        bar.Controls.Add(new Label { Text = "Auto refresh (s)", AutoSize = true, Padding = new Padding(8, 7, 4, 0) });
        bar.Controls.Add(interval);
        bar.Controls.Add(new Label { Text = "Tile", AutoSize = true, Padding = new Padding(8, 7, 4, 0) });
        bar.Controls.Add(tileSize);
        var frameMode = new Button { Text = "Photo frame", Width = 100 };
        bar.Controls.Add(frameMode);
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(6)
        };

        var tiles = new List<(AgentConnection Connection, PictureBox Picture, Panel Tile)>();
        foreach (var (connection, _) in _clientEntries)
        {
            var tile = new Panel
            {
                Size = new Size((int)tileSize.Value, (int)(tileSize.Value * 5 / 7)),
                Margin = new Padding(4)
            };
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
            tiles.Add((connection, picture, tile));
        }

        tileSize.ValueChanged += (_, _) =>
        {
            foreach (var (_, _, tile) in tiles)
            {
                tile.Size = new Size((int)tileSize.Value, (int)(tileSize.Value * 5 / 7));
            }
        };

        refresh.Click += async (_, _) =>
        {
            refresh.Enabled = false;
            try
            {
                foreach (var (connection, picture, _) in tiles)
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

        // Photo frame mode for a TV: borderless, full screen, no toolbar (double-click or Esc exits).
        var photoFrame = false;
        void TogglePhotoFrame()
        {
            photoFrame = !photoFrame;
            wall.FormBorderStyle = photoFrame ? FormBorderStyle.None : FormBorderStyle.Sizable;
            wall.WindowState = photoFrame ? FormWindowState.Maximized : FormWindowState.Normal;
            bar.Visible = !photoFrame;
            frameMode.Text = photoFrame ? "Exit frame" : "Photo frame";
        }

        frameMode.Click += (_, _) => TogglePhotoFrame();
        wall.DoubleClick += (_, _) =>
        {
            if (photoFrame)
            {
                TogglePhotoFrame();
            }
        };
        wall.KeyPreview = true;
        wall.KeyDown += (_, eventArgs) =>
        {
            if (photoFrame && eventArgs.KeyCode == Keys.Escape)
            {
                TogglePhotoFrame();
            }
        };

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

    /// <summary>Opens a second dashboard tab on the same agent (war room / multi-operator).</summary>
    private void OpenSelectedClientInNewTab()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        OpenClientTab(connection, forceNew: true);
        AppendLog($"Second dashboard tab opened on {connection.Hello?.Name} (multi-operator).");
    }

    /// <summary>Opens the agent dashboard in a separate top-level window sharing the same connection.</summary>
    private void OpenSelectedClientInNewWindow()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        var name = connection.Hello?.Name ?? "Client";
        var window = new Form
        {
            Text = $"{name} - RemoteAdmin (new window)",
            Size = new Size(1100, 700),
            StartPosition = FormStartPosition.CenterScreen
        };

        window.Controls.Add(new ClientTab(connection) { Dock = DockStyle.Fill });
        Theme.Apply(window);
        window.Show(this);
        AppendLog($"Dashboard opened in a new window for {name} (same session).");
    }

    private void OpenClientTab(AgentConnection connection, bool forceNew = false)
    {
        if (!forceNew)
        {
            foreach (TabPage page in _tabs.TabPages)
            {
                if (ReferenceEquals(page.Tag, connection))
                {
                    _tabs.SelectedTab = page;
                    return;
                }
            }
        }

        var existing = _tabs.TabPages.Cast<TabPage>().Count(page => ReferenceEquals(page.Tag, connection));
        var title = connection.Hello?.Name ?? "Client";
        if (existing > 0)
        {
            title += $" (operator {existing + 1})";
        }

        var tab = new TabPage(title) { Tag = connection };
        var clientTab = new ClientTab(connection) { Dock = DockStyle.Fill };
        clientTab.TransferCompleted += message =>
        {
            if (!ClientMetaStore.Get(connection.Hello?.Name ?? "").MuteNotifications)
            {
                Notify("Transfer finished", $"{connection.Hello?.Name}: {message}", ToolTipIcon.Info);
            }
        };
        clientTab.WatchdogAlert += message =>
        {
            if (!ClientMetaStore.Get(connection.Hello?.Name ?? "").MuteNotifications)
            {
                Notify("Critical process", $"{connection.Hello?.Name}: {message}", ToolTipIcon.Warning);
            }
        };
        clientTab.LatencyMeasured += latency =>
        {
            var entry = _clientEntries.FirstOrDefault(candidate => ReferenceEquals(candidate.Connection, connection));
            if (entry.Item is null || entry.Item.SubItems.Count <= 9)
            {
                return;
            }

            var ping = entry.Item.SubItems[9];
            ping.Text = $"{latency} ms";
            ping.ForeColor = latency < 80 ? Color.Green : latency < 200 ? Color.Orange : Color.Firebrick;
        };
        tab.Controls.Add(clientTab);
        _tabs.TabPages.Add(tab);
        _tabs.SelectedTab = tab;
        if (_sessionClients.Add(connection.Hello?.Name ?? ""))
        {
            SaveSessionClients();
        }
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
            ClipboardHelper.SetText(connection.RemoteAddress);
        }
    }

    private void ExportClients()
    {
        if (_clientEntries.Count == 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "CSV file|*.csv|JSON file|*.json|Excel workbook|*.xls",
            FileName = $"remoteadmin-clients-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var headers = _clients.Columns.Cast<ColumnHeader>().Select(column => column.Text).ToArray();
        var rows = _clientEntries.Select(entry =>
        {
            var connection = entry.Item.Tag as AgentConnection;
            var values = entry.Item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(subItem => subItem.Text).ToList();
            values.Add((connection?.BytesSent ?? 0).ToString());
            values.Add((connection?.BytesReceived ?? 0).ToString());
            return values.ToArray();
        }).ToArray();

        if (Path.GetExtension(dialog.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            var keys = headers.Concat(new[] { "SentBytes", "ReceivedBytes" }).ToArray();
            var objects = rows.Select(row => keys.Select((key, index) => (key, value: index < row.Length ? row[index] : ""))
                .ToDictionary(pair => pair.key, pair => pair.value)).ToArray();
            File.WriteAllText(dialog.FileName, System.Text.Json.JsonSerializer.Serialize(
                objects,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return;
        }

        if (Path.GetExtension(dialog.FileName).Equals(".xls", StringComparison.OrdinalIgnoreCase))
        {
            WriteExcel(dialog.FileName, new[]
            {
                ("Clients", headers.Concat(new[] { "SentBytes", "ReceivedBytes" }).ToArray(), rows),
                ("Summary", new[] { "Item", "Value" }, new[]
                {
                    new[] { "Exported (UTC)", DateTime.UtcNow.ToString("O") },
                    new[] { "Server", Environment.MachineName },
                    new[] { "Agents", rows.Length.ToString() },
                    new[] { "Read-only mode", _config.ReadOnly.ToString() }
                })
            });
            return;
        }

        var lines = new List<string> { string.Join(",", headers) + ",SentBytes,ReceivedBytes" };
        lines.AddRange(rows.Select(row => string.Join(",", row.Select(Csv))));
        File.WriteAllLines(dialog.FileName, lines);
    }

    /// <summary>Writes an Excel-compatible SpreadsheetML workbook with the given sheets.</summary>
    private void WriteExcel(string path, (string Name, string[] Headers, string[][] Rows)[] sheets)
    {
        static string Cell(string value) =>
            $"<Cell><Data ss:Type=\"String\">{System.Security.SecurityElement.Escape(value) ?? ""}</Data></Cell>";

        var builder = new StringBuilder();
        builder.AppendLine("<?xml version=\"1.0\"?>");
        builder.AppendLine("<?mso-application progid=\"Excel.Sheet\"?>");
        builder.AppendLine("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">");
        foreach (var sheet in sheets)
        {
            builder.AppendLine($"<Worksheet ss:Name=\"{System.Security.SecurityElement.Escape(sheet.Name)}\"><Table>");
            builder.AppendLine("<Row>" + string.Concat(sheet.Headers.Select(Cell)) + "</Row>");
            foreach (var row in sheet.Rows)
            {
                builder.AppendLine("<Row>" + string.Concat(row.Select(Cell)) + "</Row>");
            }

            builder.AppendLine("</Table></Worksheet>");
        }

        builder.AppendLine("</Workbook>");
        File.WriteAllText(path, builder.ToString());
    }

    private void SaveWindowScreenshot()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "PNG image|*.png",
            FileName = $"argus-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        using var bitmap = new Bitmap(Width, Height);
        DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
        bitmap.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
        AppendLog($"Window screenshot saved to {Path.GetFileName(dialog.FileName)}.");
    }

    /// <summary>Show or hide client list columns (a hidden column keeps its width in its Tag).</summary>
    private void ChooseClientColumns()
    {
        using var dialog = new Form
        {
            Text = "Client columns",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(240, 300),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };
        var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
        foreach (ColumnHeader column in _clients.Columns)
        {
            list.Items.Add(column.Text, column.Width > 0);
        }

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 30 };
        dialog.Controls.Add(list);
        dialog.Controls.Add(ok);
        dialog.AcceptButton = ok;
        Theme.Apply(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        for (var index = 0; index < _clients.Columns.Count && index < list.Items.Count; index++)
        {
            var column = _clients.Columns[index];
            if (list.GetItemChecked(index))
            {
                if (column.Width == 0)
                {
                    column.Width = column.Tag is int stored ? stored : 100;
                }
            }
            else if (column.Width > 0)
            {
                column.Tag = column.Width;
                column.Width = 0;
            }
        }
    }

    private void ReopenClosedTab()
    {
        while (_closedTabs.Count > 0)
        {
            var connection = _closedTabs[^1];
            _closedTabs.RemoveAt(_closedTabs.Count - 1);
            if (!connection.IsClosed)
            {
                OpenClientTab(connection);
                return;
            }
        }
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

    /// <summary>Lets each sub-item keep its own color (per-cell latency coloring).</summary>
    private static void ColorSubItems(ListViewItem item)
    {
        item.UseItemStyleForSubItems = false;
        foreach (ListViewItem.ListViewSubItem subItem in item.SubItems)
        {
            subItem.ForeColor = item.ForeColor;
        }
    }

    private static readonly string SessionPath = Path.Combine(AppContext.BaseDirectory, "session.json");

    /// <summary>Names of the clients whose dashboard tab was open when the app last closed.</summary>
    private static HashSet<string> LoadSessionClients()
    {
        try
        {
            return File.Exists(SessionPath)
                ? System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(SessionPath)) ?? new HashSet<string>()
                : new HashSet<string>();
        }
        catch
        {
            return new HashSet<string>();
        }
    }

    private void SaveSessionClients()
    {
        try
        {
            File.WriteAllText(SessionPath, System.Text.Json.JsonSerializer.Serialize(
                _sessionClients,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Best effort.
        }
    }

    /// <summary>Full-text search in the audit log, pre-filled with the selected client's name.</summary>
    private void ShowAuditHistory()
    {
        var name = _clients.SelectedItems.Count > 0 && _clients.SelectedItems[0].Tag is AgentConnection selected
            ? selected.Hello?.Name ?? ""
            : "";
        var query = PromptForm.Show(this, "Audit search", "Text (empty = everything):", name);
        if (query is null)
        {
            return;
        }

        var rows = new List<string[]>();
        try
        {
            if (File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath).Reverse())
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 3)
                    {
                        continue;
                    }

                    var entry = $"{parts[0]} {parts[1]} {parts[2]}";
                    if (query.Length > 0 && !entry.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    rows.Add(new[] { parts[0], parts[1], parts[2] });
                    if (rows.Count >= 1000)
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Audit", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var breakdown = string.Join(", ", rows
            .GroupBy(row => row[1])
            .OrderByDescending(group => group.Count())
            .Take(5)
            .Select(group => $"{group.Key} x{group.Count()}"));
        using var dialog = new TextListForm(
            $"Audit: '{query}' ({rows.Count})" + (breakdown.Length > 0 ? " - " + breakdown : ""),
            new[] { "Timestamp (UTC)", "Action", "Details" },
            rows.ToArray());
        dialog.ShowDialog(this);    }

    /// <summary>Keeps a user-chosen machine color readable on the current list background.</summary>
    private static Color EnsureContrast(Color color, Color background)
    {
        static double Luminance(Color value) => 0.299 * value.R + 0.587 * value.G + 0.114 * value.B;
        if (Math.Abs(Luminance(color) - Luminance(background)) >= 90)
        {
            return color;
        }

        var toward = Luminance(background) < 128 ? Color.White : Color.Black;
        return Color.FromArgb(
            (color.R + toward.R) / 2,
            (color.G + toward.G) / 2,
            (color.B + toward.B) / 2);
    }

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
        using var dialog = new ClientMetaForm(name, meta.Tag, meta.Note, meta.Color, meta.Favorite, meta.DiskAlertPercent, meta.TicketStatus);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        // Keep every other field (connection history, mute flag, annotations).
        meta.Tag = dialog.TagText;
        meta.Note = dialog.Note;
        meta.Color = dialog.Color;
        meta.Favorite = dialog.Favorite;
        meta.DiskAlertPercent = dialog.DiskAlertPercent;
        meta.TicketStatus = dialog.TicketStatus;
        ClientMetaStore.Set(name, meta);
        var item = _clients.SelectedItems[0];
        item.SubItems[7].Text = dialog.TagText;
        item.SubItems[8].Text = dialog.Note;
        item.ForeColor = ClientMetaForm.ParseColor(dialog.Color) is { } chosen
            ? EnsureContrast(chosen, _clients.BackColor)
            : _clients.ForeColor;
        ColorSubItems(item);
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

    private StreamWriter? _traceWriter;

    /// <summary>Starts/stops writing every frame to trace.log.</summary>
    private void TogglePacketTracing()
    {
        if (RemoteAdmin.Shared.FrameChannel.TraceSink is not null)
        {
            RemoteAdmin.Shared.FrameChannel.TraceSink = null;
            _traceWriter?.Dispose();
            _traceWriter = null;
            AppendLog("Packet tracing stopped.");
            return;
        }

        try
        {
            _traceWriter = new StreamWriter(Path.Combine(AppContext.BaseDirectory, "trace.log"), true) { AutoFlush = true };
            var writer = _traceWriter;
            RemoteAdmin.Shared.FrameChannel.TraceSink = line => writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}");
            AppendLog("Packet tracing started (trace.log).");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Trace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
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
            ("Search audit log…", SearchAuditLog),
            ("Verify audit log", VerifyAuditLog),
            ("Export audit log (encrypted + signed)…", ExportAuditLog),
            ("Export audit as CSV…", ExportAuditCsv),
            ("Toggle theme", ToggleTheme),
            ("Toggle packet tracing", TogglePacketTracing),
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

        // Never export secrets: an audit copy of the settings must be safe to share.
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "server.json")));
            if (node is System.Text.Json.Nodes.JsonObject root)
            {
                foreach (var property in root.ToArray())
                {
                    if (new[] { "key", "secret", "token", "psk", "password", "hash" }
                        .Any(word => property.Key.Contains(word, StringComparison.OrdinalIgnoreCase)))
                    {
                        root[property.Key] = "***";
                    }
                }
            }

            File.WriteAllText(
                dialog.FileName,
                node?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? "{}");
            AppendLog($"Settings exported to {Path.GetFileName(dialog.FileName)} (secrets masked).");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Export settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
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
        if (!GetLastInputInfo(ref info))
        {
            return TimeSpan.Zero;
        }

        // dwTime is a 32-bit tick count: subtract in 32-bit so the wrap-around stays correct
        // even after ~49 days of uptime (with TickCount64 the difference would become huge).
        var elapsed = unchecked((uint)Environment.TickCount - info.dwTime);
        return TimeSpan.FromMilliseconds(elapsed);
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
            if (ServerConfig.HashMatches(ServerConfig.HashPassword(input.Text), _config.DashboardPasswordHash))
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

    /// <summary>Full-text search across the audit log entries (newest first, exportable).</summary>
    private void SearchAuditLog()
    {
        var query = PromptForm.Show(this, "Search audit log", "Text to find (action, machine, detail):");
        if (string.IsNullOrWhiteSpace(query))
        {
            return;
        }

        var rows = new List<string[]>();
        try
        {
            if (File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath))
                {
                    if (!line.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var parts = line.Split('\t');
                    rows.Add(new[] { parts[0], parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : "" });
                }
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Audit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        rows.Reverse();
        using var dialog = new TextListForm(
            $"Audit search - '{query}' ({rows.Count})",
            new[] { "Time", "Action", "Details" },
            rows.ToArray());
        dialog.ShowDialog(this);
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
            await PushAgentUpdateAsync(connection, dialog.FileName);
            Notify("Sensitive action", $"Agent update sent to {name}", ToolTipIcon.Warning);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Update failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Sends a new agent executable on a binary channel and lets the agent restart itself.</summary>
    private async Task PushAgentUpdateAsync(AgentConnection connection, string fileName)
    {
        string hash;
        await using (var hashStream = File.OpenRead(fileName))
        {
            hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(hashStream));
        }

        var channel = connection.AllocateChannel();
        await connection.RequestAsync(
            Commands.SelfUpdate,
            new { channel, size = new FileInfo(fileName).Length, hash },
            TimeSpan.FromSeconds(30));
        await using var stream = File.OpenRead(fileName);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            await connection.SendBinaryAsync(channel, buffer.AsMemory(0, read));
        }

        await connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
        AuditLog.Write("agent.update", connection.Hello?.Name ?? "client");
        AppendLog($"Agent update sent to {connection.Hello?.Name}.");
    }

    /// <summary>Queues an update for every outdated agent, oldest version first.</summary>
    private async Task UpdateOutdatedAgentsAsync()
    {
        if (RoleContext.ReadOnly)
        {
            MessageBox.Show(this, "Read-only mode: agent update is blocked.", "Read-only", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var targets = _clientEntries
            .Where(entry => !entry.Connection.IsClosed)
            .Select(entry => entry.Connection)
            .Where(connection => !string.Equals(connection.Hello?.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase))
            .OrderBy(connection => Version.TryParse(connection.Hello?.Version, out var version) ? version : new Version(0, 0))
            .ToArray();
        if (targets.Length == 0)
        {
            MessageBox.Show(this, "Every connected agent already runs the current version.", "Update agents", MessageBoxButtons.OK, MessageBoxIcon.Information);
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

        if (MessageBox.Show(
                this,
                $"Update {targets.Length} outdated agent(s) with {Path.GetFileName(dialog.FileName)}?\n\n"
                + string.Join("\n", targets.Select(target => "  " + (target.Hello?.Name ?? "client") + " (" + target.Hello?.Version + ")")),
                "Update agents",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var failed = 0;
        foreach (var connection in targets)
        {
            try
            {
                await PushAgentUpdateAsync(connection, dialog.FileName);
            }
            catch (Exception exception)
            {
                failed++;
                AppendLog($"Update of {connection.Hello?.Name} failed: {exception.Message}");
            }
        }

        AppendLog($"Agent update queue finished: {targets.Length - failed} sent, {failed} failed.");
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
    private readonly Dictionary<string, (long Last, int Suppressed)> _notificationGroups = new();

    private void Notify(string title, string text, ToolTipIcon icon)
    {
        if (_silent.Checked)
        {
            return;
        }

        // Group identical alerts: one balloon per minute, the next one carries the count.
        var key = title + "|" + text;
        var now = Environment.TickCount64;
        var suppressed = 0;
        if (_notificationGroups.TryGetValue(key, out var group))
        {
            if (now - group.Last < 60_000)
            {
                _notificationGroups[key] = (group.Last, group.Suppressed + 1);
                return;
            }

            suppressed = group.Suppressed;
        }

        _notificationGroups[key] = (now, 0);
        _trayIcon?.ShowBalloonTip(3000, title, suppressed > 0 ? $"{text} (+{suppressed} similar)" : text, icon);
        TelegramNotifier.Send($"{title}: {(suppressed > 0 ? $"{text} (+{suppressed} similar)" : text)}");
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

                // One alert per drive per hour, even with the periodic check.
                var key = $"{name}:{drive.Name}";
                var now = Environment.TickCount64;
                if (_lastDiskAlerts.TryGetValue(key, out var last) && now - last < 3_600_000)
                {
                    continue;
                }

                _lastDiskAlerts[key] = now;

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

    /// <summary>Locks the dashboard when Windows locks or the RDP session disconnects.</summary>
    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs eventArgs)
    {
        if (eventArgs.Reason is not (Microsoft.Win32.SessionSwitchReason.SessionLock
            or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect
            or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect))
        {
            return;
        }

        if (_config.DashboardPasswordHash is null || IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(LockDashboard);
        }
        else
        {
            LockDashboard();
        }
    }

    /// <summary>History of known machines, most recently seen first (optionally limited to the last N days).</summary>
    private void ShowRecentlySeen()
    {
        var period = PromptForm.Show(this, "Recently seen clients", "Only the last N days (0 = all):", "0");
        if (period is null)
        {
            return;
        }

        var since = int.TryParse(period, out var days) && days > 0
            ? DateTime.Now.AddDays(-days)
            : (DateTime?)null;
        var rows = ClientMetaStore.List()
            .Where(pair => pair.Meta.LastSeen.Length > 0)
            .Where(pair => since is null
                           || (DateTime.TryParse(pair.Meta.LastSeen, out var seen) && seen >= since))
            .OrderByDescending(pair => pair.Meta.LastSeen, StringComparer.Ordinal)
            .Select(pair => new[] { pair.Machine, pair.Meta.LastSeen, pair.Meta.ConnectionCount.ToString(), pair.Meta.Tag, pair.Meta.Note })
            .ToArray();
        using var dialog = new TextListForm(
            $"Recently seen clients ({rows.Length}{(since is null ? "" : $", last {days} day(s)")})",
            new[] { "Machine", "Last seen", "Connections", "Tag", "Note" },
            rows);
        dialog.ShowDialog(this);
    }

    /// <summary>How many agents run each version (update rollout in one glance).</summary>
    private void ShowAgentVersions()
    {
        var rows = _clientEntries
            .GroupBy(entry => entry.Connection.Hello?.Version ?? "unknown")
            .OrderByDescending(group => group.Count())
            .Select(group => new[]
            {
                group.Key,
                group.Count().ToString(),
                new string('█', Math.Min(40, group.Count()))
            })
            .ToArray();
        using var dialog = new TextListForm("Agent versions", new[] { "Version", "Agents", "" }, rows);
        dialog.ShowDialog(this);
    }

    /// <summary>Aggregated view of the connected fleet (OS, architecture, elevation).</summary>
    private void ShowFleetInventory()    {
        var connections = _clientEntries.Select(entry => entry.Connection).Where(connection => !connection.IsClosed).ToArray();
        var rows = new List<string[]>
        {
            new[] { "Agents online", connections.Length.ToString(), "" },
            new[] { "Elevated agents", connections.Count(connection => connection.Hello?.Elevated == true).ToString(), "" },
            new[] { "Verified binaries", connections.Count(connection => connection.Hello?.Verified == true).ToString(), "" }
        };
        foreach (var group in connections.GroupBy(connection => connection.Hello?.Os ?? "unknown").OrderByDescending(group => group.Count()))
        {
            rows.Add(new[] { "OS: " + group.Key, group.Count().ToString(), "" });
        }

        foreach (var group in connections.GroupBy(connection => connection.Hello?.Arch ?? "unknown").OrderByDescending(group => group.Count()))
        {
            rows.Add(new[] { "Architecture: " + group.Key, group.Count().ToString(), "" });
        }

        using var dialog = new TextListForm("Fleet inventory", new[] { "Item", "Count", "" }, rows.ToArray());
        dialog.ShowDialog(this);
    }

    /// <summary>Bytes sent and received per connected agent.</summary>
    private void ShowBandwidthReport()
    {
        var rows = _clientEntries
            .Where(entry => !entry.Connection.IsClosed)
            .OrderByDescending(entry => entry.Connection.BytesSent + entry.Connection.BytesReceived)
            .Select(entry => new[]
            {
                entry.Connection.Hello?.Name ?? "?",
                FormatSizeStatic(entry.Connection.BytesSent),
                FormatSizeStatic(entry.Connection.BytesReceived),
                FormatSizeStatic(entry.Connection.BytesSent + entry.Connection.BytesReceived)
            })
            .ToArray();
        using var dialog = new TextListForm(
            "Bandwidth per agent",
            new[] { "Machine", "Sent", "Received", "Total" },
            rows);
        dialog.ShowDialog(this);
    }

    /// <summary>Connect/disconnect counts per machine, read from the audit log.</summary>
    private void ShowIncidentReport()
    {
        var connects = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var disconnects = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath))
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 3)
                    {
                        continue;
                    }

                    var machine = parts[2].Split(' ', '(', '\t')[0].Trim();
                    if (machine.Length == 0)
                    {
                        continue;
                    }

                    if (parts[1] == "agent.connect")
                    {
                        connects[machine] = connects.GetValueOrDefault(machine) + 1;
                    }
                    else if (parts[1] == "agent.disconnect")
                    {
                        disconnects[machine] = disconnects.GetValueOrDefault(machine) + 1;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Incident report", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var rows = connects.Keys.Union(disconnects.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(machine => disconnects.GetValueOrDefault(machine))
            .ThenBy(machine => machine, StringComparer.OrdinalIgnoreCase)
            .Select(machine => new[]
            {
                machine,
                connects.GetValueOrDefault(machine).ToString(),
                disconnects.GetValueOrDefault(machine).ToString(),
                connects.GetValueOrDefault(machine) == 0
                    ? ""
                    : $"{(double)disconnects.GetValueOrDefault(machine) / connects.GetValueOrDefault(machine):P0}"
            })
            .ToArray();
        using var dialog = new TextListForm(
            "Incident report (from the audit log)",
            new[] { "Machine", "Connects", "Disconnects", "Drop rate" },
            rows);
        dialog.ShowDialog(this);
    }

    /// <summary>Compares the selected agent with the most common values of the fleet.</summary>
    private void ShowConfigurationComparison()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection selected
                                               || selected.Hello is not { } hello)
        {
            return;
        }

        var fleet = _clientEntries
            .Select(entry => entry.Connection.Hello)
            .Where(remote => remote is not null)
            .Select(remote => remote!)
            .ToArray();
        string Majority(Func<ClientHello, string> selector) =>
            fleet.Length == 0 ? "" : fleet.GroupBy(selector).OrderByDescending(group => group.Count()).First().Key;

        var tag = ClientMetaStore.Get(hello.Name).Tag;
        var rows = new[]
            {
                ("Version", hello.Version, Majority(remote => remote.Version)),
                ("Operating system", hello.Os, Majority(remote => remote.Os)),
                ("Elevated", hello.Elevated ? "yes" : "no", Majority(remote => remote.Elevated ? "yes" : "no")),
                ("Binary verified", hello.Verified ? "yes" : "no", Majority(remote => remote.Verified ? "yes" : "no")),
                ("Tag", tag, "")
            }
            .Select(row => new[]
            {
                row.Item1,
                row.Item2,
                row.Item3,
                row.Item3.Length == 0 || row.Item2 == row.Item3 ? "" : "DIFFERS"
            })
            .ToArray();
        using var dialog = new TextListForm(
            $"Configuration of {hello.Name} vs the fleet",
            new[] { "Setting", "This agent", "Fleet majority", "" },
            rows);
        dialog.ShowDialog(this);
    }

    /// <summary>Writes a compliance snapshot (audit chain, versions, TLS, roles) signed with the server certificate.</summary>
    private void SaveComplianceReport()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Text report|*.txt",
            FileName = $"argus-compliance-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var audit = AuditLog.Verify();
        var agents = _clientEntries.Where(entry => !entry.Connection.IsClosed).Select(entry => entry.Connection).ToArray();
        var outdated = agents.Count(agent => !string.Equals(agent.Hello?.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase));
        var unverified = agents.Count(agent => agent.Hello?.Verified != true);
        var elevated = agents.Count(agent => agent.Hello?.Elevated == true);
        var lines = new List<string>
        {
            $"Argus compliance report - {DateTime.UtcNow:O}",
            $"Server: {Environment.MachineName}",
            $"Audit chain: {(audit.Ok ? "OK" : "BROKEN")} - {audit.Message}",
            $"TLS certificate expires: {_certificate.NotAfter:yyyy-MM-dd}",
            $"Read-only mode: {_config.ReadOnly}",
            $"Agents online: {agents.Length} (elevated {elevated}, outdated {outdated}, unverified {unverified})",
            "",
            "Agents:"
        };
        lines.AddRange(agents.Select(agent =>
            $"  {agent.Hello?.Name}: version {agent.Hello?.Version}, {agent.Hello?.Os}, verified={agent.Hello?.Verified}, elevated={agent.Hello?.Elevated}"));
        var text = string.Join(Environment.NewLine, lines);

        var signature = "";
        try
        {
            using var rsa = _certificate.GetRSAPrivateKey();
            if (rsa is not null)
            {
                signature = Convert.ToBase64String(rsa.SignData(
                    System.Text.Encoding.UTF8.GetBytes(text),
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1));
            }
        }
        catch
        {
            // The certificate may not carry an RSA private key.
        }

        File.WriteAllText(
            dialog.FileName,
            text + Environment.NewLine + Environment.NewLine
            + "SHA-256 signature (server certificate): " + (signature.Length > 0 ? signature : "unavailable") + Environment.NewLine);
        AppendLog($"Compliance report saved to {Path.GetFileName(dialog.FileName)}.");
    }

    /// <summary>Excel workbook of the connected fleet (clients, versions, summary).</summary>
    private void SaveFleetReport()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Excel workbook|*.xls",
            FileName = $"argus-fleet-{DateTime.Now:yyyyMMdd-HHmmss}.xls"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var connections = _clientEntries.Select(entry => entry.Connection).Where(connection => !connection.IsClosed).ToArray();
        var clients = connections.Select(connection =>
        {
            var hello = connection.Hello;
            var meta = ClientMetaStore.Get(hello?.Name ?? "");
            return new[]
            {
                hello?.Name ?? "", hello?.Version ?? "", hello?.Os ?? "", hello?.Arch ?? "",
                hello?.Elevated == true ? "yes" : "no", hello?.Verified == true ? "yes" : "no",
                meta.Tag, meta.Note, meta.LastSeen, meta.ConnectionCount.ToString(),
                FormatSizeStatic(connection.BytesSent), FormatSizeStatic(connection.BytesReceived)
            };
        }).ToArray();
        var versions = connections
            .GroupBy(connection => connection.Hello?.Version ?? "unknown")
            .OrderByDescending(group => group.Count())
            .Select(group => new[] { group.Key, group.Count().ToString() })
            .ToArray();
        WriteExcel(dialog.FileName, new[]
        {
            ("Clients", new[] { "Machine", "Version", "OS", "Arch", "Elevated", "Verified", "Tag", "Note", "Last seen", "Connections", "Sent", "Received" }, clients),
            ("Versions", new[] { "Version", "Agents" }, versions),
            ("Summary", new[] { "Item", "Value" }, new[]
            {
                new[] { "Exported (UTC)", DateTime.UtcNow.ToString("O") },
                new[] { "Server", Environment.MachineName },
                new[] { "Agents online", connections.Length.ToString() },
                new[] { "Agents elevated", connections.Count(connection => connection.Hello?.Elevated == true).ToString() },
                new[] { "Agents outdated", connections.Count(connection => !string.Equals(connection.Hello?.Version, Versions.Agent, StringComparison.OrdinalIgnoreCase)).ToString() }
            })
        });
        AppendLog($"Fleet report saved to {Path.GetFileName(dialog.FileName)}.");
    }

    /// <summary>Imports "machine,address" lines into the known-address store.</summary>
    private void ImportKnownAddresses()
    {
        using var dialog = new OpenFileDialog { Filter = "CSV file|*.csv|Text file|*.txt", Title = "Import machine,address lines" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var imported = 0;
        var invalid = 0;
        try
        {
            foreach (var line in File.ReadLines(dialog.FileName))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                var parts = trimmed.Split(new[] { ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    invalid++;
                    continue;
                }

                KnownAddressStore.Add(parts[0].Trim(), parts[1].Trim());
                imported++;
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Import", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        AppendLog($"Imported {imported} known address(es) ({invalid} invalid line(s)).");
    }

    /// <summary>Agent updates recorded in the audit log, newest first.</summary>
    private void ShowUpdateJournal()
    {
        var rows = new List<string[]>();
        try
        {
            if (File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath).Reverse())
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 3 || parts[1] != "agent.update")
                    {
                        continue;
                    }

                    rows.Add(new[] { parts[0], parts[2] });
                    if (rows.Count >= 1000)
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Update journal", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using var dialog = new TextListForm(
            $"Agent update journal ({rows.Count})",
            new[] { "Timestamp (UTC)", "Machine" },
            rows.ToArray());
        dialog.ShowDialog(this);
    }

    /// <summary>
    /// Deduplicates the client list: disconnected rows are dropped and, per machine, only the
    /// newest live row is kept (several live connections are different sessions).
    /// </summary>
    private void MergeDuplicateRows()
    {
        var removed = 0;
        foreach (var group in _clientEntries
                     .GroupBy(entry => entry.Connection.Hello?.Name ?? "", StringComparer.OrdinalIgnoreCase)
                     .ToArray())
        {
            var ordered = group
                .OrderByDescending(entry => entry.Connection.IsClosed ? 0 : 1)
                .ThenByDescending(entry => entry.Item.SubItems.Count > 6 ? entry.Item.SubItems[6].Text : "")
                .ToArray();
            foreach (var duplicate in ordered.Where((entry, index) => index > 0 && entry.Connection.IsClosed))
            {
                _clientEntries.Remove(duplicate);
                _clients.Items.Remove(duplicate.Item);
                removed++;
            }
        }

        AppendLog(removed == 0
            ? "No duplicate row to merge."
            : $"{removed} duplicate row(s) merged out of the client list.");
    }

    /// <summary>Side-by-side comparison of the configuration of the two selected agents.</summary>
    private async Task CompareSelectedClientsAsync()
    {
        var selected = _clients.SelectedItems.Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<AgentConnection>()
            .Take(2)
            .ToArray();
        if (selected.Length != 2)
        {
            MessageBox.Show(this, "Select exactly two clients (Ctrl+click).", "Compare clients", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            var first = selected[0];
            var second = selected[1];
            var rows = new List<string[]>();
            void Add(string field, string a, string b) =>
                rows.Add(new[] { field, a, b, string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? "same" : "different" });

            Add("Machine", first.Hello?.Name ?? "", second.Hello?.Name ?? "");
            Add("Address", first.RemoteAddress, second.RemoteAddress);
            Add("User", first.Hello?.User ?? "", second.Hello?.User ?? "");
            Add("OS", first.Hello?.Os ?? "", second.Hello?.Os ?? "");
            Add("Architecture", first.Hello?.Arch ?? "", second.Hello?.Arch ?? "");
            Add("Agent version", first.Hello?.Version ?? "", second.Hello?.Version ?? "");
            Add("Elevated", (first.Hello?.Elevated ?? false).ToString(), (second.Hello?.Elevated ?? false).ToString());
            Add("Certificate", first.Hello?.CertificateFingerprint ?? "", second.Hello?.CertificateFingerprint ?? "");

            // Screen, processors and uptime need one live round trip per agent.
            var firstInfo = (await first.RequestAsync(Commands.SystemInfo, null, TimeSpan.FromSeconds(15))).As<SystemInfoDto>();
            var secondInfo = (await second.RequestAsync(Commands.SystemInfo, null, TimeSpan.FromSeconds(15))).As<SystemInfoDto>();
            if (firstInfo is not null && secondInfo is not null)
            {
                Add("Screen", $"{firstInfo.ScreenWidth}x{firstInfo.ScreenHeight}", $"{secondInfo.ScreenWidth}x{secondInfo.ScreenHeight}");
                Add("Processors", firstInfo.ProcessorCount.ToString(), secondInfo.ProcessorCount.ToString());
                Add(
                    "Uptime",
                    TimeSpan.FromSeconds(firstInfo.UptimeSeconds).ToString(@"d\.hh\:mm"),
                    TimeSpan.FromSeconds(secondInfo.UptimeSeconds).ToString(@"d\.hh\:mm"));
                Add("Client version", firstInfo.ClientVersion, secondInfo.ClientVersion);
            }

            using var dialog = new TextListForm(
                $"Compare - {first.Hello?.Name} / {second.Hello?.Name}",
                new[] { "Field", first.Hello?.Name ?? "A", second.Hello?.Name ?? "B", "Δ" },
                rows.ToArray());
            dialog.ShowDialog(this);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Compare clients", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Hierarchical view of the connected clients: tag, then OS, then machine.</summary>
    private void ShowClientTree()
    {
        using var dialog = new Form
        {
            Text = "Client tree",
            Size = new Size(520, 640),
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        var tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false };
        foreach (var (connection, _) in _clientEntries.ToArray())
        {
            var name = connection.Hello?.Name ?? "?";
            var meta = ClientMetaStore.Get(name);
            // Tags are hierarchical: "site/rack/salle" nests three levels.
            var tagParts = meta.Tag.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tagParts.Length == 0)
            {
                tagParts = new[] { "(no tag)" };
            }

            TreeNodeCollection nodes = tree.Nodes;
            TreeNode? tagNode = null;
            foreach (var part in tagParts)
            {
                tagNode = FindOrAddNode(nodes, part);
                nodes = tagNode.Nodes;
            }

            var osNode = FindOrAddNode(tagNode!.Nodes, connection.Hello?.Os ?? "unknown OS");
            var clientNode = osNode.Nodes.Add($"{name} ({connection.RemoteAddress})");
            clientNode.Tag = connection;
        }

        tree.NodeMouseDoubleClick += (_, eventArgs) =>
        {
            if (eventArgs.Node.Tag is not AgentConnection target)
            {
                return;
            }

            foreach (var (connection, item) in _clientEntries)
            {
                if (!ReferenceEquals(connection, target))
                {
                    continue;
                }

                _clients.SelectedItems.Clear();
                item.Selected = true;
                OpenSelectedClient();
                dialog.Close();
                break;
            }
        };
        tree.ExpandAll();
        dialog.Controls.Add(tree);
        Theme.Apply(dialog);
        dialog.ShowDialog(this);
    }

    private static TreeNode FindOrAddNode(TreeNodeCollection nodes, string text)
    {
        foreach (TreeNode node in nodes)
        {
            if (node.Text == text)
            {
                return node;
            }
        }

        return nodes.Add(text);
    }

    /// <summary>
    /// Aggregated hardware inventory of every connected client, with threshold alerts
    /// (low disk space per the machine's setting, high RAM use). Exportable as CSV.
    /// </summary>
    private async Task ShowFleetInventoryAsync()
    {
        var rows = new List<string[]>();
        Cursor = Cursors.WaitCursor;
        try
        {
            foreach (var (connection, _) in _clientEntries.ToArray())
            {
                var name = connection.Hello?.Name ?? "?";
                try
                {
                    var response = await connection.RequestAsync(Commands.SystemHardware, null, TimeSpan.FromSeconds(20));
                    if (response.As<HardwareInfoDto>() is not { } info)
                    {
                        rows.Add(new[] { name, "", "", "", "", "", "", "", "", "invalid response" });
                        continue;
                    }

                    var meta = ClientMetaStore.Get(info.MachineName);
                    var alerts = new List<string>();
                    foreach (var drive in info.Drives)
                    {
                        if (drive.TotalBytes > 0 && drive.FreeBytes * 100.0 / drive.TotalBytes < meta.DiskAlertPercent)
                        {
                            alerts.Add($"disk {drive.Name.TrimEnd('\\')} low");
                        }
                    }

                    if (info.RamTotalBytes > 0 && info.RamAvailableBytes * 1.0 / info.RamTotalBytes < 0.1)
                    {
                        alerts.Add("RAM high");
                    }

                    rows.Add(new[]
                    {
                        info.MachineName,
                        info.UserName,
                        info.OsDescription,
                        info.CpuName,
                        info.ProcessorCount.ToString(),
                        FormatSizeStatic(info.RamTotalBytes),
                        string.Join(" / ", info.Gpus),
                        string.Join(" ", info.Drives.Select(drive => $"{drive.Name.TrimEnd('\\')} {FormatSizeStatic(drive.FreeBytes)} free")),
                        info.IsElevated ? "yes" : "no",
                        alerts.Count > 0 ? "⚠ " + string.Join(", ", alerts) : ""
                    });
                }
                catch (Exception exception)
                {
                    rows.Add(new[] { name, "", "", "", "", "", "", "", "", "error: " + exception.Message });
                }
            }
        }
        finally
        {
            Cursor = Cursors.Default;
        }

        var alertCount = rows.Count(row => row[^1].StartsWith('⚠'));
        using var dialog = new TextListForm(
            $"Fleet inventory ({rows.Count} agent(s), {alertCount} with alerts)",
            new[] { "Machine", "User", "OS", "CPU", "Cores", "RAM", "GPU", "Drives", "Elevated", "Alerts" },
            rows.ToArray());
        dialog.ShowDialog(this);
    }

    /// <summary>Version distribution of the connected agents, colored from current (green) to old (red).</summary>
    private void ShowAgentVersionHeatMap()
    {
        var versions = _clientEntries
            .Select(entry => entry.Connection.Hello?.Version ?? "?")
            .GroupBy(version => version)
            .OrderByDescending(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        using var dialog = new Form
        {
            Text = $"Agent versions ({_clientEntries.Count} connected)",
            Size = new Size(520, 400),
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        grid.Columns.Add("version", "Version");
        grid.Columns.Add("agents", "Agents");
        grid.Columns.Add("share", "Share");
        foreach (var group in versions)
        {
            var current = string.Equals(group.Key, Versions.Agent, StringComparison.OrdinalIgnoreCase);
            var index = grid.Rows.Add(
                group.Key + (current ? " (current)" : ""),
                group.Count().ToString(),
                $"{group.Count() * 100 / Math.Max(1, _clientEntries.Count)} %");
            grid.Rows[index].DefaultCellStyle.BackColor = VersionHeat(group.Key);
            grid.Rows[index].DefaultCellStyle.ForeColor = Color.Black;
        }

        dialog.Controls.Add(grid);
        Theme.Apply(dialog);
        dialog.ShowDialog(this);
    }

    /// <summary>Green for the current version, orange for the same major.minor, red otherwise.</summary>
    private static Color VersionHeat(string version)
    {
        if (string.Equals(version, Versions.Agent, StringComparison.OrdinalIgnoreCase))
        {
            return Color.FromArgb(120, 200, 120);
        }

        if (Version.TryParse(version.Split(' ')[0], out var parsed)
            && Version.TryParse(Versions.Agent, out var latest)
            && parsed.Major == latest.Major
            && parsed.Minor == latest.Minor)
        {
            return Color.FromArgb(240, 190, 100);
        }

        return Color.FromArgb(230, 130, 130);
    }

    /// <summary>
    /// Imports per-machine metadata from a CSV (machine;tag;note;color). Empty columns keep
    /// the current value; a header line is ignored.
    /// </summary>
    private void ImportClientsCsv()
    {
        using var dialog = new OpenFileDialog { Filter = "CSV file|*.csv;*.txt|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var imported = 0;
        var errors = 0;
        foreach (var line in File.ReadLines(dialog.FileName))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var parts = trimmed.Split(new[] { ';', ',' });
            var machine = parts[0].Trim().Trim('"');
            if (machine.Length == 0 || machine.Equals("machine", StringComparison.OrdinalIgnoreCase))
            {
                continue; // header
            }

            try
            {
                var meta = ClientMetaStore.Get(machine);
                if (parts.Length > 1 && parts[1].Trim().Length > 0)
                {
                    meta.Tag = parts[1].Trim().Trim('"');
                }

                if (parts.Length > 2 && parts[2].Trim().Length > 0)
                {
                    meta.Note = parts[2].Trim().Trim('"');
                }

                if (parts.Length > 3 && parts[3].Trim().Length > 0)
                {
                    meta.Color = parts[3].Trim().Trim('"');
                }

                ClientMetaStore.Set(machine, meta);
                imported++;
            }
            catch
            {
                errors++;
            }
        }

        // Refresh the rows already displayed.
        foreach (var (connection, item) in _clientEntries)
        {
            if (connection.Hello is not { } hello)
            {
                continue;
            }

            item.Text = ClientPrefix(ClientMetaStore.Get(hello.Name), hello) + hello.Name;
        }

        AppendLog($"Imported {imported} client meta row(s){(errors > 0 ? $", {errors} error(s)" : "")}.");
    }

    /// <summary>Bytes sent/received per connected agent for this session (exportable as CSV).</summary>
    private void ShowTrafficReport()
    {
        var rows = _clientEntries
            .Select(entry => new[]
            {
                entry.Connection.Hello?.Name ?? "?",
                entry.Connection.RemoteAddress,
                entry.Connection.BytesSent.ToString(),
                FormatSizeStatic(entry.Connection.BytesSent),
                entry.Connection.BytesReceived.ToString(),
                FormatSizeStatic(entry.Connection.BytesReceived),
                FormatSizeStatic(entry.Connection.BytesSent + entry.Connection.BytesReceived)
            })
            .ToArray();
        using var dialog = new TextListForm(
            "Traffic per agent",
            new[] { "Agent", "Address", "Sent (B)", "Sent", "Received (B)", "Received", "Total" },
            rows);
        dialog.ShowDialog(this);
    }

    /// <summary>Disconnections, handshake failures, rejections and errors from the audit log.</summary>
    private void ShowIncidentsReport()
    {
        var rows = new List<string[]>();
        try
        {
            if (File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath).TakeLast(50_000))
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 2)
                    {
                        continue;
                    }

                    var action = parts[1];
                    if (!action.Contains("disconnect", StringComparison.OrdinalIgnoreCase)
                        && !action.Contains("fail", StringComparison.OrdinalIgnoreCase)
                        && !action.Contains("error", StringComparison.OrdinalIgnoreCase)
                        && !action.Contains("reject", StringComparison.OrdinalIgnoreCase)
                        && !action.Contains("revoke", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    rows.Add(new[] { parts[0], action, parts.Length > 2 ? parts[2] : "" });
                }
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Incidents", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        rows.Reverse(); // newest first
        using var dialog = new TextListForm(
            $"Incidents ({rows.Count})",
            new[] { "Time", "Event", "Detail" },
            rows.ToArray());
        dialog.ShowDialog(this);
    }

    /// <summary>Copies the dashboard state to the standby folder (HA-lite: active/passive).</summary>
    private void ReplicateState(bool quiet = false)
    {
        if (!StateReplicator.IsConfigured)
        {
            MessageBox.Show(
                this,
                "Set replicaFolder in server.json to enable HA state replication.",
                "HA replication",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var copied = StateReplicator.ReplicateOnce();
        if (!quiet)
        {
            MessageBox.Show(
                this,
                copied.Length == 0
                    ? "Nothing to replicate (standby already up to date)."
                    : $"{copied.Length} file(s) replicated to {StateReplicator.TargetFolder}.",
                "HA replication",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        if (copied.Length > 0)
        {
            AppendLog($"HA replication: {string.Join(", ", copied.Select(entry => entry.File))} -> {StateReplicator.TargetFolder}");
        }
    }

    /// <summary>Prunes the per-agent files (history, aliases, baselines, SMART logs) older than N days.</summary>
    private void PruneAgentData()
    {
        var value = PromptForm.Show(this, "Prune agent data", "Delete per-agent files older than N days:", "30");
        if (!int.TryParse(value, out var days) || days <= 0)
        {
            return;
        }

        var removed = DataRetention.Prune(days);
        var total = removed.Sum(entry => entry.Size);
        using var dialog = new TextListForm(
            $"Pruned {removed.Length} file(s), {total / 1024} KB freed",
            new[] { "File", "Size" },
            removed.Select(entry => new[] { entry.File, $"{entry.Size / 1024} KB" }).ToArray());
        dialog.ShowDialog(this);
        AppendLog($"Agent data retention ({days} days): {removed.Length} file(s) removed, {total / 1024} KB freed.");
    }

    /// <summary>Exports clients, traffic and incidents to one multi-sheet Excel workbook.</summary>
    private void ExportFleetReport()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Excel workbook|*.xlsx",
            FileName = $"argus-fleet-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var writer = new XlsxWriter();
            var clients = new List<string[]>
            {
                new[] { "Machine", "User", "Address", "OS", "Version", "Elevated", "Tag", "Note", "Connections", "Last seen" }
            };
            foreach (var (connection, _) in _clientEntries.ToArray())
            {
                var hello = connection.Hello;
                var meta = ClientMetaStore.Get(hello?.Name ?? "");
                clients.Add(new[]
                {
                    hello?.Name ?? "",
                    hello?.User ?? "",
                    connection.RemoteAddress,
                    hello?.Os ?? "",
                    hello?.Version ?? "",
                    (hello?.Elevated ?? false) ? "yes" : "no",
                    meta.Tag,
                    meta.Note,
                    meta.ConnectionCount.ToString(),
                    meta.LastSeen
                });
            }

            writer.AddSheet("Clients", clients.ToArray());

            var traffic = new List<string[]> { new[] { "Agent", "Address", "Sent (bytes)", "Received (bytes)", "Total (bytes)" } };
            foreach (var (connection, _) in _clientEntries.ToArray())
            {
                traffic.Add(new[]
                {
                    connection.Hello?.Name ?? "",
                    connection.RemoteAddress,
                    connection.BytesSent.ToString(),
                    connection.BytesReceived.ToString(),
                    (connection.BytesSent + connection.BytesReceived).ToString()
                });
            }

            writer.AddSheet("Traffic", traffic.ToArray());

            var incidents = new List<string[]> { new[] { "Time", "Event", "Detail" } };
            if (File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath).TakeLast(50_000))
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 2
                        || !(parts[1].Contains("disconnect", StringComparison.OrdinalIgnoreCase)
                             || parts[1].Contains("fail", StringComparison.OrdinalIgnoreCase)
                             || parts[1].Contains("error", StringComparison.OrdinalIgnoreCase)
                             || parts[1].Contains("reject", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    incidents.Add(new[] { parts[0], parts[1], parts.Length > 2 ? parts[2] : "" });
                }
            }

            writer.AddSheet("Incidents", incidents.ToArray());
            writer.Save(dialog.FileName);
            AppendLog($"Fleet report exported: {Path.GetFileName(dialog.FileName)} ({writer.SheetCount} sheet(s)).");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Opens the multi-agent shell runner (needs at least one connected agent).</summary>
    private void OpenMultiAgentShell()
    {
        var agents = ClientTab.PeersProvider?.Invoke()?.ToArray() ?? Array.Empty<AgentConnection>();
        if (agents.Length == 0)
        {
            MessageBox.Show(this, "No agent is connected.", "Multi-agent shell", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var form = new MultiAgentShellForm(agents);
        form.Show(this);
    }

    /// <summary>Aggregated command statistics of every open client tab (the current operator).</summary>
    private void ShowOperatorStatistics()
    {
        var tabs = _tabs.TabPages.Cast<TabPage>()
            .SelectMany(page => page.Controls.OfType<ClientTab>())
            .ToArray();
        var entries = tabs.SelectMany(tab => tab.CommandLogSnapshot).ToArray();
        var rows = new List<string[]>
        {
            new[] { "Dashboard tabs", tabs.Length.ToString(), "" },
            new[] { "Commands", entries.Length.ToString(), "" },
            new[] { "Average", entries.Length == 0 ? "" : $"{entries.Average(entry => entry.Milliseconds):0} ms", "" },
            new[] { "Errors", entries.Count(entry => entry.Status == "error").ToString(), "" }
        };
        rows.AddRange(entries
            .GroupBy(entry => entry.Command)
            .OrderByDescending(group => group.Count())
            .Select(group => new[]
            {
                group.Key,
                $"{group.Count()}x",
                $"{group.Average(entry => entry.Milliseconds):0} ms avg, {group.Max(entry => entry.Milliseconds)} ms max"
            }));
        using var dialog = new TextListForm("Operator statistics", new[] { "Item", "Count", "Duration" }, rows.ToArray());
        dialog.ShowDialog(this);
    }

    /// <summary>
    /// Copies a file or folder from the selected agent to another connected agent, without
    /// going through a user folder: the bytes are relayed on the dashboard's channels.
    /// </summary>
    private async Task CopyBetweenAgentsAsync()
    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection source)
        {
            return;
        }

        var others = _clientEntries.Select(entry => entry.Connection)
            .Where(connection => !ReferenceEquals(connection, source) && !connection.IsClosed)
            .ToArray();
        if (others.Length == 0)
        {
            MessageBox.Show(this, "No other agent is connected.", "Copy between agents", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var sourcePath = PromptForm.Show(this, "Copy between agents", $"Source path on {source.Hello?.Name}:", "");
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        var destinationName = PromptForm.Show(
            this,
            "Copy between agents",
            $"Destination agent ({string.Join(", ", others.Select(connection => connection.Hello?.Name))}):",
            others[0].Hello?.Name ?? "");
        var destination = others.FirstOrDefault(connection =>
            string.Equals(connection.Hello?.Name, destinationName?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (destination is null)
        {
            MessageBox.Show(this, "That agent is not connected.", "Copy between agents", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var destinationPath = PromptForm.Show(this, "Copy between agents", "Destination path (folder for a folder):", sourcePath);
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return;
        }

        var temp = Path.Combine(Path.GetTempPath(), $"argus-xfer-{Guid.NewGuid():N}.tmp");
        try
        {
            var propertiesResponse = await source.RequestAsync(Commands.FileProperties, new { path = sourcePath }, TimeSpan.FromSeconds(30));
            var isDirectory = propertiesResponse.As<FilePropertiesDto>()?.IsDirectory == true;
            var zipPath = isDirectory ? destinationPath.Trim() + ".argus.zip" : destinationPath.Trim();

            AppendLog($"Relaying {sourcePath} from {source.Hello?.Name} to {destination.Hello?.Name}…");
            long length;
            await using (var tempFile = File.Create(temp))
            {
                var channel = source.AllocateChannel();
                var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                source.RegisterChannel(
                    channel,
                    data => tempFile.Write(data, 0, data.Length),
                    () => finished.TrySetResult(true));
                await source.RequestAsync(
                    isDirectory ? Commands.FileDownloadZip : Commands.FileDownload,
                    new { path = sourcePath, channel },
                    TimeSpan.FromMinutes(10));
                await finished.Task.WaitAsync(TimeSpan.FromMinutes(30));
                length = tempFile.Length;
            }

            var uploadChannel = destination.AllocateChannel();
            await destination.RequestAsync(
                Commands.FileUpload,
                new { path = zipPath, channel = uploadChannel, size = length },
                TimeSpan.FromMinutes(2));
            await using (var tempFile = File.OpenRead(temp))
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await tempFile.ReadAsync(buffer)) > 0)
                {
                    await destination.SendBinaryAsync(uploadChannel, buffer.AsMemory(0, read));
                }
            }

            await destination.SendBinaryAsync(uploadChannel, ReadOnlyMemory<byte>.Empty);

            if (isDirectory)
            {
                await destination.RequestAsync(
                    Commands.FileExtract,
                    new { path = zipPath, destination = destinationPath.Trim() },
                    TimeSpan.FromMinutes(10));
                await destination.RequestAsync(Commands.FileDelete, new { path = zipPath, permanent = true }, TimeSpan.FromMinutes(2));
            }

            AppendLog($"Copied {sourcePath} to {destination.Hello?.Name}:{destinationPath} ({FormatSizeStatic(length)}).");
            Notify("Copy finished", $"{source.Hello?.Name} -> {destination.Hello?.Name}", ToolTipIcon.Info);
        }
        catch (Exception exception)
        {
            AppendLog($"Agent-to-agent copy failed: {exception.Message}");
            MessageBox.Show(this, exception.Message, "Copy between agents", MessageBoxButtons.OK, MessageBoxIcon.Error);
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

    /// <summary>Every security-relevant secret or setting and whether it is configured.</summary>
    private void ShowSecretsInventory()
    {
        var rows = new[]
        {
            new[] { "Dashboard password", _config.DashboardPasswordHash is null ? "not set" : "set (hash)", "" },
            new[] { "Agent PSK", _config.Psk is { Length: > 0 } ? "set" : "not set", "" },
            new[] { "Web dashboard key", _config.WebAccessKeyHash is null ? "not set (dashboard password used)" : "set (hash)", "" },
            new[] { "TLS certificate", _certificate.Subject, $"expires {_certificate.NotAfter:yyyy-MM-dd}" },
            new[] { "Client CA", _clientAuthority is null ? "not used" : "loaded (client-ca.pfx)", "" },
            new[] { "Agent authentication", _config.UseClientCa ? "internal CA" : "fingerprint allow-list", "" },
            new[] { "TLS 1.3 only", _config.Tls13Only ? "yes" : "no", "" },
            new[] { "Strict agent versions", _config.StrictVersions ? "yes" : "no", "" },
            new[] { "Read-only role", _config.ReadOnly ? "yes" : "no", "" },
            new[] { "Syslog forwarding", string.IsNullOrWhiteSpace(_config.SyslogServer) ? "disabled" : _config.SyslogServer, "" },
            new[] { "Max connections", _config.MaxConnections > 0 ? _config.MaxConnections.ToString() : "unlimited", "" }
        };
        using var dialog = new TextListForm(
            "Secrets and security settings",
            new[] { "Item", "State", "Detail" },
            rows);
        dialog.ShowDialog(this);
    }

    /// <summary>Short end-of-session report written to reports\ (generated from real data, no AI).</summary>
    private void WriteSessionReport(AgentConnection connection, ClientHello hello)
    {
        try
        {
            var meta = ClientMetaStore.Get(hello.Name);
            var tab = _tabs.TabPages.Cast<TabPage>()
                .Where(page => ReferenceEquals(page.Tag, connection))
                .SelectMany(page => page.Controls.OfType<ClientTab>())
                .FirstOrDefault();
            var commands = tab?.CommandLogSnapshot ?? Array.Empty<(string Command, long Milliseconds, string Status)>();
            var lines = new List<string>
            {
                $"# Session report - {hello.Name}",
                "",
                $"- User: {hello.User}",
                $"- OS: {hello.Os}",
                $"- Agent version: {hello.Version}",
                $"- Address: {connection.RemoteAddress}",
                $"- Connected at: {meta.LastSeen}",
                $"- Disconnected: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                $"- Bytes sent: {FormatSizeStatic(connection.BytesSent)}",
                $"- Bytes received: {FormatSizeStatic(connection.BytesReceived)}",
                $"- Commands: {commands.Length}"
            };
            if (commands.Length > 0)
            {
                lines.Add("");
                lines.Add("## Commands");
                foreach (var group in commands.GroupBy(entry => entry.Command).OrderByDescending(group => group.Count()).Take(20))
                {
                    lines.Add($"- {group.Key}: {group.Count()}x, {group.Average(entry => entry.Milliseconds):0} ms avg, {group.Max(entry => entry.Milliseconds)} ms max");
                }
            }

            var folder = Path.Combine(AppContext.BaseDirectory, "reports");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"session-{hello.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
            File.WriteAllText(path, string.Join(Environment.NewLine, lines));
            AppendLog($"Session report saved: {Path.GetFileName(path)}");
        }
        catch
        {
            // Reports are best effort.
        }
    }

    /// <summary>Moves the selected agent to another server (the current one stays as fallback).</summary>
    /// <summary>Runs one PowerShell command on every selected agent and shows the outputs side by side.</summary>
    private async Task RunOnSelectedAgentsAsync()
    {
        var targets = _clients.SelectedItems.Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<AgentConnection>()
            .Where(connection => !connection.IsClosed)
            .ToArray();
        if (targets.Length == 0)
        {
            MessageBox.Show(this, "Select one or more connected agents first.", "Run on agents", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (RoleContext.ReadOnly)
        {
            MessageBox.Show(this, "Read-only mode: running commands is blocked.", "Read-only", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var command = PromptForm.Show(
            this,
            "Run on agents",
            $"PowerShell command for {targets.Length} agent(s):",
            "hostname");
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        var rows = new List<string[]>();
        foreach (var connection in targets)
        {
            var name = connection.Hello?.Name ?? "client";
            try
            {
                var response = await connection.RequestAsync(
                    Commands.AdminShell,
                    new { command },
                    TimeSpan.FromMinutes(5));
                var result = response.As<AdminShellResultDto>();
                rows.Add(new[] { name, result?.ExitCode.ToString() ?? "", (result?.Output ?? "").Trim() });
            }
            catch (Exception exception)
            {
                rows.Add(new[] { name, "error", exception.Message });
            }
        }

        using var dialog = new TextListForm("Command results", new[] { "Machine", "Exit", "Output" }, rows.ToArray());
        dialog.ShowDialog(this);
    }

    private async Task MoveSelectedAgentAsync()    {
        if (_clients.SelectedItems.Count == 0 || _clients.SelectedItems[0].Tag is not AgentConnection connection)
        {
            return;
        }

        var host = PromptForm.Show(
            this,
            "Move agent",
            $"New server for {connection.Hello?.Name} (host:port, or wss://host):",
            _port.Value.ToString());
        if (string.IsNullOrWhiteSpace(host))
        {
            return;
        }

        if (MessageBox.Show(
                this,
                $"Move {connection.Hello?.Name} to {host.Trim()}?\n\nThe current server is kept as fallback.",
                "Move agent",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await connection.RequestAsync(
                Commands.AgentReconnect,
                new { host = host.Trim() },
                TimeSpan.FromSeconds(15));
            var result = response.As<ReconnectDto>();
            AppendLog($"{connection.Hello?.Name} moved - hosts: {string.Join(", ", result?.Hosts ?? Array.Empty<string>())}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Move agent", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Deletes cached per-agent files (reports, history, SMART snapshots) older than N days.</summary>
    private void PruneCachedData()
    {
        var days = PromptForm.Show(this, "Prune cached data", "Delete files older than N days (0 = cancel):", "30");
        if (!int.TryParse(days, out var number) || number <= 0)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                $"Delete reports, command history and SMART snapshots older than {number} day(s)?",
                "Prune cached data",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        var cutoff = DateTime.Now.AddDays(-number);
        var deleted = 0;
        foreach (var folderName in new[] { "reports", "history", "smart-history" })
        {
            var folder = Path.Combine(AppContext.BaseDirectory, folderName);
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch
                {
                    // A file may still be in use.
                }
            }
        }

        AppendLog($"Pruned {deleted} cached file(s) older than {number} day(s).");
    }

    /// <summary>Searchable in-app documentation (README and ROADMAP embedded at build time).</summary>
    private void ShowDocumentation()
    {
        var assembly = typeof(MainForm).Assembly;
        var documents = new Dictionary<string, string>();
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("docs.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                continue;
            }

            using var reader = new StreamReader(stream);
            documents[name["docs.".Length..]] = reader.ReadToEnd();
        }

        using var dialog = new DocumentationForm(documents);
        dialog.ShowDialog(this);
    }

    private void CloseTab(TabPage? page)    {
        if (page is null || page == _clientsPage)
        {
            return;
        }

        if (page.Tag is AgentConnection connection && !connection.IsClosed && !_closedTabs.Contains(connection))
        {
            _closedTabs.Add(connection);
            if (_closedTabs.Count > 10)
            {
                _closedTabs.RemoveAt(0);
            }
        }

        if (page.Tag is AgentConnection sessionConnection && _sessionClients.Remove(sessionConnection.Hello?.Name ?? ""))
        {
            SaveSessionClients();
        }

        _tabs.TabPages.Remove(page);
        page.Dispose();
    }

    /// <summary>Closes every client tab except the selected one (Clients, Home and Log stay open).</summary>
    private void CloseOtherTabs(TabPage? keep)
    {
        if (keep is null)
        {
            return;
        }

        foreach (var page in _tabs.TabPages.Cast<TabPage>()
                     .Where(page => !ReferenceEquals(page, keep) && page.Tag is not null)
                     .ToArray())
        {
            CloseTab(page);
        }

        _tabs.SelectedTab = keep;
    }
}

