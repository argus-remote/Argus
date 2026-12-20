using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Multi-page client builder: identification, connection hosts, publication options
/// and a summary of the generated client.json.
/// </summary>
public sealed class ClientBuilderForm : Form
{
    // Identification
    private readonly TextBox _name = new();
    private readonly CheckBox _mutexEnabled = new();
    private readonly TextBox _mutex = new();
    private readonly Button _randomMutex = new();

    // Connection
    private readonly ComboBox _hostInput = new();
    private readonly NumericUpDown _port = new();
    private readonly ListBox _hosts = new();
    private readonly NumericUpDown _reconnectDelay = new();
    private readonly TextBox _fingerprint = new();
    private readonly TextBox _psk = new();
    private readonly TextBox _clientProxy = new();
    private readonly TextBox _archiveName = new();
    private readonly CheckBox _versionInName = new();
    private readonly CheckBox _dryRun = new();
    private readonly CheckBox _compressSingleFile = new();
    private readonly CheckBox _readyToRun = new();
    private readonly CheckBox _incrementVersion = new();
    private readonly CheckBox _buildDate = new();
    private readonly CheckBox _expandVariables = new();
    private readonly CheckBox _randomDelay = new();
    private readonly RadioButton _taskRadio = new();
    private readonly ComboBox _certValidity = new();
    private readonly CheckBox _logToFile = new();
    private readonly NumericUpDown _expiresAfter = new();
    private readonly CheckBox _verboseLog = new();
    private readonly CheckBox _waitForNetwork = new();
    private readonly ComboBox _agentPriority = new();

    // Publication
    private readonly TextBox _project = new();
    private readonly TextBox _output = new();
    private readonly ComboBox _mode = new();
    private readonly ComboBox _architecture = new();
    private readonly CheckBox _singleFile = new();
    private readonly CheckBox _zip = new();
    private readonly CheckBox _launcher = new();
    private readonly CheckBox _runAfter = new();
    private readonly CheckBox _startWithWindows = new();
    private readonly CheckBox _keepAlive = new();
    private readonly CheckBox _hideFolder = new();
    private readonly CheckBox _hideExe = new();
    private readonly RadioButton _installLocalAppData = new();
    private readonly RadioButton _installRoamingAppData = new();
    private readonly RadioButton _installProgramFiles = new();
    private readonly RadioButton _installSystem = new();
    private readonly TextBox _installSubdirectory = new();
    private readonly TextBox _installName = new();
    private readonly TextBox _startupName = new();
    private readonly RadioButton _startupFolderRadio = new();
    private readonly RadioButton _runKeyRadio = new();
    private readonly TextBox _productName = new();
    private readonly TextBox _description = new();
    private readonly TextBox _company = new();
    private readonly TextBox _copyright = new();
    private readonly TextBox _fileVersion = new();
    private readonly TextBox _iconPath = new();
    private readonly TextBox _signingCertificate = new();
    private readonly TextBox _signingPassword = new();
    private readonly CheckBox _requireAdmin = new();
    private readonly NumericUpDown _startDelay = new();
    private readonly ComboBox _profile = new();
    private readonly Label _installPreview = new();
    private readonly Action<string>? _registerClientCertificate;
    private readonly X509Certificate2? _clientAuthority;

    // Layout
    private readonly FlowLayoutPanel _sections = new();
    private readonly Panel _content = new();
    private readonly Button _build = new();
    private readonly TextBox _log = new();
    private readonly TextBox _summary = new();
    private readonly Button[] _navButtons;
    private readonly Panel[] _pages;

    public ClientBuilderForm(
        int port,
        string? psk,
        string fingerprint,
        Action<string>? registerClientCertificate = null,
        X509Certificate2? clientAuthority = null)
    {
        _registerClientCertificate = registerClientCertificate;
        _clientAuthority = clientAuthority;
        Text = "Client builder";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ClientSize = new Size(820, 650);

        _sections.Location = new Point(12, 12);
        _sections.Size = new Size(180, 624);
        _sections.FlowDirection = FlowDirection.TopDown;
        _sections.WrapContents = false;

        _content.Location = new Point(204, 12);
        _content.Size = new Size(604, 460);
        _content.BorderStyle = BorderStyle.FixedSingle;

        _build.Text = "Build client";
        _build.Size = new Size(140, 32);
        _build.Location = new Point(668, 482);
        _build.Click += BuildClient;

        _log.Location = new Point(204, 524);
        _log.Size = new Size(604, 112);
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.Font = new Font("Consolas", 9f);

        Controls.AddRange(new Control[] { _sections, _content, _build, _log });

        string[] titles = { "Identification", "Connection", "Publication", "Installation", "Summary" };
        _navButtons = new Button[titles.Length];
        for (var i = 0; i < titles.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Text = "  " + titles[i],
                TextAlign = ContentAlignment.MiddleLeft,
                Width = 174,
                Height = 40,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(0, 0, 0, 2)
            };
            button.Click += (_, _) => ShowSection(index);
            _navButtons[i] = button;
            _sections.Controls.Add(button);
        }

        _pages = new[]
        {
            CreateIdentificationPage(),
            CreateConnectionPage(port, psk, fingerprint),
            CreatePublicationPage(),
            CreateInstallationPage(),
            CreateSummaryPage()
        };

        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _content.Controls.Add(page);
        }

        Theme.Apply(this);
        LoadState();
        RefreshProfileList();
        LogBuildHistory();
        ApplyLiveValidation();
        FormClosing += (_, _) => SaveState();
        ShowSection(0);
    }

    /// <summary>Colors invalid fields (output, icon, signing certificate, mutex) as they are typed.</summary>
    private void ApplyLiveValidation()
    {
        (Control Control, Func<bool> IsValid)[] checks =
        {
            (_output, () => _output.Text.Trim().Length == 0 || _output.Text.IndexOfAny(Path.GetInvalidPathChars()) < 0),
            (_iconPath, () => _iconPath.Text.Trim().Length == 0 || File.Exists(_iconPath.Text.Trim())),
            (_signingCertificate, () => _signingCertificate.Text.Trim().Length == 0 || File.Exists(_signingCertificate.Text.Trim())),
            (_mutex, () => !_mutexEnabled.Checked || _mutex.Text.Trim().Length > 0)
        };
        foreach (var (control, isValid) in checks)
        {
            void Update() => control.BackColor = isValid() ? Theme.InputBack : Color.FromArgb(80, 32, 32);
            control.TextChanged += (_, _) => Update();
            Update();
        }
    }

    private void ShowSection(int index)
    {
        for (var i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visible = i == index;
            _navButtons[i].BackColor = i == index ? Theme.Accent : Theme.SurfaceAlt;
            _navButtons[i].ForeColor = i == index ? Color.White : Theme.TextColor;
        }

        if (index == _pages.Length - 1)
        {
            UpdateSummary();
        }
    }

    private static Label Caption(string text, int x, int y, bool bold = false) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        Font = bold ? new Font("Segoe UI", 9.5f, FontStyle.Bold) : new Font("Segoe UI", 9.5f)
    };

    private static Label Hint(string text, int x, int y, int width = 540) => new()
    {
        Text = text,
        Location = new Point(x, y),
        Size = new Size(width, 34),
        Tag = "muted"
    };

    private static string[] GetLocalAddresses()
    {
        try
        {
            return Dns.GetHostAddresses(Dns.GetHostName())
                .Where(address => !IPAddress.IsLoopback(address)
                                  && (address.AddressFamily == AddressFamily.InterNetwork
                                      || (address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv6LinkLocal)))
                .Select(address => address.ToString())
                .Distinct()
                .OrderBy(address => address.Contains(':') ? 1 : 0)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    // ---------------------------------------------------------------- pages

    private Panel CreateIdentificationPage()
    {
        var page = new Panel { Padding = new Padding(14) };
        page.Controls.Add(Caption("Client identification", 14, 12, true));
        page.Controls.Add(Hint("A tag shown in the dashboard to recognise this agent.", 14, 34));
        page.Controls.Add(Caption("Client tag", 14, 62));

        _name.Location = new Point(14, 82);
        _name.Width = 420;
        _name.PlaceholderText = "machine name";
        page.Controls.Add(_name);
        page.Controls.Add(Hint("Leave empty to use the name of the machine that runs the agent.", 14, 110));

        page.Controls.Add(Caption("Process mutex", 14, 150, true));

        _mutexEnabled.Text = "Enforce a single instance";
        _mutexEnabled.Location = new Point(14, 174);
        _mutexEnabled.AutoSize = true;
        _mutexEnabled.CheckedChanged += (_, _) =>
        {
            if (_mutexEnabled.Checked && _mutex.Text.Trim().Length == 0)
            {
                _mutex.Text = Guid.NewGuid().ToString();
            }

            _mutex.Enabled = _mutexEnabled.Checked;
        };
        page.Controls.Add(_mutexEnabled);

        _mutex.Location = new Point(14, 200);
        _mutex.Width = 380;
        _mutex.Enabled = false;
        page.Controls.Add(_mutex);

        _randomMutex.Text = "Random mutex";
        _randomMutex.Location = new Point(404, 198);
        _randomMutex.Size = new Size(120, 26);
        _randomMutex.Click += (_, _) =>
        {
            _mutex.Text = Guid.NewGuid().ToString();
            _mutexEnabled.Checked = true;
            _mutex.Enabled = true;
        };
        page.Controls.Add(_randomMutex);
        page.Controls.Add(Hint("A named mutex makes sure only one agent instance runs on the machine.", 14, 238));

        page.Controls.Add(Caption("Expires after (days, 0 = never)", 14, 280));
        _expiresAfter.Location = new Point(14, 300);
        _expiresAfter.Width = 80;
        _expiresAfter.Minimum = 0;
        _expiresAfter.Maximum = 3650;
        _expiresAfter.Value = 0;
        page.Controls.Add(_expiresAfter);

        return page;
    }

    private Panel CreateConnectionPage(int port, string? psk, string fingerprint)
    {
        var page = new Panel { Padding = new Padding(14) };
        page.Controls.Add(Caption("Connection hosts", 14, 12, true));
        page.Controls.Add(Hint("The agent tries each host in order and starts over after a failure.", 14, 34));

        _hosts.Location = new Point(14, 62);
        _hosts.Size = new Size(330, 140);
        _hosts.DoubleClick += (_, _) =>
        {
            // Double-click an entry to edit it: it goes back to the input.
            if (_hosts.SelectedItem is string entry)
            {
                _hostInput.Text = entry;
                _hosts.Items.RemoveAt(_hosts.SelectedIndex);
            }
        };
        page.Controls.Add(_hosts);

        page.Controls.Add(Caption("IP / hostname", 362, 60));
        _hostInput.Location = new Point(362, 78);
        _hostInput.Width = 210;
        _hostInput.DropDownStyle = ComboBoxStyle.DropDown;
        foreach (var address in new[] { "127.0.0.1" }.Concat(GetLocalAddresses()).Append("localhost"))
        {
            _hostInput.Items.Add(address);
        }

        _hostInput.Text = _hostInput.Items.Count > 1 ? _hostInput.Items[1]?.ToString() : "127.0.0.1";
        page.Controls.Add(_hostInput);

        page.Controls.Add(Caption("Port", 362, 106));
        _port.Location = new Point(362, 124);
        _port.Width = 90;
        _port.Minimum = 1;
        _port.Maximum = 65535;
        _port.Value = Math.Clamp(port, 1, 65535);
        page.Controls.Add(_port);

        var add = new Button { Text = "Add host", Location = new Point(362, 154), Size = new Size(100, 26) };
        add.Click += (_, _) => AddHost();
        page.Controls.Add(add);

        var remove = new Button { Text = "Remove", Location = new Point(472, 154), Size = new Size(100, 26) };
        remove.Click += (_, _) =>
        {
            if (_hosts.SelectedIndex >= 0)
            {
                _hosts.Items.RemoveAt(_hosts.SelectedIndex);
            }
        };
        page.Controls.Add(remove);

        var moveUp = new Button { Text = "Up", Location = new Point(362, 184), Size = new Size(48, 26) };
        moveUp.Click += (_, _) => MoveHost(-1);
        page.Controls.Add(moveUp);

        var moveDown = new Button { Text = "Down", Location = new Point(414, 184), Size = new Size(48, 26) };
        moveDown.Click += (_, _) => MoveHost(1);
        page.Controls.Add(moveDown);

        var clear = new Button { Text = "Clear", Location = new Point(472, 184), Size = new Size(100, 26) };
        clear.Click += (_, _) => _hosts.Items.Clear();
        page.Controls.Add(clear);

        var test = new Button { Text = "Test", Location = new Point(472, 124), Size = new Size(100, 26) };
        test.Click += async (_, _) => await TestConnectionAsync();
        page.Controls.Add(test);

        page.Controls.Add(Caption("Reconnect delay", 14, 216, true));
        page.Controls.Add(Caption("Time to wait between attempts", 14, 240));
        _reconnectDelay.Location = new Point(14, 260);
        _reconnectDelay.Width = 100;
        _reconnectDelay.Minimum = 500;
        _reconnectDelay.Maximum = 600000;
        _reconnectDelay.Increment = 500;
        _reconnectDelay.Value = 5000;
        page.Controls.Add(_reconnectDelay);
        page.Controls.Add(new Label { Text = "ms", Location = new Point(120, 264), AutoSize = true });

        page.Controls.Add(Caption("Pre-shared key (optional)", 250, 240));
        _psk.Location = new Point(250, 260);
        _psk.Width = 320;
        _psk.Text = psk ?? "";
        page.Controls.Add(_psk);

        page.Controls.Add(Caption("HTTP proxy for the agent (optional, http://host:port)", 14, 344));
        _clientProxy.Location = new Point(14, 362);
        _clientProxy.Width = 320;
        _clientProxy.PlaceholderText = "http://proxy:8080";
        page.Controls.Add(_clientProxy);

        page.Controls.Add(Caption("Pinned fingerprint SHA-256 (optional but recommended)", 14, 300));
        _fingerprint.Location = new Point(14, 320);
        _fingerprint.Width = 560;
        _fingerprint.Text = fingerprint;
        page.Controls.Add(_fingerprint);

        return page;
    }

    private Panel CreatePublicationPage()
    {
        var page = new Panel { Padding = new Padding(14) };
        page.Controls.Add(Caption("Publication", 14, 12, true));

        page.Controls.Add(Caption("Client project", 14, 36));
        _project.Location = new Point(14, 54);
        _project.Width = 480;
        _project.Text = FindClientProject() ?? "";
        page.Controls.Add(_project);

        var browseProject = new Button { Text = "…", Location = new Point(500, 53), Size = new Size(74, 25) };
        browseProject.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Filter = "Client project (*.csproj)|*.csproj",
                InitialDirectory = _project.Text.Length > 0 ? Path.GetDirectoryName(_project.Text) : ""
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _project.Text = dialog.FileName;
            }
        };
        page.Controls.Add(browseProject);

        page.Controls.Add(Caption("Output folder", 14, 86));
        _output.Location = new Point(14, 104);
        _output.Width = 480;
        _output.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "RemoteAdmin-Client");
        page.Controls.Add(_output);

        var browseOutput = new Button { Text = "…", Location = new Point(500, 103), Size = new Size(74, 25) };
        browseOutput.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = _output.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _output.Text = dialog.SelectedPath;
            }
        };
        page.Controls.Add(browseOutput);

        page.Controls.Add(Caption("Mode", 14, 136));
        _mode.Location = new Point(14, 154);
        _mode.Width = 320;
        _mode.DropDownStyle = ComboBoxStyle.DropDownList;
        _mode.Items.AddRange(new object[]
        {
            "Publier (framework-dependent)",
            "Publier autonome (self-contained)",
            "Copier le client déjà compilé",
            "Générer seulement client.json"
        });
        _mode.SelectedIndex = 0;
        page.Controls.Add(_mode);

        page.Controls.Add(Caption("Architecture", 350, 136));
        _architecture.Location = new Point(350, 154);
        _architecture.Width = 160;
        _architecture.DropDownStyle = ComboBoxStyle.DropDownList;
        _architecture.Items.AddRange(new object[] { "x64 (win-x64)", "ARM64 (win-arm64)", "x86 (win-x86)" });
        _architecture.SelectedIndex = 0;
        page.Controls.Add(_architecture);

        _singleFile.Text = "Fichier unique (single file)";
        _singleFile.Location = new Point(14, 188);
        _singleFile.AutoSize = true;
        _singleFile.Checked = true;
        page.Controls.Add(_singleFile);

        _zip.Text = "Créer une archive ZIP";
        _zip.Location = new Point(14, 210);
        _zip.AutoSize = true;
        page.Controls.Add(_zip);

        _launcher.Text = "Créer un lanceur start-client.vbs";
        _launcher.Location = new Point(14, 232);
        _launcher.AutoSize = true;
        page.Controls.Add(_launcher);

        _runAfter.Text = "Démarrer le client après compilation";
        _runAfter.Location = new Point(14, 254);
        _runAfter.AutoSize = true;
        page.Controls.Add(_runAfter);

        page.Controls.Add(Hint("Publishing needs the .NET 8 SDK and the client sources; copy mode works with an existing build output.", 14, 290, 560));

        page.Controls.Add(Caption("Archive name (empty = output folder name)", 14, 330));
        _archiveName.Location = new Point(14, 348);
        _archiveName.Width = 300;
        page.Controls.Add(_archiveName);

        _versionInName.Text = "Include the version in the archive name";
        _versionInName.Location = new Point(14, 374);
        _versionInName.AutoSize = true;
        page.Controls.Add(_versionInName);

        _dryRun.Text = "Dry run (validate and show the plan, write nothing)";
        _dryRun.Location = new Point(14, 396);
        _dryRun.AutoSize = true;
        page.Controls.Add(_dryRun);

        _verboseLog.Text = "Verbose publish log";
        _verboseLog.Location = new Point(14, 418);
        _verboseLog.AutoSize = true;
        page.Controls.Add(_verboseLog);

        _waitForNetwork.Text = "Wait for network before start";
        _waitForNetwork.Location = new Point(200, 418);
        _waitForNetwork.AutoSize = true;
        page.Controls.Add(_waitForNetwork);

        foreach (var (checkBox, text, x) in new[]
                 {
                     (_compressSingleFile, "Compress exe", 14),
                     (_readyToRun, "ReadyToRun", 120),
                     (_incrementVersion, "Inc. version", 215),
                     (_buildDate, "Build date", 315),
                     (_expandVariables, "Expand %DATE%", 410)
                 })
        {
            checkBox.Text = text;
            checkBox.Location = new Point(x, 440);
            checkBox.AutoSize = true;
            page.Controls.Add(checkBox);
        }

        page.Controls.Add(Caption("Agent priority", 300, 396));
        _agentPriority.Location = new Point(300, 414);
        _agentPriority.Width = 100;
        _agentPriority.DropDownStyle = ComboBoxStyle.DropDownList;
        _agentPriority.Items.AddRange(new object[] { "Normal", "BelowNormal", "Idle" });
        _agentPriority.SelectedIndex = 0;
        page.Controls.Add(_agentPriority);

        return page;
    }

    private Panel CreateInstallationPage()
    {
        var page = new Panel { Padding = new Padding(14) };
        page.Controls.Add(Caption("Installation location", 14, 12, true));

        _installLocalAppData.Text = "User Application Data (Local)";
        _installLocalAppData.Location = new Point(14, 36);
        _installLocalAppData.AutoSize = true;
        _installLocalAppData.Checked = true;

        _installRoamingAppData.Text = "User Application Data (Roaming)";
        _installRoamingAppData.Location = new Point(14, 58);
        _installRoamingAppData.AutoSize = true;

        _installProgramFiles.Text = "Program Files";
        _installProgramFiles.Location = new Point(300, 36);
        _installProgramFiles.AutoSize = true;

        _installSystem.Text = "System";
        _installSystem.Location = new Point(300, 58);
        _installSystem.AutoSize = true;

        foreach (var radio in new[] { _installLocalAppData, _installRoamingAppData, _installProgramFiles, _installSystem })
        {
            radio.CheckedChanged += (_, _) => UpdateInstallPreview();
            page.Controls.Add(radio);
        }

        page.Controls.Add(Caption("Subdirectory", 14, 84));
        _installSubdirectory.Location = new Point(14, 102);
        _installSubdirectory.Width = 360;
        _installSubdirectory.PlaceholderText = "RemoteAdminClient";
        _installSubdirectory.TextChanged += (_, _) => UpdateInstallPreview();
        page.Controls.Add(_installSubdirectory);

        page.Controls.Add(Caption("Install name", 14, 126));
        _installName.Location = new Point(14, 144);
        _installName.Width = 280;
        _installName.PlaceholderText = "RemoteAdmin.Client.exe";
        _installName.TextChanged += (_, _) => UpdateInstallPreview();
        page.Controls.Add(_installName);

        page.Controls.Add(Caption("Execution level", 310, 126));
        _requireAdmin.Text = "Run as administrator (UAC)";
        _requireAdmin.Location = new Point(310, 146);
        _requireAdmin.AutoSize = true;
        _requireAdmin.CheckedChanged += (_, _) =>
        {
            // A Startup shortcut or the Run key cannot elevate without a UAC prompt:
            // the scheduled task does it silently with /rl highest.
            if (_requireAdmin.Checked && !_taskRadio.Checked)
            {
                _taskRadio.Checked = true;
                Log("Autostart : tâche planifiée sélectionnée (admin silencieux via /rl highest).");
            }
        };
        page.Controls.Add(_requireAdmin);

        var previewManifest = new Button { Text = "Manifest…", Location = new Point(430, 144), Size = new Size(80, 24) };
        previewManifest.Click += (_, _) =>
        {
            using var dialog = new TextListForm("UAC manifest", new[] { "Content" }, new[] { new[] { BuildManifest("requireAdministrator") } });
            dialog.ShowDialog(this);
        };
        page.Controls.Add(previewManifest);
        _installPreview.Location = new Point(14, 168);
        _installPreview.AutoSize = true;
        _installPreview.Tag = "muted";
        page.Controls.Add(_installPreview);

        _hideFolder.Text = "Set folder attributes to hidden";
        _hideFolder.Location = new Point(14, 190);
        _hideFolder.AutoSize = true;
        page.Controls.Add(_hideFolder);

        _hideExe.Text = "Set executable attributes to hidden";
        _hideExe.Location = new Point(300, 190);
        _hideExe.AutoSize = true;
        page.Controls.Add(_hideExe);

        _startWithWindows.Text = "Run client when the computer starts";
        _startWithWindows.Location = new Point(14, 214);
        _startWithWindows.AutoSize = true;
        page.Controls.Add(_startWithWindows);

        page.Controls.Add(Caption("Startup name", 14, 238));
        _startupName.Location = new Point(110, 236);
        _startupName.Width = 180;
        _startupName.PlaceholderText = "RemoteAdmin Client.lnk";
        page.Controls.Add(_startupName);

        _startupFolderRadio.Text = "Startup folder";
        _startupFolderRadio.Location = new Point(296, 238);
        _startupFolderRadio.AutoSize = true;
        _startupFolderRadio.Checked = true;
        page.Controls.Add(_startupFolderRadio);

        _runKeyRadio.Text = "Run key";
        _runKeyRadio.Location = new Point(390, 238);
        _runKeyRadio.AutoSize = true;
        page.Controls.Add(_runKeyRadio);

        _taskRadio.Text = "Scheduled task";
        _taskRadio.Location = new Point(296, 262);
        _taskRadio.AutoSize = true;
        page.Controls.Add(_taskRadio);

        page.Controls.Add(Caption("Delay (s)", 340, 238));
        _startDelay.Location = new Point(400, 236);
        _startDelay.Width = 60;
        _startDelay.Minimum = 0;
        _startDelay.Maximum = 3600;
        _startDelay.Value = 0;
        page.Controls.Add(_startDelay);

        _randomDelay.Text = "± random";
        _randomDelay.Location = new Point(466, 238);
        _randomDelay.AutoSize = true;
        page.Controls.Add(_randomDelay);

        _logToFile.Text = "Log file";
        _logToFile.Location = new Point(340, 262);
        _logToFile.AutoSize = true;
        page.Controls.Add(_logToFile);

        _keepAlive.Text = "Keepalive (restarts the client if it stops, background)";
        _keepAlive.Location = new Point(14, 262);
        _keepAlive.AutoSize = true;
        page.Controls.Add(_keepAlive);

        page.Controls.Add(Caption("Assembly information", 14, 292, true));

        page.Controls.Add(Caption("Product name", 14, 316));
        _productName.Location = new Point(110, 314);
        _productName.Width = 180;
        page.Controls.Add(_productName);

        page.Controls.Add(Caption("Company", 310, 316));
        _company.Location = new Point(380, 314);
        _company.Width = 170;
        page.Controls.Add(_company);

        page.Controls.Add(Caption("Description", 14, 340));
        _description.Location = new Point(110, 338);
        _description.Width = 440;
        page.Controls.Add(_description);

        page.Controls.Add(Caption("Copyright", 14, 364));
        _copyright.Location = new Point(110, 362);
        _copyright.Width = 300;
        page.Controls.Add(_copyright);

        page.Controls.Add(Caption("Version", 420, 364));
        _fileVersion.Location = new Point(470, 362);
        _fileVersion.Width = 80;
        _fileVersion.PlaceholderText = "1.0.0";
        page.Controls.Add(_fileVersion);

        page.Controls.Add(Caption("Icon", 14, 388));
        _iconPath.Location = new Point(110, 386);
        _iconPath.Width = 380;
        page.Controls.Add(_iconPath);

        var browse = new Button { Text = "Browse…", Location = new Point(496, 384), Size = new Size(80, 26) };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Icon|*.ico" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _iconPath.Text = dialog.FileName;
            }
        };
        page.Controls.Add(browse);

        page.Controls.Add(Caption("Signing cert (.pfx)", 14, 414));
        _signingCertificate.Location = new Point(140, 412);
        _signingCertificate.Width = 220;
        page.Controls.Add(_signingCertificate);

        var browseSigning = new Button { Text = "Browse…", Location = new Point(366, 410), Size = new Size(70, 26) };
        browseSigning.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Certificate|*.pfx" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _signingCertificate.Text = dialog.FileName;
            }
        };
        page.Controls.Add(browseSigning);

        page.Controls.Add(Caption("Password", 14, 438));
        _signingPassword.Location = new Point(140, 436);
        _signingPassword.Width = 120;
        _signingPassword.UseSystemPasswordChar = true;
        page.Controls.Add(_signingPassword);

        var importPfx = new Button { Text = "Import pfx…", Location = new Point(270, 434), Size = new Size(85, 24) };
        importPfx.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Client certificate|*.pfx" };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                using var certificate = new X509Certificate2(dialog.FileName, (string?)null, X509KeyStorageFlags.Exportable);
                var output = _output.Text.Trim();
                if (output.Length == 0)
                {
                    Log("Choisis d'abord un dossier de sortie.");
                    return;
                }

                Directory.CreateDirectory(output);
                File.Copy(dialog.FileName, Path.Combine(output, "client.pfx"), true);
                _registerClientCertificate?.Invoke(Certificates.Fingerprint(certificate));
                Log($"client.pfx importé : {Certificates.Fingerprint(certificate)}");
            }
            catch (Exception exception)
            {
                Log("Import impossible : " + exception.Message);
            }
        };
        page.Controls.Add(importPfx);

        _certValidity.Location = new Point(360, 434);
        _certValidity.Width = 80;
        _certValidity.DropDownStyle = ComboBoxStyle.DropDownList;
        _certValidity.Items.AddRange(new object[] { "1 year", "3 years", "5 years" });
        _certValidity.SelectedIndex = 2;
        page.Controls.Add(_certValidity);

        UpdateInstallPreview();
        return page;
    }

    private void UpdateInstallPreview() =>
        _installPreview.Text = $"Preview: {InstallBaseVariable()}\\{InstallSubdirectoryValue}\\{InstallExeNameValue}";

    private string InstallBaseVariable() =>
        _installProgramFiles.Checked ? "%ProgramFiles%"
        : _installSystem.Checked ? "%SystemRoot%"
        : _installRoamingAppData.Checked ? "%APPDATA%"
        : "%LOCALAPPDATA%";

    private string InstallSubdirectoryValue =>
        string.IsNullOrWhiteSpace(_installSubdirectory.Text) ? "RemoteAdminClient" : _installSubdirectory.Text.Trim().Trim('\\');

    private string InstallExeNameValue
    {
        get
        {
            var value = string.IsNullOrWhiteSpace(_installName.Text) ? "RemoteAdmin.Client.exe" : _installName.Text.Trim();
            return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value : value + ".exe";
        }
    }

    private string StartupShortcutNameValue
    {
        get
        {
            var value = string.IsNullOrWhiteSpace(_startupName.Text) ? "RemoteAdmin Client" : _startupName.Text.Trim();
            return value.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? value : value + ".lnk";
        }
    }

    private Panel CreateSummaryPage()
    {
        var page = new Panel { Padding = new Padding(14) };
        page.Controls.Add(Caption("Summary", 14, 12, true));
        page.Controls.Add(Hint("The client.json that will be written plus the build plan.", 14, 34));

        _summary.Location = new Point(14, 64);
        _summary.Size = new Size(560, 330);
        _summary.Multiline = true;
        _summary.ReadOnly = true;
        _summary.ScrollBars = ScrollBars.Both;
        _summary.WordWrap = false;
        _summary.Font = new Font("Consolas", 9f);
        page.Controls.Add(_summary);

        _profile.Location = new Point(14, 400);
        _profile.Width = 140;
        _profile.DropDownStyle = ComboBoxStyle.DropDown;
        var profileMenu = new ContextMenuStrip();
        profileMenu.Items.Add("Export profile…", null, (_, _) => ExportProfile());
        profileMenu.Items.Add("Import profile…", null, (_, _) => ImportProfile());
        _profile.ContextMenuStrip = profileMenu;
        page.Controls.Add(_profile);

        var saveProfile = new Button { Text = "Save profile", Location = new Point(158, 398), Size = new Size(75, 26) };
        saveProfile.Click += (_, _) => SaveProfile();
        page.Controls.Add(saveProfile);

        var loadProfile = new Button { Text = "Load", Location = new Point(237, 398), Size = new Size(50, 26) };
        loadProfile.Click += (_, _) => LoadProfile();
        page.Controls.Add(loadProfile);

        var deleteProfile = new Button { Text = "Delete", Location = new Point(291, 398), Size = new Size(55, 26) };
        deleteProfile.Click += (_, _) => DeleteProfile();
        page.Controls.Add(deleteProfile);

        var duplicateProfile = new Button { Text = "Dup", Location = new Point(524, 398), Size = new Size(40, 26) };
        duplicateProfile.Click += (_, _) => DuplicateProfile();
        page.Controls.Add(duplicateProfile);

        var verifyOutput = new Button { Text = "Verify output", Location = new Point(350, 398), Size = new Size(85, 26) };
        verifyOutput.Click += (_, _) => VerifyOutput();
        page.Controls.Add(verifyOutput);

        var wizard = new Button { Text = "Wizard…", Location = new Point(568, 398), Size = new Size(75, 26) };
        wizard.Click += (_, _) => OpenWizard();
        page.Controls.Add(wizard);

        var openOutput = new Button { Text = "Open folder", Location = new Point(439, 398), Size = new Size(80, 26) };        openOutput.Click += (_, _) =>
        {
            var output = _output.Text.Trim();
            if (Directory.Exists(output))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(output) { UseShellExecute = true });
            }
        };
        page.Controls.Add(openOutput);

        var testExe = new Button { Text = "Test exe…", Location = new Point(14, 430), Size = new Size(90, 26) };
        testExe.Click += (_, _) => TestExecutable();
        page.Controls.Add(testExe);

        var compareProfiles = new Button { Text = "Compare", Location = new Point(110, 430), Size = new Size(80, 26) };
        compareProfiles.Click += (_, _) =>
        {
            using var dialog = new ProfileCompareForm(ProfilesDirectory);
            dialog.ShowDialog(this);
        };
        page.Controls.Add(compareProfiles);

        var buildHistory = new Button { Text = "History", Location = new Point(196, 430), Size = new Size(70, 26) };
        buildHistory.Click += (_, _) =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "builder-history.txt");
            var lines = File.Exists(path)
                ? File.ReadLines(path).Reverse().Take(200).Select(line => line.Split('\t')).ToArray()
                : Array.Empty<string[]>();
            using var dialog = new TextListForm("Build history", new[] { "Date", "Mode", "Output" }, lines);
            dialog.ShowDialog(this);
        };
        page.Controls.Add(buildHistory);

        return page;
    }

    /// <summary>Runs the built agent with --version and shows the output.</summary>
    private void TestExecutable()
    {
        var executable = Path.Combine(_output.Text.Trim(), "RemoteAdmin.Client.exe");
        if (!File.Exists(executable))
        {
            Log("RemoteAdmin.Client.exe introuvable dans le dossier de sortie.");
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo(executable, "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(15_000);
            Log($"Test exe : {output.Trim()}");
        }
        catch (Exception exception)
        {
            Log("Test exe impossible : " + exception.Message);
        }
    }

    /// <summary>Checks that every file expected in a deployable package exists in the output folder.</summary>
    private void VerifyOutput()
    {
        var output = _output.Text.Trim();
        string[] expected =
        {
            "RemoteAdmin.Client.exe", "client.json", "client.pfx", "keepalive.vbs",
            "install-client.vbs", "uninstall-client.vbs", "start-client-hidden.vbs", "agent.sha256"
        };
        var missing = expected.Where(file => !File.Exists(Path.Combine(output, file))).ToArray();
        Log(missing.Length == 0
            ? "Vérification : tous les fichiers attendus sont présents."
            : "Vérification : manquants -> " + string.Join(", ", missing));
    }

    private static string ProfilesDirectory => Path.Combine(AppContext.BaseDirectory, "builder-profiles");

    private void RefreshProfileList()
    {
        var current = _profile.Text;
        _profile.Items.Clear();
        try
        {
            if (Directory.Exists(ProfilesDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(ProfilesDirectory, "*.json").OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
                {
                    _profile.Items.Add(Path.GetFileNameWithoutExtension(file));
                }
            }
        }
        catch
        {
            // Profiles are best effort.
        }

        _profile.Text = current;
    }

    private void SaveProfile()
    {
        var name = _profile.Text.Trim();
        if (name.Length == 0)
        {
            name = PromptForm.Show(this, "Save profile", "Profile name")?.Trim() ?? "";
        }

        if (name.Length == 0)
        {
            return;
        }

        try
        {
            SaveState();
            Directory.CreateDirectory(ProfilesDirectory);
            File.Copy(StatePath, Path.Combine(ProfilesDirectory, name + ".json"), true);
            RefreshProfileList();
            _profile.Text = name;
            Log($"Profil enregistré : {name}");
        }
        catch (Exception exception)
        {
            Log("Profil non enregistré : " + exception.Message);
        }
    }

    private void LoadProfile()
    {
        var name = _profile.Text.Trim();
        var path = Path.Combine(ProfilesDirectory, name + ".json");
        if (name.Length == 0 || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Copy(path, StatePath, true);
            LoadState();
            UpdateSummary();
            Log($"Profil chargé : {name}");
        }
        catch (Exception exception)
        {
            Log("Profil non chargé : " + exception.Message);
        }
    }

    private void ExportProfile()
    {
        var name = _profile.Text.Trim();
        var path = Path.Combine(ProfilesDirectory, name + ".json");
        if (name.Length == 0 || !File.Exists(path))
        {
            Log("Aucun profil à exporter (sélectionne-en un).");
            return;
        }

        using var dialog = new SaveFileDialog { Filter = "JSON file|*.json", FileName = name + ".json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        File.Copy(path, dialog.FileName, true);
        Log($"Profil exporté : {dialog.FileName}");
    }

    private void ImportProfile()
    {
        using var dialog = new OpenFileDialog { Filter = "JSON file|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var name = Path.GetFileNameWithoutExtension(dialog.FileName);
        Directory.CreateDirectory(ProfilesDirectory);
        File.Copy(dialog.FileName, Path.Combine(ProfilesDirectory, name + ".json"), true);
        RefreshProfileList();
        _profile.Text = name;
        Log($"Profil importé : {name}");
    }

    private void DuplicateProfile()
    {
        var name = _profile.Text.Trim();
        var path = Path.Combine(ProfilesDirectory, name + ".json");
        if (name.Length == 0 || !File.Exists(path))
        {
            Log("Aucun profil à dupliquer (sélectionne-en un).");
            return;
        }

        var copyName = name + " (copie)";
        File.Copy(path, Path.Combine(ProfilesDirectory, copyName + ".json"), true);
        RefreshProfileList();
        _profile.Text = copyName;
        Log($"Profil dupliqué : {copyName}");
    }

    private void DeleteProfile()    {
        var name = _profile.Text.Trim();
        var path = Path.Combine(ProfilesDirectory, name + ".json");
        if (name.Length == 0 || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
            RefreshProfileList();
            _profile.Text = "";
            Log($"Profil supprimé : {name}");
        }
        catch (Exception exception)
        {
            Log("Profil non supprimé : " + exception.Message);
        }
    }

    private void UpdateSummary()
    {
        string json;
        try
        {
            json = BuildConfigJson();
        }
        catch (Exception exception)
        {
            json = "ERREUR : " + exception.Message;
        }

        var plan =
            $"Mode      : {_mode.SelectedItem}{Environment.NewLine}" +
            $"Sortie    : {_output.Text}{Environment.NewLine}" +
            $"ZIP       : {(_zip.Checked ? "oui" : "non")}{Environment.NewLine}" +
            $"Lanceur   : {(_launcher.Checked ? "oui" : "non")}{Environment.NewLine}" +
            $"Démarrage : {(_runAfter.Checked ? "oui" : "non")}{Environment.NewLine}" +
            $"Install   : {InstallBaseVariable()}\\{InstallSubdirectoryValue}\\{InstallExeNameValue}{Environment.NewLine}" +
            $"Dossier   : {(_hideFolder.Checked ? "caché" : "visible")} / exe {(_hideExe.Checked ? "caché" : "visible")}{Environment.NewLine}" +
            $"Auto-start: {(_startWithWindows.Checked ? StartupShortcutNameValue : "non")}{Environment.NewLine}" +
            $"Keepalive : {(_keepAlive.Checked ? "oui (arrière-plan, vérification chaque minute)" : "non")}{Environment.NewLine}" +
            $"Certificat: oui (mTLS, client.pfx){Environment.NewLine}" +
            $"Assemblage: {(_productName.Text.Trim().Length > 0 ? _productName.Text.Trim() : "défaut")}" +
            $" / {(_fileVersion.Text.Trim().Length > 0 ? _fileVersion.Text.Trim() : "version par défaut")}" +
            $" / {(_iconPath.Text.Trim().Length > 0 ? Path.GetFileName(_iconPath.Text.Trim()) : "icône par défaut")}{Environment.NewLine}{Environment.NewLine}" +
            $"client.json{Environment.NewLine}-----------{Environment.NewLine}{json}";
        _summary.Text = plan;
    }

    /// <summary>Quick TCP check of every configured host before building.</summary>
    private async Task TestConnectionAsync()
    {
        var hosts = _hosts.Items.Cast<object>().Select(item => item.ToString() ?? "").Where(host => host.Length > 0).ToList();
        if (hosts.Count == 0 && _hostInput.Text.Trim().Length > 0)
        {
            var entry = _hostInput.Text.Trim();
            hosts.Add(entry.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || entry.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
                ? entry
                : EndpointParser.Format(entry, (int)_port.Value));
        }

        if (hosts.Count == 0)
        {
            Log("Test : aucun hôte configuré.");
            return;
        }

        foreach (var host in hosts)
        {
            try
            {
                using var client = new System.Net.Sockets.TcpClient();
                if ((host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
                     || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                    && Uri.TryCreate(host, UriKind.Absolute, out var uri))
                {
                    await client.ConnectAsync(uri.Host, uri.Port).WaitAsync(TimeSpan.FromSeconds(5));
                    Log($"Test {host} : port {uri.Port} joignable.");
                }
                else if (EndpointParser.TryParse(host, out var hostName, out var port))
                {
                    await client.ConnectAsync(hostName, port).WaitAsync(TimeSpan.FromSeconds(5));
                    Log($"Test {host} : port {port} joignable.");
                }
                else
                {
                    Log($"Test : adresse invalide '{host}'.");
                }
            }
            catch (Exception exception)
            {
                Log($"Test {host} : ECHEC ({exception.Message})");
            }
        }
    }

    private void AddHost()    {
        var host = _hostInput.Text.Trim();
        if (host.Length == 0)
        {
            return;
        }

        // Full WebSocket URL: no port appended.
        if (host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            if (!_hosts.Items.Contains(host))
            {
                _hosts.Items.Add(host);
            }

            return;
        }

        var entry = EndpointParser.Format(host, (int)_port.Value);
        if (!_hosts.Items.Contains(entry))
        {
            _hosts.Items.Add(entry);
        }
    }

    /// <summary>Runtime identifier matching the architecture chosen on the Publication page.</summary>
    private string TargetRuntimeIdentifier => _architecture.SelectedIndex switch
    {
        1 => "win-arm64",
        2 => "win-x86",
        _ => "win-x64"
    };

    private void MoveHost(int direction)
    {
        var index = _hosts.SelectedIndex;
        if (index < 0)
        {
            return;
        }

        var newIndex = index + direction;
        if (newIndex < 0 || newIndex >= _hosts.Items.Count)
        {
            return;
        }

        var item = _hosts.Items[index];
        _hosts.Items.RemoveAt(index);
        _hosts.Items.Insert(newIndex, item);
        _hosts.SelectedIndex = newIndex;
    }

    // ---------------------------------------------------------------- build

    private async void BuildClient(object? sender, EventArgs e)
    {
        _build.Enabled = false;
        _log.Clear();
        try
        {
            if (_hosts.Items.Count == 0)
            {
                throw new InvalidOperationException("Ajoutez au moins un hôte de connexion.");
            }

            var output = _output.Text.Trim();
            if (output.Length == 0)
            {
                throw new InvalidOperationException("Choisissez un dossier de sortie.");
            }

            foreach (var warning in ValidateInputs(output))
            {
                Log("⚠ " + warning);
            }

            if (_dryRun.Checked)
            {
                Log("Mode simulation : rien n'est écrit.");
                Log($"Mode      : {_mode.SelectedItem}");
                Log($"Sortie    : {output}");
                Log($"Cible     : {InstallBaseVariable()}\\{InstallSubdirectoryValue}\\{InstallExeNameValue}");
                Log($"Hôtes     : {string.Join(", ", _hosts.Items.Cast<object>().Select(item => item.ToString()))}");
                Log($"client.json :{Environment.NewLine}{BuildConfigJson()}");
                Log("Terminé (simulation).");
                return;
            }

            if (_incrementVersion.Checked)
            {
                IncrementVersion();
            }

            Directory.CreateDirectory(output);
            Log($"Sortie : {output}");

            var mode = _mode.SelectedIndex;
            switch (mode)
            {
                case 2:
                    await CopyExistingAsync(output);
                    break;
                case 3:
                    Log("Mode configuration seule : aucun binaire copié.");
                    break;
                default:
                    await PublishAsync(output, selfContained: mode == 1);
                    break;
            }

            await SignOutputAsync(output);
            VerifyBinaryVersion(output);
            WriteClientConfig(output);
            WriteClientCertificate(output);
            WriteIntegrityRecord(output);
            if (mode != 3)
            {
                if (_launcher.Checked)
                {
                    WriteLauncher(output);
                }

                WriteMinimizedLauncher(output);
                WriteInstallerScripts(output);

                if (_startWithWindows.Checked)
                {
                    WriteAutostartScripts(output);
                }

                if (_keepAlive.Checked)
                {
                    WriteKeepAliveScript(output);
                }

                if (_zip.Checked)
                {
                    CreateZip(output);
                }

                if (_runAfter.Checked)
                {
                    LaunchClient(output);
                }
            }

            Log("Terminé.");
            WriteBuildReport(output);
            RecordBuild(output);
        }
        catch (Exception exception)
        {
            Log("ERREUR : " + exception.Message);
        }
        finally
        {
            _build.Enabled = true;
        }
    }

    /// <summary>Increments the last number of the version field (e.g. 2.0.0 -> 2.0.1).</summary>
    private void IncrementVersion()
    {
        var parts = _fileVersion.Text.Trim().Split('.');
        if (parts.Length == 0 || !int.TryParse(parts[^1], out var last))
        {
            return;
        }

        parts[^1] = (last + 1).ToString();
        _fileVersion.Text = string.Join(".", parts);
        Log($"Version incrémentée : {_fileVersion.Text}");
    }

    /// <summary>Replaces %DATE%, %TIME% and %MACHINE% in a field (when enabled).</summary>
    private string ExpandVariables(string value)
    {
        if (!_expandVariables.Checked || string.IsNullOrEmpty(value))
        {
            return value;
        }

        return value
            .Replace("%DATE%", DateTime.Now.ToString("yyyyMMdd"), StringComparison.OrdinalIgnoreCase)
            .Replace("%TIME%", DateTime.Now.ToString("HHmm"), StringComparison.OrdinalIgnoreCase)
            .Replace("%MACHINE%", Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Non-blocking warnings shown before a build.</summary>
    private IEnumerable<string> ValidateInputs(string output)
    {
        if (_iconPath.Text.Trim().Length > 0 && !File.Exists(_iconPath.Text.Trim()))
        {
            yield return $"Icon not found: {_iconPath.Text.Trim()}";
        }

        if (_signingCertificate.Text.Trim().Length > 0 && !File.Exists(_signingCertificate.Text.Trim()))
        {
            yield return $"Signing certificate not found: {_signingCertificate.Text.Trim()}";
        }

        if (_signingCertificate.Text.Trim().Length > 0 && _signingPassword.Text.Length == 0)
        {
            yield return "Signing certificate set but no password: signing will fail.";
        }

        if (_installProgramFiles.Checked || _installSystem.Checked)
        {
            yield return "The install target is protected: installing will require an UAC prompt on the target.";
        }

        if (!Directory.Exists(output))
        {
            yield return $"Output folder does not exist yet: {output} (it will be created).";
        }

        if (_psk.Text.Trim().Length == 0)
        {
            yield return "No PSK set: anyone reaching the listener can try to connect.";
        }

        if (_mutexEnabled.Checked && _mutex.Text.Trim().Length > 0)
        {
            var mutexName = _mutex.Text.Trim();
            var alreadyExists = false;
            try
            {
                if (Mutex.TryOpenExisting(mutexName, out var existing))
                {
                    existing.Dispose();
                    alreadyExists = true;
                }
            }
            catch
            {
                // Invalid or inaccessible mutex name: not checked here.
            }

            if (alreadyExists)
            {
                yield return $"A mutex named '{mutexName}' already exists on this machine (another agent may use it).";
            }
        }
    }

    /// <summary>Appends the build to builder-history.txt next to server.json.</summary>
    private void RecordBuild(string output)
    {
        try
        {
            var line = $"{DateTime.Now:O}\t{_mode.SelectedItem}\t{output}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "builder-history.txt"), line);
        }
        catch
        {
            // History is best effort.
        }
    }

    private void LogBuildHistory()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "builder-history.txt");
            if (!File.Exists(path))
            {
                return;
            }

            foreach (var line in File.ReadLines(path).Reverse().Take(3))
            {
                Log("Dernier build : " + line.Replace("\t", " · "));
            }
        }
        catch
        {
            // History is best effort.
        }
    }

    private async Task PublishAsync(string output, bool selfContained)
    {
        var project = _project.Text.Trim();
        if (project.Length == 0 || !File.Exists(project))
        {
            throw new FileNotFoundException("Projet client introuvable. Sélectionnez RemoteAdmin.Client.csproj ou utilisez le mode copie.");
        }

        Log($"Publication de {project} ({(selfContained ? "autonome" : "framework-dependent")})…");
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in new[]
                 {
                     "publish", project,
                     "-c", "Release",
                     "-r", TargetRuntimeIdentifier,
                     "--self-contained", selfContained ? "true" : "false",
                     "-p:DebugType=None",
                     "-p:DebugSymbols=false",
                     "-o", output
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (property, value) in AssemblyProperties())
        {
            startInfo.ArgumentList.Add($"-p:{property}={value}");
        }

        if (_verboseLog.Checked)
        {
            startInfo.ArgumentList.Add("-v");
            startInfo.ArgumentList.Add("n");
        }

        if (_singleFile.Checked)
        {
            startInfo.ArgumentList.Add("-p:PublishSingleFile=true");
            startInfo.ArgumentList.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
            if (_compressSingleFile.Checked)
            {
                startInfo.ArgumentList.Add("-p:EnableCompressionInSingleFile=true");
            }
        }

        if (_readyToRun.Checked)
        {
            startInfo.ArgumentList.Add("-p:PublishReadyToRun=true");
        }

        if (_requireAdmin.Checked)
        {
            var manifestPath = Path.Combine(output, "client.manifest");
            File.WriteAllText(manifestPath, BuildManifest("requireAdministrator"));
            startInfo.ArgumentList.Add($"-p:ApplicationManifest={manifestPath}");
            Log("Manifeste d'exécution : requireAdministrator (UAC)");
        }

        Log("dotnet " + string.Join(" ", startInfo.ArgumentList));
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null) Log(eventArgs.Data);
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null) Log(eventArgs.Data);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet publish a échoué (code {process.ExitCode}).");
        }
    }

    /// <summary>MSBuild properties for the assembly metadata fields of the installation page.</summary>
    private IEnumerable<(string Property, string Value)> AssemblyProperties()
    {
        (string, string)[] candidates =
        {
            ("Product", _productName.Text.Trim()),
            ("AssemblyTitle", _productName.Text.Trim()),
            ("Description", _description.Text.Trim()),
            ("Company", _company.Text.Trim()),
            ("Copyright", _copyright.Text.Trim()),
            ("Version", _fileVersion.Text.Trim()),
            ("FileVersion", _fileVersion.Text.Trim()),
            ("InformationalVersion", _buildDate.Checked
                ? $"{(_fileVersion.Text.Trim().Length > 0 ? _fileVersion.Text.Trim() : "2.0.0")}+{DateTime.Now:yyyyMMdd-HHmm}"
                : "")
        };

        foreach (var (property, value) in candidates)
        {
            if (value.Length > 0)
            {
                yield return (property, value);
            }
        }

        if (_iconPath.Text.Trim().Length > 0 && File.Exists(_iconPath.Text.Trim()))
        {
            yield return ("ApplicationIcon", _iconPath.Text.Trim());
        }
    }

    /// <summary>Application manifest requesting the chosen execution level.</summary>
    private static string BuildManifest(string level) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
        "<assembly manifestVersion=\"1.0\" xmlns=\"urn:schemas-microsoft-com:asm.v1\">\r\n" +
        "  <assemblyIdentity version=\"1.0.0.0\" name=\"RemoteAdmin.Client\"/>\r\n" +
        "  <trustInfo xmlns=\"urn:schemas-microsoft-com:asm.v2\">\r\n" +
        "    <security>\r\n" +
        "      <requestedPrivileges xmlns=\"urn:schemas-microsoft-com:asm.v3\">\r\n" +
        $"        <requestedExecutionLevel level=\"{level}\" uiAccess=\"false\" />\r\n" +
        "      </requestedPrivileges>\r\n" +
        "    </security>\r\n" +
        "  </trustInfo>\r\n" +
        "  <application xmlns=\"urn:schemas-microsoft-com:asm.v3\">\r\n" +
        "    <windowsSettings>\r\n" +
        "      <dpiAware xmlns=\"http://schemas.microsoft.com/SMI/2005/WindowsSettings\">true</dpiAware>\r\n" +
        "    </windowsSettings>\r\n" +
        "  </application>\r\n" +
        "</assembly>\r\n";

    private async Task CopyExistingAsync(string output)
    {
        var executable = FindExistingClientExecutable()
                         ?? throw new FileNotFoundException("Aucun client compilé trouvé. Compilez la solution ou utilisez la publication dotnet.");
        var source = Path.GetDirectoryName(executable)!;
        Log($"Copie de {source}…");
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var extension = Path.GetExtension(file);
            if (extension is ".pdb" or ".xml")
            {
                continue;
            }

            File.Copy(file, Path.Combine(output, Path.GetFileName(file)), true);
            Log("  " + Path.GetFileName(file));
        }

        await Task.CompletedTask;
    }

    private string? FindExistingClientExecutable()
    {
        var project = _project.Text.Trim();
        var projectDirectory = project.Length > 0 ? Path.GetDirectoryName(project) : null;
        if (projectDirectory is null)
        {
            return null;
        }

        var candidates = new[]
        {
            Path.Combine(projectDirectory, "bin", "Release", "net8.0-windows", TargetRuntimeIdentifier, "publish", "RemoteAdmin.Client.exe"),
            Path.Combine(projectDirectory, "bin", "Release", "net8.0-windows", "RemoteAdmin.Client.exe"),
            Path.Combine(projectDirectory, "bin", "Debug", "net8.0-windows", "RemoteAdmin.Client.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindClientProject()
    {
        const string relative = @"src\RemoteAdmin.Client\RemoteAdmin.Client.csproj";

        // 1. Fast check: the repository is an ancestor of the current/base directory.
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        // 2. Bounded search below the current directory (repository checked out deeper,
        //    e.g. Documents\ARGUS\windows\src\...).
        try
        {
            var visited = 0;
            var queue = new Queue<(string Path, int Depth)>();
            queue.Enqueue((Directory.GetCurrentDirectory(), 0));
            while (queue.Count > 0 && visited < 1500)
            {
                var (path, depth) = queue.Dequeue();
                visited++;
                var candidate = Path.Combine(path, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                if (depth >= 4)
                {
                    continue;
                }

                foreach (var child in Directory.EnumerateDirectories(path))
                {
                    var name = Path.GetFileName(child);
                    if (name is "bin" or "obj" or ".git" or "node_modules" or "packages" or "AppData")
                    {
                        continue;
                    }

                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    queue.Enqueue((child, depth + 1));
                }
            }
        }
        catch
        {
            // Discovery is best effort; the user can browse for the project.
        }

        return null;
    }

    private string BuildConfigJson()
    {
        var endpoints = _hosts.Items.Cast<object>()
            .Select(item => item.ToString() ?? "")
            .Where(text => text.Length > 0)
            .ToArray();

        var config = new Dictionary<string, object?>
        {
            ["hosts"] = endpoints,
            ["reconnectDelayMs"] = (int)_reconnectDelay.Value
        };

        if (endpoints.Length > 0 && EndpointParser.TryParse(endpoints[0], out var host, out var port))
        {
            // Kept for older agents that only know a single server address.
            config["serverHost"] = host;
            config["serverPort"] = port;
        }

        if (_mutexEnabled.Checked && _mutex.Text.Trim().Length > 0)
        {
            config["mutex"] = _mutex.Text.Trim();
        }

        if (_fingerprint.Text.Trim().Length > 0)
        {
            config["pinnedFingerprint"] = _fingerprint.Text.Trim();
        }

        if (_psk.Text.Trim().Length > 0)
        {
            config["psk"] = _psk.Text.Trim();
        }

        if (_clientProxy.Text.Trim().Length > 0)
        {
            config["proxy"] = _clientProxy.Text.Trim();
        }

        if (_agentPriority.SelectedIndex > 0)
        {
            config["priority"] = _agentPriority.SelectedItem?.ToString();
        }

        if (_expiresAfter.Value > 0)
        {
            config["expiresAfterDays"] = (int)_expiresAfter.Value;
        }

        if (_logToFile.Checked)
        {
            config["logToFile"] = true;
        }

        if (_name.Text.Trim().Length > 0)
        {
            config["name"] = ExpandVariables(_name.Text.Trim());
        }

        return JsonSerializer.Serialize(config, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    }

    private void WriteClientConfig(string output)
    {
        File.WriteAllText(Path.Combine(output, "client.json"), BuildConfigJson());
        Log("client.json écrit.");
    }

    /// <summary>Signs the published agent with the optional Authenticode certificate.</summary>
    private async Task SignOutputAsync(string output)
    {
        var certificate = _signingCertificate.Text.Trim();
        if (certificate.Length == 0)
        {
            return;
        }

        var executable = Path.Combine(output, "RemoteAdmin.Client.exe");
        if (!File.Exists(certificate) || !File.Exists(executable))
        {
            Log("Signature ignorée : certificat ou exécutable introuvable.");
            return;
        }

        var scriptPath = Path.Combine(Path.GetTempPath(), $"argus-sign-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(
            scriptPath,
            "$password = $env:ARGUS_SIGN_PASSWORD\r\n" +
            "$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new('" + certificate.Replace("'", "''") + "', $password)\r\n" +
            "$result = Set-AuthenticodeSignature -FilePath '" + executable.Replace("'", "''") + "' -Certificate $cert -HashAlgorithm SHA256\r\n" +
            "Write-Output $result.Status\r\n");

        try
        {
            var startInfo = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.Environment["ARGUS_SIGN_PASSWORD"] = _signingPassword.Text;
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start powershell.exe");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            await process.WaitForExitAsync();
            Log($"Signature : {stdout.Trim()} {stderr.Trim()}".Trim());
        }
        finally
        {
            try
            {
                File.Delete(scriptPath);
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }
    }

    /// <summary>Records the SHA-256 of the shipped executable so the agent can detect a modified binary.</summary>
    private void WriteIntegrityRecord(string output)
    {
        var executable = Path.Combine(output, "RemoteAdmin.Client.exe");
        if (!File.Exists(executable))
        {
            Log("agent.sha256 ignoré : RemoteAdmin.Client.exe absent.");
            return;
        }

        using var stream = File.OpenRead(executable);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        File.WriteAllText(Path.Combine(output, "agent.sha256"), hash);
        Log("agent.sha256 écrit.");
    }

    /// <summary>Creates (or reuses) the per-client certificate and registers it with the server.</summary>
    private void WriteClientCertificate(string output)
    {
        var path = Path.Combine(output, "client.pfx");
        X509Certificate2 certificate;
        if (File.Exists(path))
        {
            certificate = new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
            if (_clientAuthority is not null && !Certificates.ChainsTo(certificate, _clientAuthority))
            {
                certificate.Dispose();
                certificate = Certificates.CreateClientCertificateSignedBy(_clientAuthority);
                File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
                Log("client.pfx re-signé par la CA interne.");
            }
            else
            {
                Log("client.pfx existant réutilisé.");
            }
        }
        else
        {
            var validityYears = _certValidity.SelectedIndex switch { 0 => 1, 1 => 3, _ => 5 };
            certificate = _clientAuthority is not null
                ? Certificates.CreateClientCertificateSignedBy(_clientAuthority, "CN=Argus Client", validityYears)
                : Certificates.CreateClientCertificate("CN=RemoteAdmin Client", validityYears);
            File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
            Log(_clientAuthority is not null
                ? "client.pfx créé (signé par la CA interne)."
                : "client.pfx créé (certificat client mTLS).");
        }

        using (certificate)
        {
            var fingerprint = Certificates.Fingerprint(certificate);
            if (_clientAuthority is null)
            {
                _registerClientCertificate?.Invoke(fingerprint);
            }

            Log($"Empreinte du certificat client : {fingerprint}");
        }
    }

    private void WriteLauncher(string output)
    {
        var script = "' Lance RemoteAdmin Client avec une fenetre (mode debug).\r\n" +
                     "Option Explicit\r\n" +
                     "Dim shell, fso, folder\r\n" +
                     "Set shell = CreateObject(\"WScript.Shell\")\r\n" +
                     "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
                     "folder = fso.GetParentFolderName(WScript.ScriptFullName)\r\n" +
                     "shell.CurrentDirectory = folder\r\n" +
                     "shell.Run \"\"\"\" & folder & \"\\" + InstallExeNameValue + "\" & \"\"\"\", 1, False\r\n";
        File.WriteAllText(Path.Combine(output, "start-client.vbs"), script);
        Log("start-client.vbs créé.");
    }

    private void WriteAutostartScripts(string output)
    {
        var launchTarget = _keepAlive.Checked ? "keepalive.vbs" : "start-client-hidden.vbs";
        var shortcutName = StartupShortcutNameValue;
        var runKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Argus Client";
        var installBody = _runKeyRadio.Checked
            ? "shell.RegWrite \"" + runKey + "\", \"\"\"\" & wscriptExe & \"\"\"\" & \" \" & \"\"\"\" & folder & \"\\" + launchTarget + "\"\"\"\", \"REG_SZ\"\r\n" +
              "WScript.Echo \"Autostart installe (cle Run).\"\r\n"
            : "Set lnk = shell.CreateShortcut(startup & \"\\" + shortcutName + "\")\r\n" +
              "lnk.TargetPath = wscriptExe\r\n" +
              "lnk.Arguments = \"\"\"\" & folder & \"\\" + launchTarget + "\"\"\"\"\r\n" +
              "lnk.WorkingDirectory = folder\r\n" +
              "lnk.WindowStyle = 7\r\n" +
              "lnk.Description = \"RemoteAdmin Client\"\r\n" +
              "lnk.Save\r\n" +
              "WScript.Echo \"Autostart installe : \" & startup & \"\\" + shortcutName + "\"\r\n";

        var installVbs = "' Installe " + launchTarget + " au demarrage de session.\r\n" +
                         "Option Explicit\r\n" +
                         "Dim shell, fso, folder, startup, wscriptExe, lnk\r\n" +
                         "Set shell = CreateObject(\"WScript.Shell\")\r\n" +
                         "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
                         "folder = fso.GetParentFolderName(WScript.ScriptFullName)\r\n" +
                         "startup = shell.SpecialFolders(\"Startup\")\r\n" +
                         "wscriptExe = shell.ExpandEnvironmentStrings(\"%SystemRoot%\") & \"\\System32\\wscript.exe\"\r\n" +
                         "\r\n" +
                         installBody;
        File.WriteAllText(Path.Combine(output, "install-autostart.vbs"), installVbs);

        var remove = "' Retire RemoteAdmin Client du demarrage de session.\r\n" +
                     "Option Explicit\r\n" +
                     "Dim shell, fso, startup, path\r\n" +
                     "Set shell = CreateObject(\"WScript.Shell\")\r\n" +
                     "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
                     "startup = shell.SpecialFolders(\"Startup\")\r\n" +
                     "path = startup & \"\\" + shortcutName + "\"\r\n" +
                     "If fso.FileExists(path) Then\r\n" +
                     "    fso.DeleteFile path, True\r\n" +
                     "End If\r\n" +
                     "On Error Resume Next\r\n" +
                     "shell.RegDelete \"" + runKey + "\"\r\n" +
                     "On Error GoTo 0\r\n" +
                     "WScript.Echo \"Autostart retire.\"\r\n";
        File.WriteAllText(Path.Combine(output, "remove-autostart.vbs"), remove);
        Log($"install-autostart.vbs / remove-autostart.vbs créés (cible : {launchTarget}, méthode : {(_runKeyRadio.Checked ? "clé Run" : "dossier Démarrage")}).");
    }

    private void WriteMinimizedLauncher(string output)
    {
        var exeName = InstallExeNameValue;
        var hidden = "' Lance RemoteAdmin Client en arriere-plan (aucune fenetre).\r\n" +
                     "Option Explicit\r\n" +
                     "Dim shell, fso, folder\r\n" +
                     "Set shell = CreateObject(\"WScript.Shell\")\r\n" +
                     "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
                     "folder = fso.GetParentFolderName(WScript.ScriptFullName)\r\n" +
                     "shell.CurrentDirectory = folder\r\n" +
                     "shell.Run \"\"\"\" & folder & \"\\" + exeName + "\" & \"\"\"\", 0, False\r\n";
        File.WriteAllText(Path.Combine(output, "start-client-hidden.vbs"), hidden);
        Log("start-client-hidden.vbs créé.");
    }

    private void WriteKeepAliveScript(string output)
    {
        var exeName = InstallExeNameValue;
        var hidden = "' Keepalive RemoteAdmin Client : verifie chaque minute que l'agent tourne\r\n" +
                     "' et le relance en arriere-plan (aucune fenetre) si besoin.\r\n" +
                     "Option Explicit\r\n" +
                     "Dim shell, fso, folder, exe, wmi\r\n" +
                     "Set shell = CreateObject(\"WScript.Shell\")\r\n" +
                     "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
                     "folder = fso.GetParentFolderName(WScript.ScriptFullName)\r\n" +
                     "exe = folder & \"\\" + exeName + "\"\r\n" +
                     "shell.CurrentDirectory = folder\r\n" +
                     "Set wmi = GetObject(\"winmgmts:\\\\.\\root\\cimv2\")\r\n" +
                     "\r\n" +
                     "Do\r\n" +
                     "    If Not IsClientRunning() Then\r\n" +
                     "        shell.Run \"\"\"\" & exe & \"\"\"\", 0, False\r\n" +
                     "    End If\r\n" +
                     "    WScript.Sleep 60000\r\n" +
                     "Loop\r\n" +
                     "\r\n" +
                     "Function IsClientRunning()\r\n" +
                     "    Dim processes\r\n" +
                     "    IsClientRunning = False\r\n" +
                     "    Set processes = wmi.ExecQuery(\"SELECT ProcessId FROM Win32_Process WHERE Name = '" + exeName + "'\")\r\n" +
                     "    If processes.Count > 0 Then\r\n" +
                     "        IsClientRunning = True\r\n" +
                     "    End If\r\n" +
                     "End Function\r\n";
        File.WriteAllText(Path.Combine(output, "keepalive.vbs"), hidden);
        Log("keepalive.vbs créé.");
    }

    private void WriteInstallerScripts(string output)
    {
        var install = FillScript(ReadResourceScript("install-client.vbs"));
        var extra = "";
        if (_hideFolder.Checked)
        {
            extra += "shell.Run \"attrib +h \"\"\" & target & \"\"\"\", 0, True\r\n";
        }

        if (_hideExe.Checked)
        {
            extra += "shell.Run \"attrib +h \"\"\" & target & \"\\" + InstallExeNameValue + "\"\"\", 0, True\r\n";
        }

        install = install.Replace("@@HIDE_EXTRA@@", extra);
        File.WriteAllText(Path.Combine(output, "install-client.vbs"), install);
        File.WriteAllText(Path.Combine(output, "uninstall-client.vbs"), FillScript(ReadResourceScript("uninstall-client.vbs")));
        File.WriteAllText(Path.Combine(output, "rollback-client.vbs"), FillScript(ReadResourceScript("rollback-client.vbs")));
        Log("install-client.vbs / uninstall-client.vbs / rollback-client.vbs créés.");
    }

    /// <summary>Replaces the installation tokens of a script template with the current page values.</summary>
    private string FillScript(string template) => template
        .Replace("\r\n", "\n")
        .Replace("@@BASEVAR@@", EscapeVbs(InstallBaseVariable()))
        .Replace("@@SUBDIR@@", EscapeVbs(InstallSubdirectoryValue))
        .Replace("@@EXE@@", EscapeVbs(InstallExeNameValue))
        .Replace("@@SHORTCUT@@", EscapeVbs(StartupShortcutNameValue))
        .Replace("@@START_DELAY@@", _startDelay.Value > 0
            ? (_randomDelay.Checked
                ? $"Randomize\nWScript.Sleep Int({(_startDelay.Value * 1000):0} * Rnd())"
                : $"WScript.Sleep {(_startDelay.Value * 1000):0}")
            : "")
        .Replace("@@WAIT_NETWORK@@", _waitForNetwork.Checked
            ? "Dim netTries\nnetTries = 0\nDo While netTries < 30\n    If shell.Run(\"ping -n 1 -w 1000 8.8.8.8\", 0, True) = 0 Then Exit Do\n    WScript.Sleep 2000\n    netTries = netTries + 1\nLoop"
            : "")
        .Replace("@@AUTOSTART@@", BuildAutostartBlock())
        .Replace("@@FORCE_ELEVATION@@", _requireAdmin.Checked ? "True" : "False")
        .Replace("\n", "\r\n");

    /// <summary>Startup shortcut (default), HKCU Run key value, or a logon scheduled task.</summary>
    private string BuildAutostartBlock()
    {
        if (_taskRadio.Checked)
        {
            // "/rl highest": the task runs at logon with administrator rights, without a UAC prompt.
            var highest = _requireAdmin.Checked ? " /rl highest" : "";
            return "shell.Run \"schtasks /create /f /tn \"\"Argus Client\"\" /tr \"\"wscript.exe \\\"\"\" & keepAlive & \"\\\"\"\"" + highest + " /sc onlogon\", 0, True";
        }

        return _runKeyRadio.Checked
            ? "shell.RegWrite \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\\Argus Client\", \"\"\"\" & wscriptExe & \"\"\"\" & \" \" & \"\"\"\" & keepAlive & \"\"\"\", \"REG_SZ\""
            : "Set lnk = shell.CreateShortcut(startup & \"\\" + StartupShortcutNameValue + "\")\n" +
              "lnk.TargetPath = wscriptExe\n" +
              "lnk.Arguments = \"\"\"\" & keepAlive & \"\"\"\"\n" +
              "lnk.WorkingDirectory = target\n" +
              "lnk.WindowStyle = 7\n" +
              "lnk.Description = \"RemoteAdmin Client\"\n" +
              "lnk.Save";
    }

    /// <summary>
    /// Guided configuration: asks three questions (profile, server, autostart) and applies
    /// them to the existing controls - the operator can still adjust everything afterwards.
    /// </summary>
    private void OpenWizard()
    {
        using var wizard = new BuilderWizardForm(
            _hostInput.Text.Trim(),
            (int)_port.Value,
            _hideExe.Checked,
            _taskRadio.Checked ? "task" : _runKeyRadio.Checked ? "runkey" : "startup");
        if (wizard.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (wizard.ServerHost.Length > 0)
        {
            _hostInput.Text = wizard.ServerHost;
            _port.Value = Math.Clamp(wizard.ServerPort, (int)_port.Minimum, (int)_port.Maximum);
            AddHost();
        }

        switch (wizard.Profile)
        {
            case "Discreet":
                _hideFolder.Checked = true;
                _hideExe.Checked = true;
                _requireAdmin.Checked = false;
                _randomDelay.Checked = true;
                break;

            case "Stealth":
                _hideFolder.Checked = true;
                _hideExe.Checked = true;
                _requireAdmin.Checked = false;
                _randomDelay.Checked = true;
                _startDelay.Value = Math.Clamp(30, _startDelay.Minimum, _startDelay.Maximum);
                _waitForNetwork.Checked = true;
                _logToFile.Checked = false;
                break;

            default: // Standard
                _hideFolder.Checked = false;
                _hideExe.Checked = false;
                _requireAdmin.Checked = true;
                _randomDelay.Checked = false;
                break;
        }

        _startWithWindows.Checked = true;
        _startupFolderRadio.Checked = wizard.Autostart == "startup";
        _runKeyRadio.Checked = wizard.Autostart == "runkey";
        _taskRadio.Checked = wizard.Autostart == "task";
        Log($"Wizard applied: {wizard.Profile} profile, autostart {wizard.Autostart}.");
    }

    /// <summary>Doubles the quotes so a value can be embedded in a VBScript string literal.</summary>
    private static string EscapeVbs(string value) => (value ?? "").Replace("\"", "\"\"");

    /// <summary>Reads a script embedded as a resource, so the builder and the deployed files never diverge.</summary>
    private static string ReadResourceScript(string fileName)
    {
        using var stream = typeof(ClientBuilderForm).Assembly
                               .GetManifestResourceStream($"RemoteAdmin.Server.Resources.{fileName}")
                           ?? throw new FileNotFoundException($"Ressource introuvable : {fileName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Warns when the published agent does not carry the dashboard's version.</summary>
    private void VerifyBinaryVersion(string output)
    {
        var executable = Path.Combine(output, "RemoteAdmin.Client.exe");
        if (!File.Exists(executable))
        {
            return;
        }

        try
        {
            var version = FileVersionInfo.GetVersionInfo(executable).ProductVersion ?? "";
            Log(version.StartsWith(Versions.Agent, StringComparison.Ordinal)
                ? $"Version du binaire : {version}"
                : $"⚠ Le binaire publié est en version '{version}' alors que le serveur attend {Versions.Agent}.");
        }
        catch (Exception exception)
        {
            Log("Version non vérifiée : " + exception.Message);
        }
    }

    /// <summary>Writes a JSON report of the generated package for traceability.</summary>
    private void WriteBuildReport(string output)
    {
        try
        {
            var files = Directory.EnumerateFiles(output)
                .Select(file =>
                {
                    var info = new FileInfo(file);
                    string hash;
                    try
                    {
                        using var stream = File.OpenRead(file);
                        hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                    }
                    catch
                    {
                        hash = "";
                    }

                    return new { name = info.Name, size = info.Length, sha256 = hash };
                })
                .OrderBy(entry => entry.name)
                .ToArray();
            var report = new
            {
                generated = DateTimeOffset.Now,
                output,
                executable = InstallExeNameValue,
                installTarget = InstallBaseVariable() + "\\" + InstallSubdirectoryValue,
                hosts = _hosts.Items.Cast<object>().Select(item => item.ToString()).ToArray(),
                requireAdministrator = _requireAdmin.Checked,
                files
            };
            File.WriteAllText(
                Path.Combine(output, "build-report.json"),
                JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            Log("build-report.json écrit.");
            SignReport(Path.Combine(output, "build-report.json"));
        }
        catch (Exception exception)
        {
            Log("Rapport non écrit : " + exception.Message);
        }
    }

    /// <summary>Writes build-report.sig (RSA PKCS#1 SHA-256) when a signing certificate is configured.</summary>
    private void SignReport(string reportPath)
    {
        var certificatePath = _signingCertificate.Text.Trim();
        if (certificatePath.Length == 0 || !File.Exists(certificatePath) || !File.Exists(reportPath))
        {
            return;
        }

        try
        {
            using var certificate = new X509Certificate2(certificatePath, _signingPassword.Text, X509KeyStorageFlags.Exportable);
            using var key = certificate.GetRSAPrivateKey();
            if (key is null)
            {
                Log("Rapport non signé : le certificat n'a pas de clé privée RSA.");
                return;
            }

            var signature = key.SignData(
                File.ReadAllBytes(reportPath),
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(reportPath)!, "build-report.sig"), Convert.ToBase64String(signature));
            Log("build-report.sig écrit (SHA-256/RSA).");
        }
        catch (Exception exception)
        {
            Log("Rapport non signé : " + exception.Message);
        }
    }

    private void CreateZip(string output)
    {
        var trimmed = output.TrimEnd(Path.DirectorySeparatorChar);
        var name = _archiveName.Text.Trim();
        if (name.Length == 0)
        {
            name = Path.GetFileName(trimmed);
        }

        if (_versionInName.Checked && _fileVersion.Text.Trim().Length > 0)
        {
            name += "-" + _fileVersion.Text.Trim();
        }

        var zipPath = Path.Combine(Path.GetDirectoryName(trimmed) ?? trimmed, name + ".zip");
        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        ZipFile.CreateFromDirectory(output, zipPath);
        Log($"Archive créée : {zipPath}");
        using var stream = File.OpenRead(zipPath);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        File.WriteAllText(zipPath + ".sha256", hash);
        Log($"SHA-256 : {hash}");
    }

    private void LaunchClient(string output)
    {
        var executable = Path.Combine(output, "RemoteAdmin.Client.exe");
        if (!File.Exists(executable))
        {
            Log("RemoteAdmin.Client.exe introuvable, démarrage ignoré.");
            return;
        }

        Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = output, UseShellExecute = true });
        Log("Client démarré.");
    }

    private void Log(string message)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => Log(message));
            return;
        }

        if (_log.TextLength > 200_000)
        {
            _log.Clear();
        }

        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }

    // ---------------------------------------------------------------- persistence

    private sealed class BuilderState
    {
        public string? Name { get; set; }
        public bool MutexEnabled { get; set; }
        public string? Mutex { get; set; }
        public string[] Hosts { get; set; } = Array.Empty<string>();
        public int ReconnectDelayMs { get; set; } = 5000;
        public string? OutputPath { get; set; }
        public string? ProjectPath { get; set; }
        public int Mode { get; set; }
        public bool SingleFile { get; set; } = true;
        public bool Zip { get; set; }
        public bool Launcher { get; set; }
        public bool RunAfter { get; set; }
        public bool StartWithWindows { get; set; }
        public bool KeepAlive { get; set; }
        public bool HideFolder { get; set; }
        public bool HideExe { get; set; }
        public bool RequireAdmin { get; set; }
        public int InstallLocation { get; set; }
        public string? InstallSubdirectory { get; set; }
        public string? InstallName { get; set; }
        public string? StartupName { get; set; }
        public int AutostartMethod { get; set; }
        public string? Proxy { get; set; }
        public int StartDelay { get; set; }
        public string? ArchiveName { get; set; }
        public bool VersionInName { get; set; }
        public bool DryRun { get; set; }
        public bool VerboseLog { get; set; }
        public bool WaitForNetwork { get; set; }
        public int AgentPriority { get; set; }
        public bool CompressSingleFile { get; set; }
        public bool ReadyToRun { get; set; }
        public bool IncrementVersion { get; set; }
        public bool BuildDate { get; set; }
        public bool ExpandVariables { get; set; }
        public int ExpiresAfterDays { get; set; }
        public bool LogToFile { get; set; }
        public string? ProductName { get; set; }
        public string? Description { get; set; }
        public string? Company { get; set; }
        public string? Copyright { get; set; }
        public string? FileVersion { get; set; }
        public string? IconPath { get; set; }
    }

    private static string StatePath => Path.Combine(AppContext.BaseDirectory, "client-builder.json");

    /// <summary>Restores the last builder values so the same client can be rebuilt later.</summary>
    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath))
            {
                return;
            }

            var state = JsonSerializer.Deserialize<BuilderState>(File.ReadAllText(StatePath), ProtocolJson.Options);
            if (state is null)
            {
                return;
            }

            _name.Text = state.Name ?? "";
            _mutex.Text = state.Mutex ?? "";
            _mutexEnabled.Checked = state.MutexEnabled;
            _mutex.Enabled = state.MutexEnabled;
            _hosts.Items.Clear();
            foreach (var host in state.Hosts ?? Array.Empty<string>())
            {
                if (host.Length > 0)
                {
                    _hosts.Items.Add(host);
                }
            }

            _reconnectDelay.Value = Math.Clamp(state.ReconnectDelayMs, (int)_reconnectDelay.Minimum, (int)_reconnectDelay.Maximum);
            if (!string.IsNullOrWhiteSpace(state.OutputPath))
            {
                _output.Text = state.OutputPath;
            }

            if (!string.IsNullOrWhiteSpace(state.ProjectPath))
            {
                _project.Text = state.ProjectPath;
            }

            if (state.Mode >= 0 && state.Mode < _mode.Items.Count)
            {
                _mode.SelectedIndex = state.Mode;
            }

            _singleFile.Checked = state.SingleFile;
            _zip.Checked = state.Zip;
            _launcher.Checked = state.Launcher;
            _runAfter.Checked = state.RunAfter;
            _startWithWindows.Checked = state.StartWithWindows;
            _keepAlive.Checked = state.KeepAlive;
            _hideFolder.Checked = state.HideFolder;
            _hideExe.Checked = state.HideExe;
            _requireAdmin.Checked = state.RequireAdmin;

            var radio = state.InstallLocation switch
            {
                1 => _installRoamingAppData,
                2 => _installProgramFiles,
                3 => _installSystem,
                _ => _installLocalAppData
            };
            radio.Checked = true;

            _installSubdirectory.Text = state.InstallSubdirectory ?? "";
            _installName.Text = state.InstallName ?? "";
            _startupName.Text = state.StartupName ?? "";
            _runKeyRadio.Checked = state.AutostartMethod == 1;
            _startupFolderRadio.Checked = state.AutostartMethod != 1;
            _clientProxy.Text = state.Proxy ?? "";
            _startDelay.Value = Math.Clamp(state.StartDelay, 0, 3600);
            _archiveName.Text = state.ArchiveName ?? "";
            _versionInName.Checked = state.VersionInName;
            _dryRun.Checked = state.DryRun;
            _verboseLog.Checked = state.VerboseLog;
            _waitForNetwork.Checked = state.WaitForNetwork;
            _agentPriority.SelectedIndex = Math.Clamp(state.AgentPriority, 0, _agentPriority.Items.Count - 1);
            _compressSingleFile.Checked = state.CompressSingleFile;
            _readyToRun.Checked = state.ReadyToRun;
            _incrementVersion.Checked = state.IncrementVersion;
            _buildDate.Checked = state.BuildDate;
            _expandVariables.Checked = state.ExpandVariables;
            _expiresAfter.Value = Math.Clamp(state.ExpiresAfterDays, 0, 3650);
            _logToFile.Checked = state.LogToFile;
            _productName.Text = state.ProductName ?? "";
            _description.Text = state.Description ?? "";
            _company.Text = state.Company ?? "";
            _copyright.Text = state.Copyright ?? "";
            _fileVersion.Text = state.FileVersion ?? "";
            _iconPath.Text = state.IconPath ?? "";
            UpdateInstallPreview();
        }
        catch
        {
            // Corrupt state file: keep the defaults.
        }
    }

    /// <summary>Saves the builder values when the dialog closes.</summary>
    private void SaveState()
    {
        try
        {
            var state = new BuilderState
            {
                Name = _name.Text,
                MutexEnabled = _mutexEnabled.Checked,
                Mutex = _mutex.Text,
                Hosts = _hosts.Items.Cast<object>()
                    .Select(item => item.ToString() ?? "")
                    .Where(host => host.Length > 0)
                    .ToArray(),
                ReconnectDelayMs = (int)_reconnectDelay.Value,
                OutputPath = _output.Text,
                ProjectPath = _project.Text,
                Mode = _mode.SelectedIndex,
                SingleFile = _singleFile.Checked,
                Zip = _zip.Checked,
                Launcher = _launcher.Checked,
                RunAfter = _runAfter.Checked,
                StartWithWindows = _startWithWindows.Checked,
                KeepAlive = _keepAlive.Checked,
                HideFolder = _hideFolder.Checked,
                HideExe = _hideExe.Checked,
                RequireAdmin = _requireAdmin.Checked,
                InstallLocation = _installProgramFiles.Checked ? 2 : _installSystem.Checked ? 3 : _installRoamingAppData.Checked ? 1 : 0,
                InstallSubdirectory = _installSubdirectory.Text,
                InstallName = _installName.Text,
                StartupName = _startupName.Text,
                AutostartMethod = _runKeyRadio.Checked ? 1 : 0,
                Proxy = _clientProxy.Text,
                StartDelay = (int)_startDelay.Value,
                ArchiveName = _archiveName.Text,
                VersionInName = _versionInName.Checked,
                DryRun = _dryRun.Checked,
                VerboseLog = _verboseLog.Checked,
                WaitForNetwork = _waitForNetwork.Checked,
                AgentPriority = _agentPriority.SelectedIndex,
                CompressSingleFile = _compressSingleFile.Checked,
                ReadyToRun = _readyToRun.Checked,
                IncrementVersion = _incrementVersion.Checked,
                BuildDate = _buildDate.Checked,
                ExpandVariables = _expandVariables.Checked,
                ExpiresAfterDays = (int)_expiresAfter.Value,
                LogToFile = _logToFile.Checked,
                ProductName = _productName.Text,
                Description = _description.Text,
                Company = _company.Text,
                Copyright = _copyright.Text,
                FileVersion = _fileVersion.Text,
                IconPath = _iconPath.Text
            };
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            File.WriteAllText(StatePath, json);
        }
        catch
        {
            // Saving the state is best effort.
        }
    }
}
