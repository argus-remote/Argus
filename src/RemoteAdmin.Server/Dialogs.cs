using RemoteAdmin.Shared;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace RemoteAdmin.Server;

internal sealed class PromptForm : Form
{
    private readonly TextBox _input;

    private PromptForm(string title, string label, string value)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(380, 110);

        var caption = new Label { Text = label, Location = new Point(12, 12), AutoSize = true };
        _input = new TextBox { Location = new Point(12, 34), Width = 356, Text = value };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(212, 72), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(293, 72), Size = new Size(75, 26) };

        Controls.AddRange(new Control[] { caption, _input, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public static string? Show(IWin32Window? owner, string title, string label, string value = "", bool password = false)
    {
        using var form = new PromptForm(title, label, value);
        if (password)
        {
            form._input.UseSystemPasswordChar = true;
        }

        return form.ShowDialog(owner) == DialogResult.OK ? form._input.Text : null;
    }
}

internal sealed class RegistryValueDialog : Form
{
    private readonly TextBox _name = new();
    private readonly ComboBox _type = new();
    private readonly TextBox _data = new();
    private readonly string? _fixedType;

    public RegistryValueDialog(string name, string type, string data, bool edit)
    {
        Text = edit ? "Edit registry value" : "New registry value";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 230);

        _fixedType = edit ? type : null;

        var nameLabel = new Label { Text = "Name", Location = new Point(12, 10), AutoSize = true };
        _name.Location = new Point(12, 28);
        _name.Width = 436;
        _name.Text = name;
        _name.ReadOnly = edit;

        var typeLabel = new Label { Text = "Type", Location = new Point(12, 58), AutoSize = true };
        _type.Location = new Point(12, 76);
        _type.Width = 180;
        _type.DropDownStyle = ComboBoxStyle.DropDownList;
        _type.Items.AddRange(new object[] { "String", "Expand string", "DWord", "QWord", "Binary (hex)", "Multi-string" });
        _type.SelectedItem = ToDisplay(type);
        _type.Enabled = !edit;

        var dataLabel = new Label { Text = "Data", Location = new Point(12, 106), AutoSize = true };
        _data.Location = new Point(12, 124);
        _data.Width = 436;
        _data.Height = 56;
        _data.Multiline = true;
        _data.ScrollBars = ScrollBars.Vertical;
        _data.Text = data;

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(292, 192), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(373, 192), Size = new Size(75, 26) };

        Controls.AddRange(new Control[] { nameLabel, _name, typeLabel, _type, dataLabel, _data, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public string ValueName => _name.Text;

    public string ValueType => _fixedType ?? ToValueType(_type.SelectedItem?.ToString() ?? "String");

    public string ValueData => _data.Text;

    private static string ToValueType(string display) => display switch
    {
        "Expand string" => "REG_EXPAND_SZ",
        "DWord" => "REG_DWORD",
        "QWord" => "REG_QWORD",
        "Binary (hex)" => "REG_BINARY",
        "Multi-string" => "REG_MULTI_SZ",
        _ => "REG_SZ"
    };

    private static string ToDisplay(string type) => type switch
    {
        "REG_EXPAND_SZ" => "Expand string",
        "REG_DWORD" => "DWord",
        "REG_QWORD" => "QWord",
        "REG_BINARY" => "Binary (hex)",
        "REG_MULTI_SZ" => "Multi-string",
        _ => "String"
    };
}

internal sealed class SettingsForm : Form
{
    private readonly NumericUpDown _port = new();
    private readonly NumericUpDown _httpPort = new();
    private readonly NumericUpDown _honeypotPort = new();
    private readonly ComboBox _language = new();
    private readonly Button _accentButton = new();
    private string? _accentColor;
    private readonly TextBox _psk = new();
    private readonly CheckBox _autoStart = new();
    private readonly CheckBox _openOnConnect = new();
    private readonly CheckBox _startWithWindows = new();
    private readonly CheckBox _strictVersions = new();
    private readonly CheckBox _useClientCa = new();
    private readonly CheckBox _readOnly = new();
    private readonly ListBox _revokedClients = new();
    private readonly TextBox _totpSecret = new();
    private readonly CheckBox _removeTotp = new();
    private readonly string? _initialTotpSecret;
    private readonly Label _certificateInfo = new();
    private readonly ListBox _allowedClients = new();
    private readonly TextBox _newPassword = new();
    private readonly CheckBox _removePassword = new();
    private readonly string? _initialPasswordHash;

    public SettingsForm(ServerConfig config, string fingerprint, string certificatePath)
    {
        _initialPasswordHash = config.DashboardPasswordHash;
        _initialTotpSecret = config.DashboardTotpSecret;
        _accentColor = config.AccentColor;
        Text = "Server settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 660);

        var portLabel = new Label { Text = "Listening port", Location = new Point(12, 12), AutoSize = true };
        _port.Location = new Point(12, 30);
        _port.Width = 100;
        _port.Minimum = 1;
        _port.Maximum = 65535;
        _port.Value = Math.Clamp(config.Port, 1, 65535);

        var httpPortLabel = new Label { Text = "WebSocket port (0 = off)", Location = new Point(130, 12), AutoSize = true };
        _httpPort.Location = new Point(130, 30);
        _httpPort.Width = 80;
        _httpPort.Minimum = 0;
        _httpPort.Maximum = 65535;
        _httpPort.Value = Math.Clamp(config.HttpPort, 0, 65535);

        var languageLabel = new Label { Text = "Language", Location = new Point(230, 12), AutoSize = true };
        _language.Location = new Point(230, 30);
        _language.Width = 100;
        _language.DropDownStyle = ComboBoxStyle.DropDownList;
        _language.Items.AddRange(new object[] { "English", "Français" });
        _language.SelectedIndex = string.Equals(config.Language, "fr", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        var honeypotLabel = new Label { Text = "Honeypot port (0 = off)", Location = new Point(340, 12), AutoSize = true };
        _honeypotPort.Location = new Point(340, 30);
        _honeypotPort.Width = 70;
        _honeypotPort.Minimum = 0;
        _honeypotPort.Maximum = 65535;
        _honeypotPort.Value = Math.Clamp(config.HoneypotPort, 0, 65535);

        _accentButton.Text = "Accent…";
        _accentButton.Location = new Point(415, 29);
        _accentButton.Size = new Size(55, 25);
        try
        {
            if (!string.IsNullOrWhiteSpace(_accentColor))
            {
                _accentButton.BackColor = ColorTranslator.FromHtml(_accentColor);
            }
        }
        catch
        {
            // Keep the theme color.
        }

        _accentButton.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { FullOpen = true };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            _accentColor = ColorTranslator.ToHtml(dialog.Color);
            _accentButton.BackColor = dialog.Color;
        };

        var pskLabel = new Label { Text = "Pre-shared key (leave empty to disable)", Location = new Point(12, 64), AutoSize = true };
        _psk.Location = new Point(12, 82);
        _psk.Width = 380;
        _psk.Text = config.Psk ?? "";
        var generatePsk = new Button { Text = "Generate", Location = new Point(398, 81), Size = new Size(70, 25) };
        generatePsk.Click += (_, _) => _psk.Text = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));

        _autoStart.Text = "Start listening automatically when the dashboard opens";
        _autoStart.Location = new Point(12, 114);
        _autoStart.AutoSize = true;
        _autoStart.Checked = config.AutoStart;

        _openOnConnect.Text = "Open the client dashboard automatically when an agent connects";
        _openOnConnect.Location = new Point(12, 136);
        _openOnConnect.AutoSize = true;
        _openOnConnect.Checked = config.OpenOnConnect;

        _startWithWindows.Text = "Start with Windows (shortcut in the Start menu Startup folder)";
        _startWithWindows.Location = new Point(12, 158);
        _startWithWindows.AutoSize = true;
        _startWithWindows.Checked = config.StartWithWindows;

        _strictVersions.Text = "Reject agents whose version differs from the dashboard";
        _strictVersions.Location = new Point(12, 180);
        _strictVersions.AutoSize = true;
        _strictVersions.Checked = config.StrictVersions;

        _readOnly.Text = "Read-only mode (block destructive actions)";
        _readOnly.Location = new Point(12, 202);
        _readOnly.AutoSize = true;
        _readOnly.Checked = config.ReadOnly;

        var certificateGroup = new GroupBox
        {
            Text = "TLS certificate",
            Location = new Point(12, 232),
            Size = new Size(456, 126)
        };

        _certificateInfo.Location = new Point(10, 20);
        _certificateInfo.Size = new Size(430, 58);
        _certificateInfo.Text = $"SHA-256 fingerprint:\r\n{fingerprint}\r\nFile: {certificatePath}";

        var regenerate = new Button { Text = "Regenerate certificate…", Location = new Point(10, 86), Size = new Size(160, 28) };
        regenerate.Click += (_, _) =>
        {
            if (MessageBox.Show(
                    this,
                    "Generate a new certificate? Existing clients will stop trusting this server until their pinned fingerprint is updated.",
                    "Regenerate certificate",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            RegenerateCertificate = true;
            _certificateInfo.Text = "A new certificate will be generated when you press OK.";
        };

        certificateGroup.Controls.AddRange(new Control[] { _certificateInfo, regenerate });

        var clientsGroup = new GroupBox
        {
            Text = "Authorized client certificates (mTLS)",
            Location = new Point(12, 364),
            Size = new Size(456, 172)
        };

        _allowedClients.Location = new Point(10, 20);
        _allowedClients.Size = new Size(340, 55);
        foreach (var allowed in config.AllowedClientFingerprints)
        {
            _allowedClients.Items.Add(allowed);
        }

        var removeClient = new Button { Text = "Revoke", Location = new Point(358, 20), Size = new Size(88, 28) };
        removeClient.Click += (_, _) =>
        {
            if (_allowedClients.SelectedIndex >= 0)
            {
                _revokedClients.Items.Add(_allowedClients.Items[_allowedClients.SelectedIndex]);
                _allowedClients.Items.RemoveAt(_allowedClients.SelectedIndex);
            }
        };

        _revokedClients.Location = new Point(10, 82);
        _revokedClients.Size = new Size(340, 55);
        foreach (var revoked in config.RevokedClientFingerprints)
        {
            _revokedClients.Items.Add(revoked);
        }

        var allowClient = new Button { Text = "Allow again", Location = new Point(358, 82), Size = new Size(88, 28) };
        allowClient.Click += (_, _) =>
        {
            if (_revokedClients.SelectedIndex >= 0)
            {
                _allowedClients.Items.Add(_revokedClients.Items[_revokedClients.SelectedIndex]);
                _revokedClients.Items.RemoveAt(_revokedClients.SelectedIndex);
            }
        };

        _useClientCa.Text = "Validate with the internal CA (client-ca.pfx) instead of this list";
        _useClientCa.Location = new Point(10, 142);
        _useClientCa.AutoSize = true;
        _useClientCa.Checked = config.UseClientCa;
        clientsGroup.Controls.AddRange(new Control[] { _allowedClients, removeClient, _revokedClients, allowClient, _useClientCa });

        var passwordLabel = new Label { Text = "Dashboard password (empty = keep current)", Location = new Point(12, 546), AutoSize = true };
        _newPassword.Location = new Point(12, 564);
        _newPassword.Width = 300;
        _newPassword.UseSystemPasswordChar = true;
        _removePassword.Text = "Remove password";
        _removePassword.Location = new Point(320, 566);
        _removePassword.AutoSize = true;
        _removePassword.Checked = _initialPasswordHash is null;
        _removePassword.Enabled = _initialPasswordHash is not null;

        var totpLabel = new Label { Text = "2FA secret (TOTP)", Location = new Point(12, 594), AutoSize = true };
        _totpSecret.Location = new Point(140, 592);
        _totpSecret.Width = 170;
        _totpSecret.Text = _initialTotpSecret ?? "";
        var generateTotp = new Button { Text = "Generate", Location = new Point(316, 590), Size = new Size(75, 25) };
        generateTotp.Click += (_, _) =>
        {
            _totpSecret.Text = Totp.GenerateSecret();
            _removeTotp.Checked = false;
            MessageBox.Show(
                this,
                "Add this secret to your authenticator app:\r\n\r\n" + Totp.GetOtpAuthUrl(_totpSecret.Text),
                "2FA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };
        _removeTotp.Text = "Remove 2FA";
        _removeTotp.Location = new Point(396, 596);
        _removeTotp.AutoSize = true;
        _removeTotp.Checked = _initialTotpSecret is null;
        _removeTotp.Enabled = _initialTotpSecret is not null;

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(312, 628), Size = new Size(75, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(393, 628), Size = new Size(75, 28) };

        Controls.AddRange(new Control[] { portLabel, _port, httpPortLabel, _httpPort, languageLabel, _language, honeypotLabel, _honeypotPort, _accentButton, pskLabel, _psk, generatePsk, _autoStart, _openOnConnect, _startWithWindows, _strictVersions, _readOnly, certificateGroup, clientsGroup, passwordLabel, _newPassword, _removePassword, totpLabel, _totpSecret, generateTotp, _removeTotp, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
        Localization.Translate(this);
    }

    public bool RegenerateCertificate { get; private set; }

    public string[] AllowedClientFingerprints => _allowedClients.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();

    public string[] RevokedClientFingerprints => _revokedClients.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();

    public string? DashboardTotpSecret =>
        _removeTotp.Checked
            ? null
            : _totpSecret.Text.Trim().Length > 0
                ? _totpSecret.Text.Trim()
                : _initialTotpSecret;

    public string? DashboardPasswordHash =>
        _removePassword.Checked
            ? null
            : _newPassword.Text.Length > 0
                ? ServerConfig.HashPassword(_newPassword.Text)
                : _initialPasswordHash;

    public int Port => (int)_port.Value;

    public int HttpPort => (int)_httpPort.Value;

    public string Language => _language.SelectedIndex == 1 ? "fr" : "en";

    public int HoneypotPort => (int)_honeypotPort.Value;

    public string? AccentColor => _accentColor;

    public bool AutoStart => _autoStart.Checked;

    public bool OpenOnConnect => _openOnConnect.Checked;

    public bool StartWithWindows => _startWithWindows.Checked;

    public bool StrictVersions => _strictVersions.Checked;

    public bool UseClientCa => _useClientCa.Checked;

    public bool ReadOnly => _readOnly.Checked;

    public string? Psk => string.IsNullOrWhiteSpace(_psk.Text) ? null : _psk.Text.Trim();
}

internal sealed class ClientMetaForm : Form
{
    private readonly TextBox _tag = new();
    private readonly TextBox _note = new();
    private readonly Panel _colorPreview = new();
    private readonly CheckBox _favorite = new();
    private string _color;

    public ClientMetaForm(string machine, string tag, string note, string color, bool favorite)
    {
        _color = color;
        Text = $"Tag / note - {machine}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(420, 200);

        Controls.Add(new Label { Text = "Tag", Location = new Point(12, 12), AutoSize = true });
        _tag.Location = new Point(12, 30);
        _tag.Width = 390;
        _tag.Text = tag;
        Controls.Add(_tag);

        Controls.Add(new Label { Text = "Note", Location = new Point(12, 58), AutoSize = true });
        _note.Location = new Point(12, 76);
        _note.Width = 390;
        _note.Height = 40;
        _note.Multiline = true;
        _note.Text = note;
        Controls.Add(_note);

        Controls.Add(new Label { Text = "Color", Location = new Point(12, 128), AutoSize = true });
        _colorPreview.Location = new Point(58, 126);
        _colorPreview.Size = new Size(40, 22);
        _colorPreview.BorderStyle = BorderStyle.FixedSingle;
        _colorPreview.BackColor = ParseColor(_color) ?? SystemColors.Window;
        Controls.Add(_colorPreview);

        var choose = new Button { Text = "Choose…", Location = new Point(104, 124), Size = new Size(75, 26) };
        choose.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { Color = _colorPreview.BackColor, FullOpen = true };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            _color = ColorTranslator.ToHtml(dialog.Color);
            _colorPreview.BackColor = dialog.Color;
        };
        Controls.Add(choose);

        var clear = new Button { Text = "Clear", Location = new Point(184, 124), Size = new Size(60, 26) };
        clear.Click += (_, _) =>
        {
            _color = "";
            _colorPreview.BackColor = SystemColors.Window;
        };
        Controls.Add(clear);

        _favorite.Text = "Favorite";
        _favorite.Location = new Point(260, 128);
        _favorite.AutoSize = true;
        _favorite.Checked = favorite;
        Controls.Add(_favorite);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(246, 164), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(327, 164), Size = new Size(75, 26) };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public string TagText => _tag.Text.Trim();

    public string Note => _note.Text.Trim();

    public string Color => _color;

    public bool Favorite => _favorite.Checked;

    public static Color? ParseColor(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return ColorTranslator.FromHtml(value);
        }
        catch
        {
            return null;
        }
    }
}

internal sealed class CommandPaletteForm : Form
{
    private readonly TextBox _search = new();
    private readonly ListBox _list = new();
    private readonly List<(string Label, Action Run)> _actions;
    private List<(string Label, Action Run)> _visible = new();

    public CommandPaletteForm(List<(string Label, Action Run)> actions)
    {
        _actions = actions;
        Text = "Command palette";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 320);

        _search.Location = new Point(12, 12);
        _search.Width = 436;
        _search.PlaceholderText = "Type a command…";
        _search.TextChanged += (_, _) => RefreshList();
        _search.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Down)
            {
                eventArgs.SuppressKeyPress = true;
                if (_list.Items.Count > 0)
                {
                    _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
                }
            }
            else if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                Accept();
            }
        };

        _list.Location = new Point(12, 44);
        _list.Size = new Size(436, 264);
        _list.DoubleClick += (_, _) => Accept();

        Controls.Add(_search);
        Controls.Add(_list);
        Theme.Apply(this);
        RefreshList();
    }

    public Action? SelectedAction { get; private set; }

    private void RefreshList()
    {
        var query = _search.Text.Trim();
        _visible = _actions.Where(action => IsFuzzyMatch(action.Label, query)).ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var action in _visible)
        {
            _list.Items.Add(action.Label);
        }

        if (_list.Items.Count > 0)
        {
            _list.SelectedIndex = 0;
        }

        _list.EndUpdate();
    }

    private void Accept()
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _visible.Count)
        {
            return;
        }

        SelectedAction = _visible[_list.SelectedIndex].Run;
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Subsequence match: "opcl" matches "Open selected client".</summary>
    private static bool IsFuzzyMatch(string text, string query)
    {
        if (query.Length == 0)
        {
            return true;
        }

        var index = 0;
        foreach (var c in text)
        {
            if (index < query.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(query[index]))
            {
                index++;
            }
        }

        return index == query.Length;
    }
}

internal sealed class FilePropertiesForm : Form
{
    public FilePropertiesForm(FilePropertiesDto properties)
    {
        Text = $"Properties - {properties.Name}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(560, 300);

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 8,
            Padding = new Padding(12)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(table, "Name", properties.Name);
        AddRow(table, "Path", properties.FullPath);
        AddRow(table, "Type", properties.IsDirectory ? "Folder" : "File");
        AddRow(table, "Size", properties.IsDirectory ? "-" : FormatSize(properties.Size));
        AddRow(table, "Created", properties.Created.LocalDateTime.ToString("G"));
        AddRow(table, "Modified", properties.Modified.LocalDateTime.ToString("G"));
        AddRow(table, "Accessed", properties.Accessed.LocalDateTime.ToString("G"));
        AddRow(table, "Attributes", properties.Attributes);

        var okPanel = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 12, 6) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Right, Width = 80 };
        okPanel.Controls.Add(ok);

        Controls.Add(table);
        Controls.Add(okPanel);
        AcceptButton = ok;
        Theme.Apply(this);
    }

    private static void AddRow(TableLayoutPanel table, string caption, string value)
    {
        var row = table.RowCount;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 0, 0) }, 0, row);
        table.Controls.Add(new TextBox
        {
            Text = value,
            ReadOnly = true,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 2, 0, 2)
        }, 1, row);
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

internal sealed class SearchResultsForm : Form
{
    private readonly ListView _list = new();
    private readonly SearchEntryDto[] _entries;

    public SearchResultsForm(SearchEntryDto[] entries)
    {
        _entries = entries;
        Text = $"Search results ({entries.Length})";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(860, 520);
        MinimizeBox = false;
        ShowInTaskbar = false;

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.GridLines = true;
        _list.Columns.Add("Full path", 560);
        _list.Columns.Add("Size", 100);
        _list.Columns.Add("Modified", 150);
        _list.DoubleClick += (_, _) => OpenSelected();

        var icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };
        _list.SmallImageList = icons;
        var iconIndexes = new Dictionary<string, int>();
        foreach (var entry in entries)
        {
            var key = entry.IsDirectory ? "dir" : Path.GetExtension(entry.FullPath).ToLowerInvariant();
            if (!iconIndexes.TryGetValue(key, out var imageIndex))
            {
                using var icon = ShellIcons.Get(Path.GetFileName(entry.FullPath), entry.IsDirectory);
                imageIndex = -1;
                if (icon is not null)
                {
                    icons.Images.Add(icon);
                    imageIndex = icons.Images.Count - 1;
                }

                iconIndexes[key] = imageIndex;
            }

            var item = new ListViewItem(entry.FullPath, imageIndex) { Tag = entry };
            item.SubItems.Add(entry.IsDirectory ? "<DIR>" : entry.Size.ToString("N0"));
            item.SubItems.Add(entry.Modified.LocalDateTime.ToString("g"));
            _list.Items.Add(item);
        }

        Disposed += (_, _) => icons.Dispose();

        var panel = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 12, 6) };
        var open = new Button { Text = "Open containing folder", Dock = DockStyle.Right, Width = 160 };
        open.Click += (_, _) => OpenSelected();
        var close = new Button { Text = "Close", Dock = DockStyle.Right, Width = 80, DialogResult = DialogResult.Cancel };
        panel.Controls.Add(open);
        panel.Controls.Add(close);

        Controls.Add(_list);
        Controls.Add(panel);
        CancelButton = close;
        Theme.Apply(this);
    }

    public string? SelectedFolder { get; private set; }

    private void OpenSelected()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not SearchEntryDto entry)
        {
            return;
        }

        SelectedFolder = entry.IsDirectory ? entry.FullPath : Path.GetDirectoryName(entry.FullPath);
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class MessageForm : Form{
    private readonly TextBox _title = new();
    private readonly TextBox _text = new();

    public MessageForm()
    {
        Text = "Send a message";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(440, 250);

        var titleLabel = new Label { Text = "Title", Location = new Point(12, 12), AutoSize = true };
        _title.Location = new Point(12, 30);
        _title.Width = 416;

        var textLabel = new Label { Text = "Message", Location = new Point(12, 60), AutoSize = true };
        _text.Location = new Point(12, 78);
        _text.Width = 416;
        _text.Height = 110;
        _text.Multiline = true;
        _text.AcceptsReturn = true;
        _text.ScrollBars = ScrollBars.Vertical;

        var send = new Button { Text = "Send", DialogResult = DialogResult.OK, Location = new Point(272, 206), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(353, 206), Size = new Size(75, 26) };

        Controls.AddRange(new Control[] { titleLabel, _title, textLabel, _text, send, cancel });
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public string MessageTitle => _title.Text.Trim();

    public string MessageText => _text.Text;
}

internal sealed class ClipboardForm : Form
{
    private readonly AgentConnection _connection;
    private readonly TextBox _text = new();
    private readonly Label _status = new();

    public ClipboardForm(AgentConnection connection, string initialText)
    {
        _connection = connection;
        Text = "Remote clipboard";
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(500, 340);

        _text.Location = new Point(12, 12);
        _text.Size = new Size(476, 240);
        _text.Multiline = true;
        _text.ScrollBars = ScrollBars.Both;
        _text.AcceptsReturn = true;
        _text.Text = initialText;

        var refresh = new Button { Text = "Refresh from remote", Location = new Point(12, 266), Size = new Size(140, 28) };
        refresh.Click += RefreshFromRemote;

        var send = new Button { Text = "Send to remote", Location = new Point(160, 266), Size = new Size(120, 28) };
        send.Click += SendToRemote;

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Location = new Point(412, 266), Size = new Size(76, 28) };

        _status.Location = new Point(12, 306);
        _status.Size = new Size(476, 20);
        _status.ForeColor = Color.DimGray;

        Controls.AddRange(new Control[] { _text, refresh, send, close, _status });
        CancelButton = close;
        Theme.Apply(this);
    }

    private async void RefreshFromRemote(object? sender, EventArgs e)
    {
        try
        {
            _status.ForeColor = Color.DimGray;
            _status.Text = "Fetching…";
            var response = await _connection.RequestAsync(Commands.ClipboardGet, null, TimeSpan.FromSeconds(15));
            _text.Text = response.As<ClipboardDto>()?.Text ?? "";
            _status.Text = "Fetched from the remote clipboard.";
        }
        catch (Exception exception)
        {
            ShowStatusError(exception);
        }
    }

    private async void SendToRemote(object? sender, EventArgs e)
    {
        try
        {
            _status.ForeColor = Color.DimGray;
            _status.Text = "Sending…";
            await _connection.RequestAsync(Commands.ClipboardSet, new { text = _text.Text }, TimeSpan.FromSeconds(15));
            _status.Text = "Sent to the remote clipboard.";
        }
        catch (Exception exception)
        {
            ShowStatusError(exception);
        }
    }

    private void ShowStatusError(Exception exception)
    {
        _status.ForeColor = Color.Firebrick;
        _status.Text = exception.Message;
    }
}

internal sealed class TextEditorForm : Form
{
    private readonly AgentConnection _connection;
    private readonly string _remotePath;
    private readonly TextBox _text = new();
    private readonly Label _status = new();
    private readonly Button _save = new();
    private readonly Button _previous = new();
    private readonly Button _next = new();
    private const int PageSize = 4 * 1024 * 1024;
    private long _offset;

    public TextEditorForm(AgentConnection connection, string remotePath, bool isNew)
    {
        _connection = connection;
        _remotePath = remotePath;
        Text = $"{(isNew ? "New file" : "Edit")} - {remotePath}";
        Size = new Size(900, 640);
        MinimumSize = new Size(500, 300);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _text.Dock = DockStyle.Fill;
        _text.Multiline = true;
        _text.ScrollBars = ScrollBars.Both;
        _text.WordWrap = false;
        _text.Font = new Font("Consolas", 10f);
        _text.AcceptsTab = true;

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
        var reload = new Button { Text = "Reload", Width = 80, Enabled = !isNew };
        reload.Click += async (_, _) => await LoadAsync();
        _previous.Text = "◀ Prev";
        _previous.Width = 70;
        _previous.Enabled = false;
        _previous.Click += async (_, _) =>
        {
            _offset = Math.Max(0, _offset - PageSize);
            await LoadAsync();
        };
        _next.Text = "Next ▶";
        _next.Width = 70;
        _next.Enabled = false;
        _next.Click += async (_, _) =>
        {
            _offset += PageSize;
            await LoadAsync();
        };
        _save.Text = "Save";
        _save.Width = 80;
        _save.Enabled = isNew;
        _save.Click += async (_, _) => await SaveAsync();
        var close = new Button { Text = "Close", Width = 80 };
        close.Click += (_, _) => Close();
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);
        toolbar.Controls.AddRange(new Control[] { reload, _previous, _next, _save, close, _status });

        Controls.Add(_text);
        Controls.Add(toolbar);

        if (isNew)
        {
            _status.Text = "New file - not saved yet.";
        }
        else
        {
            Shown += async (_, _) => await LoadAsync();
        }

        Theme.Apply(this);
    }

    public bool Saved { get; private set; }

    private async Task LoadAsync()
    {
        try
        {
            _status.Text = "Loading…";
            var response = await _connection.RequestAsync(
                Commands.FileReadText,
                new { path = _remotePath, maxBytes = PageSize, offset = _offset },
                TimeSpan.FromSeconds(60));
            var file = response.As<TextFileDto>() ?? throw new InvalidDataException("Invalid text response");
            _text.Text = file.Text;
            _previous.Enabled = _offset > 0;
            _next.Enabled = file.Truncated;
            _save.Enabled = !file.IsBinary && !file.Truncated && _offset == 0;
            var range = file.Size > 0
                ? $" ({FormatSize(_offset)}-{FormatSize(Math.Min(_offset + file.Text.Length, file.Size))} / {FormatSize(file.Size)})"
                : "";
            _status.Text = file.IsBinary
                ? "Binary file - read only"
                : file.Truncated
                    ? $"Page{range} - read only, use Prev/Next"
                    : $"{FormatSize(file.Size)}{range} - editable";
        }
        catch (Exception exception)
        {
            _status.Text = exception.Message;
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            _save.Enabled = false;
            _status.Text = "Saving…";
            await _connection.RequestAsync(
                Commands.FileWriteText,
                new { path = _remotePath, text = _text.Text },
                TimeSpan.FromSeconds(60));
            Saved = true;
            _save.Enabled = true;
            _status.Text = "Saved.";
        }
        catch (Exception exception)
        {
            _save.Enabled = true;
            _status.Text = exception.Message;
        }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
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

internal sealed class AudioDevicesForm : Form
{
    private readonly ComboBox _render = new();
    private readonly ComboBox _capture = new();

    public AudioDevicesForm(AudioDeviceListDto devices, int renderIndex, int captureIndex)
    {
        Text = "Audio devices";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 136);

        Controls.Add(new Label { Text = "System sound (output to listen to)", Location = new Point(12, 12), AutoSize = true });
        _render.Location = new Point(12, 30);
        _render.Width = 430;
        _render.DropDownStyle = ComboBoxStyle.DropDownList;
        _render.Items.Add("Default device");
        foreach (var device in devices.Render)
        {
            _render.Items.Add(device.Name);
        }

        _render.SelectedIndex = renderIndex >= 0 && renderIndex + 1 < _render.Items.Count ? renderIndex + 1 : 0;
        Controls.Add(_render);

        Controls.Add(new Label { Text = "Microphone (input)", Location = new Point(12, 58), AutoSize = true });
        _capture.Location = new Point(12, 76);
        _capture.Width = 430;
        _capture.DropDownStyle = ComboBoxStyle.DropDownList;
        _capture.Items.Add("Default device");
        foreach (var device in devices.Capture)
        {
            _capture.Items.Add(device.Name);
        }

        _capture.SelectedIndex = captureIndex >= 0 && captureIndex + 1 < _capture.Items.Count ? captureIndex + 1 : 0;
        Controls.Add(_capture);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(286, 106), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(367, 106), Size = new Size(75, 26) };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public int RenderIndex => _render.SelectedIndex - 1;

    public int CaptureIndex => _capture.SelectedIndex - 1;
}

internal sealed class AclForm : Form
{
    public AclForm(FileAclDto acl)
    {
        Text = $"Permissions - {acl.Path}";
        Size = new Size(760, 480);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var owner = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Text = $"Owner: {acl.Owner}",
            Padding = new Padding(8, 6, 0, 0)
        };

        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        list.Columns.Add("Identity", 220);
        list.Columns.Add("Rights", 280);
        list.Columns.Add("Type", 80);
        list.Columns.Add("Inherited", 70);
        foreach (var entry in acl.Entries)
        {
            var item = new ListViewItem(entry.Identity);
            item.SubItems.Add(entry.Rights);
            item.SubItems.Add(entry.Type);
            item.SubItems.Add(entry.Inherited ? "yes" : "no");
            list.Items.Add(item);
        }

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, FlowDirection = FlowDirection.RightToLeft };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Width = 80 };
        var take = new Button { Text = "Take ownership", Width = 120 };
        take.Click += (_, _) =>
        {
            TakeOwnershipRequested = true;
            DialogResult = DialogResult.OK;
            Close();
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(take);

        Controls.Add(list);
        Controls.Add(owner);
        Controls.Add(buttons);
        Theme.Apply(this);
    }

    public bool TakeOwnershipRequested { get; private set; }
}

internal sealed class ScriptEditorForm : Form
{
    private static readonly Regex PowerShellTokens = new(
        @"(?<comment>#[^\n]*)|(?<string>'[^'\n]*'|""[^""\n]*"")|(?<variable>\$[A-Za-z_][A-Za-z0-9_:]*)|(?<keyword>\b(if|else|elseif|foreach|for|while|do|until|function|param|return|try|catch|finally|throw|switch|break|continue|in|begin|process|end|filter)\b)|(?<cmdlet>\b[A-Za-z]+-[A-Za-z]+\b)",
        RegexOptions.Compiled);

    private static readonly Regex CmdTokens = new(
        @"(?<comment>^\s*(rem\b|::)[^\n]*)|(?<variable>%[^%\n]*%)|(?<keyword>\b(if|else|for|goto|call|set|echo|exit|cd|del|copy|move|mkdir|rmdir|start|taskkill|sc|net|reg|wmic|powershell|schtasks)\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private readonly RichTextBox _script = new();
    private readonly ComboBox _language = new();
    private readonly Label _status = new();
    private readonly AgentConnection _connection;
    private readonly Func<int?> _shellId;
    private readonly System.Windows.Forms.Timer _colorTimer = new() { Interval = 200 };

    public ScriptEditorForm(AgentConnection connection, Func<int?> shellId)
    {
        _connection = connection;
        _shellId = shellId;
        Text = "Script editor";
        Size = new Size(820, 560);
        MinimumSize = new Size(500, 300);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _script.Dock = DockStyle.Fill;
        _script.Font = new Font("Consolas", 10f);
        _script.AcceptsTab = true;
        _script.WordWrap = false;
        _script.HideSelection = false;
        _script.TextChanged += (_, _) =>
        {
            _colorTimer.Stop();
            _colorTimer.Start();
        };
        _colorTimer.Tick += (_, _) =>
        {
            _colorTimer.Stop();
            Colorize();
        };

        _language.DropDownStyle = ComboBoxStyle.DropDownList;
        _language.Items.AddRange(new object[] { "PowerShell", "CMD" });
        _language.SelectedIndex = 0;
        _language.Width = 110;
        _language.SelectedIndexChanged += (_, _) => Colorize();

        var send = new Button { Text = "Send to shell", Width = 100 };
        send.Click += async (_, _) => await SendAsync();
        var copy = new Button { Text = "Copy", Width = 70 };
        copy.Click += (_, _) =>
        {
            if (_script.SelectionLength > 0)
            {
                Clipboard.SetText(_script.SelectedText);
            }
            else
            {
                Clipboard.SetText(_script.Text);
            }
        };
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        toolbar.Controls.AddRange(new Control[] { _language, send, copy, _status });

        Controls.Add(_script);
        Controls.Add(toolbar);
        Theme.Apply(this);
    }

    private async Task SendAsync()
    {
        var shellId = _shellId();
        if (shellId is null)
        {
            _status.Text = "Start a shell first.";
            return;
        }

        try
        {
            var sent = 0;
            foreach (var line in _script.Text.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }

                await _connection.RequestAsync(Commands.ShellWrite, new { shellId = shellId.Value, line }, TimeSpan.FromSeconds(10));
                sent++;
                await Task.Delay(150);
            }

            _status.Text = $"{sent} line(s) sent.";
        }
        catch (Exception exception)
        {
            _status.Text = exception.Message;
        }
    }

    /// <summary>Re-colors the whole document; the debounce timer keeps typing responsive.</summary>
    private void Colorize()
    {
        if (!_script.IsHandleCreated)
        {
            return;
        }

        var dark = Theme.IsDark;
        Color ColorOf(string group) => group switch
        {
            "comment" => dark ? Color.FromArgb(106, 153, 85) : Color.Green,
            "string" => dark ? Color.FromArgb(206, 145, 120) : Color.Brown,
            "keyword" => dark ? Color.FromArgb(86, 156, 214) : Color.Blue,
            "cmdlet" => dark ? Color.FromArgb(78, 201, 176) : Color.Teal,
            "variable" => dark ? Color.FromArgb(197, 134, 192) : Color.Purple,
            _ => _script.ForeColor
        };

        var text = _script.Text;
        var selectionStart = _script.SelectionStart;
        var selectionLength = _script.SelectionLength;
        var pattern = _language.SelectedIndex == 1 ? CmdTokens : PowerShellTokens;
        _script.SuspendLayout();
        try
        {
            _script.SelectAll();
            _script.SelectionColor = _script.ForeColor;
            foreach (Match match in pattern.Matches(text))
            {
                var group = match.Groups.Cast<Group>().FirstOrDefault(candidate => candidate.Success && candidate.Name != "0");
                if (group is null)
                {
                    continue;
                }

                _script.Select(match.Index, match.Length);
                _script.SelectionColor = ColorOf(group.Name);
            }
        }
        finally
        {
            _script.Select(selectionStart, selectionLength);
            _script.ResumeLayout();
        }
    }
}

internal sealed class ImagePreviewForm : Form
{
    public ImagePreviewForm(string title, string path)
    {
        Text = $"Preview - {title}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(800, 600);
        MinimizeBox = false;
        ShowInTaskbar = false;

        var picture = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Black
        };

        try
        {
            using var stream = File.OpenRead(path);
            picture.Image = Image.FromStream(stream);
        }
        catch (Exception exception)
        {
            Controls.Add(new Label
            {
                Text = exception.Message,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter
            });
            return;
        }

        FormClosed += (_, _) => picture.Image?.Dispose();
        Controls.Add(picture);
        Theme.Apply(this);
    }
}

internal sealed class TextListForm : Form
{
    public TextListForm(string title, string[] columns, string[][] rows)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(760, 500);
        MinimizeBox = false;
        ShowInTaskbar = false;

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true
        };

        foreach (var column in columns)
        {
            list.Columns.Add(column, 180);
        }

        foreach (var row in rows)
        {
            list.Items.Add(new ListViewItem(row));
        }

        var close = new Button { Text = "Close", Dock = DockStyle.Bottom, Height = 34, DialogResult = DialogResult.Cancel };

        Controls.Add(list);
        Controls.Add(close);
        CancelButton = close;
        Theme.Apply(this);
    }
}
