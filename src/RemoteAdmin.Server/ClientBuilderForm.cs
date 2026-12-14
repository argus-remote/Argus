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

    // Publication
    private readonly TextBox _project = new();
    private readonly TextBox _output = new();
    private readonly ComboBox _mode = new();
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
    private readonly TextBox _productName = new();
    private readonly TextBox _description = new();
    private readonly TextBox _company = new();
    private readonly TextBox _copyright = new();
    private readonly TextBox _fileVersion = new();
    private readonly TextBox _iconPath = new();
    private readonly Label _installPreview = new();
    private readonly Action<string>? _registerClientCertificate;

    // Layout
    private readonly FlowLayoutPanel _sections = new();
    private readonly Panel _content = new();
    private readonly Button _build = new();
    private readonly TextBox _log = new();
    private readonly TextBox _summary = new();
    private readonly Button[] _navButtons;
    private readonly Panel[] _pages;

    public ClientBuilderForm(int port, string? psk, string fingerprint, Action<string>? registerClientCertificate = null)
    {
        _registerClientCertificate = registerClientCertificate;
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
        FormClosing += (_, _) => SaveState();
        ShowSection(0);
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
        _mutexEnabled.CheckedChanged += (_, _) => _mutex.Enabled = _mutexEnabled.Checked;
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

        return page;
    }

    private Panel CreateConnectionPage(int port, string? psk, string fingerprint)
    {
        var page = new Panel { Padding = new Padding(14) };
        page.Controls.Add(Caption("Connection hosts", 14, 12, true));
        page.Controls.Add(Hint("The agent tries each host in order and starts over after a failure.", 14, 34));

        _hosts.Location = new Point(14, 62);
        _hosts.Size = new Size(330, 140);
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
        _installName.Width = 360;
        _installName.PlaceholderText = "RemoteAdmin.Client.exe";
        _installName.TextChanged += (_, _) => UpdateInstallPreview();
        page.Controls.Add(_installName);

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
        _startupName.Width = 220;
        _startupName.PlaceholderText = "RemoteAdmin Client.lnk";
        page.Controls.Add(_startupName);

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
        _summary.Size = new Size(560, 370);
        _summary.Multiline = true;
        _summary.ReadOnly = true;
        _summary.ScrollBars = ScrollBars.Both;
        _summary.WordWrap = false;
        _summary.Font = new Font("Consolas", 9f);
        page.Controls.Add(_summary);
        return page;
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

    private void AddHost()
    {
        var host = _hostInput.Text.Trim();
        if (host.Length == 0)
        {
            return;
        }

        var entry = EndpointParser.Format(host, (int)_port.Value);
        if (!_hosts.Items.Contains(entry))
        {
            _hosts.Items.Add(entry);
        }
    }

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

            WriteClientConfig(output);
            WriteClientCertificate(output);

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
                     "-r", "win-x64",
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

        if (_singleFile.Checked)
        {
            startInfo.ArgumentList.Add("-p:PublishSingleFile=true");
            startInfo.ArgumentList.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
        }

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
            ("FileVersion", _fileVersion.Text.Trim())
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
            Path.Combine(projectDirectory, "bin", "Release", "net8.0-windows", "RemoteAdmin.Client.exe"),
            Path.Combine(projectDirectory, "bin", "Debug", "net8.0-windows", "RemoteAdmin.Client.exe"),
            Path.Combine(projectDirectory, "bin", "Release", "net8.0-windows", "win-x64", "publish", "RemoteAdmin.Client.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindClientProject()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "RemoteAdmin.sln")))
                {
                    var project = Path.Combine(directory.FullName, "src", "RemoteAdmin.Client", "RemoteAdmin.Client.csproj");
                    if (File.Exists(project))
                    {
                        return project;
                    }
                }

                directory = directory.Parent;
            }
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

        if (_name.Text.Trim().Length > 0)
        {
            config["name"] = _name.Text.Trim();
        }

        return JsonSerializer.Serialize(config, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    }

    private void WriteClientConfig(string output)
    {
        File.WriteAllText(Path.Combine(output, "client.json"), BuildConfigJson());
        Log("client.json écrit.");
    }

    /// <summary>Creates (or reuses) the per-client certificate and registers it with the server.</summary>
    private void WriteClientCertificate(string output)
    {
        var path = Path.Combine(output, "client.pfx");
        X509Certificate2 certificate;
        if (File.Exists(path))
        {
            certificate = new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
            Log("client.pfx existant réutilisé.");
        }
        else
        {
            certificate = Certificates.CreateClientCertificate();
            File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
            Log("client.pfx créé (certificat client mTLS).");
        }

        using (certificate)
        {
            var fingerprint = Certificates.Fingerprint(certificate);
            _registerClientCertificate?.Invoke(fingerprint);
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
        var installVbs = "' Installe " + launchTarget + " au demarrage de session.\r\n" +
                         "Option Explicit\r\n" +
                         "Dim shell, fso, folder, startup, lnk\r\n" +
                         "Set shell = CreateObject(\"WScript.Shell\")\r\n" +
                         "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
                         "folder = fso.GetParentFolderName(WScript.ScriptFullName)\r\n" +
                         "startup = shell.SpecialFolders(\"Startup\")\r\n" +
                         "\r\n" +
                         "Set lnk = shell.CreateShortcut(startup & \"\\" + shortcutName + "\")\r\n" +
                         "lnk.TargetPath = shell.ExpandEnvironmentStrings(\"%SystemRoot%\") & \"\\System32\\wscript.exe\"\r\n" +
                         "lnk.Arguments = \"\"\"\" & folder & \"\\" + launchTarget + "\"\"\"\"\r\n" +
                         "lnk.WorkingDirectory = folder\r\n" +
                         "lnk.WindowStyle = 7\r\n" +
                         "lnk.Description = \"RemoteAdmin Client\"\r\n" +
                         "lnk.Save\r\n" +
                         "WScript.Echo \"Autostart installe : \" & startup & \"\\" + shortcutName + "\"\r\n";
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
                     "    WScript.Echo \"Autostart retire.\"\r\n" +
                     "Else\r\n" +
                     "    WScript.Echo \"Aucun autostart a retirer.\"\r\n" +
                     "End If\r\n";
        File.WriteAllText(Path.Combine(output, "remove-autostart.vbs"), remove);
        Log($"install-autostart.vbs / remove-autostart.vbs créés (cible : {launchTarget}).");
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
        Log("install-client.vbs / uninstall-client.vbs créés.");
    }

    /// <summary>Replaces the installation tokens of a script template with the current page values.</summary>
    private string FillScript(string template) => template
        .Replace("\r\n", "\n")
        .Replace("@@BASEVAR@@", InstallBaseVariable())
        .Replace("@@SUBDIR@@", InstallSubdirectoryValue)
        .Replace("@@EXE@@", InstallExeNameValue)
        .Replace("@@SHORTCUT@@", StartupShortcutNameValue)
        .Replace("\n", "\r\n");

    /// <summary>Reads a script embedded as a resource, so the builder and the deployed files never diverge.</summary>
    private static string ReadResourceScript(string fileName)
    {
        using var stream = typeof(ClientBuilderForm).Assembly
                               .GetManifestResourceStream($"RemoteAdmin.Server.Resources.{fileName}")
                           ?? throw new FileNotFoundException($"Ressource introuvable : {fileName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void CreateZip(string output)
    {
        var zipPath = output.TrimEnd(Path.DirectorySeparatorChar) + ".zip";
        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        ZipFile.CreateFromDirectory(output, zipPath);
        Log($"Archive créée : {zipPath}");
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
        public int InstallLocation { get; set; }
        public string? InstallSubdirectory { get; set; }
        public string? InstallName { get; set; }
        public string? StartupName { get; set; }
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
                InstallLocation = _installProgramFiles.Checked ? 2 : _installSystem.Checked ? 3 : _installRoamingAppData.Checked ? 1 : 0,
                InstallSubdirectory = _installSubdirectory.Text,
                InstallName = _installName.Text,
                StartupName = _startupName.Text,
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
