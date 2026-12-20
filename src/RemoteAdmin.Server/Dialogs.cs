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
    private readonly CheckBox _runAsAdmin = new();
    private readonly ListBox _revokedClients = new();
    private readonly TextBox _totpSecret = new();
    private readonly CheckBox _removeTotp = new();
    private readonly CheckBox _followSystemTheme = new();
    private readonly CheckBox _tls13Only = new();
    private readonly CheckBox _compactUi = new();
    private string? _temporaryCodeHash;
    private readonly ComboBox _tabPosition = new();
    private readonly TextBox _syslogServer = new();
    private List<string> _backupCodeHashes;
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
        _backupCodeHashes = config.TotpBackupCodeHashes.ToList();
        _temporaryCodeHash = config.TemporaryAccessCodeHash;
        _accentColor = config.AccentColor;
        Text = "Server settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 738);

        var portLabel = new Label { Text = "Listening port", Location = new Point(12, 12), AutoSize = true };
        _port.Location = new Point(12, 30);
        _port.Width = 100;
        _port.Minimum = 1;
        _port.Maximum = 65535;
        _port.Value = Math.Clamp(config.Port, 1, 65535);

        var httpPortLabel = new Label { Text = "WebSocket", Location = new Point(130, 12), AutoSize = true };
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

        var honeypotLabel = new Label { Text = "Honeypot", Location = new Point(340, 12), AutoSize = true };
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

        _runAsAdmin.Text = "Run as admin (UAC)";
        _runAsAdmin.Location = new Point(305, 202);
        _runAsAdmin.AutoSize = true;
        _runAsAdmin.Checked = config.RunAsAdmin;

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
        _newPassword.Width = 296;
        _newPassword.UseSystemPasswordChar = true;
        _removePassword.Text = "Remove password";
        _removePassword.Location = new Point(316, 566);
        _removePassword.AutoSize = true;
        _removePassword.Checked = _initialPasswordHash is null;
        _removePassword.Enabled = _initialPasswordHash is not null;

        var totpLabel = new Label { Text = "2FA secret (TOTP)", Location = new Point(12, 594), AutoSize = true };
        _totpSecret.Location = new Point(140, 592);
        _totpSecret.Width = 140;
        _totpSecret.Text = _initialTotpSecret ?? "";
        var generateTotp = new Button { Text = "Generate", Location = new Point(286, 590), Size = new Size(75, 25) };        generateTotp.Click += (_, _) =>
        {
            _totpSecret.Text = Totp.GenerateSecret();
            _backupCodeHashes = new List<string>();
            _removeTotp.Checked = false;
            MessageBox.Show(
                this,
                "Add this secret to your authenticator app:\r\n\r\n" + Totp.GetOtpAuthUrl(_totpSecret.Text),
                "2FA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };
        _removeTotp.Text = "Remove 2FA";
        _removeTotp.Location = new Point(366, 596);
        _removeTotp.AutoSize = true;
        _removeTotp.Checked = _initialTotpSecret is null;
        _removeTotp.Enabled = _initialTotpSecret is not null;

        var backupCodes = new Button { Text = "Backup codes", Location = new Point(12, 626), Size = new Size(106, 26) };        backupCodes.Click += (_, _) =>
        {
            var codes = Enumerable.Range(0, 10)
                .Select(_ => Convert.ToHexString(RandomNumberGenerator.GetBytes(4)))
                .ToArray();
            _backupCodeHashes = codes
                .Select(code => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code))))
                .ToList();
            MessageBox.Show(
                this,
                "Single-use backup codes (shown once - save them now):\r\n\r\n" + string.Join("\r\n", codes),
                "Backup codes",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };

        var temporaryCode = new Button { Text = "Temp code", Location = new Point(124, 626), Size = new Size(100, 26) };
        temporaryCode.Click += (_, _) =>
        {
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
            _temporaryCodeHash = ServerConfig.HashPassword(code);
            MessageBox.Show(
                this,
                $"Single-use temporary access code:\r\n\r\n{code}\r\n\r\nIt bypasses the password/2FA once.",
                "Temporary code",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(312, 706), Size = new Size(75, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(393, 706), Size = new Size(75, 28) };
        FormClosing += (_, eventArgs) =>
        {
            if (DialogResult == DialogResult.OK && _newPassword.Text.Length is > 0 and < 8)
            {
                MessageBox.Show(this, "The dashboard password must be at least 8 characters.", "Password", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                eventArgs.Cancel = true;
            }
        };

        _followSystemTheme.Text = "Follow the Windows theme";
        _followSystemTheme.Location = new Point(12, 650);
        _followSystemTheme.AutoSize = true;
        _followSystemTheme.Checked = config.FollowSystemTheme;

        _tls13Only.Text = "TLS 1.3 only";
        _tls13Only.Location = new Point(200, 650);
        _tls13Only.AutoSize = true;
        _tls13Only.Checked = config.Tls13Only;

        _compactUi.Text = "Compact UI";
        _compactUi.Location = new Point(300, 650);
        _compactUi.AutoSize = true;
        _compactUi.Checked = config.CompactUi;

        Controls.Add(new Label { Text = "Tabs", Location = new Point(12, 676), AutoSize = true });
        _tabPosition.Location = new Point(60, 674);
        _tabPosition.Width = 80;
        _tabPosition.DropDownStyle = ComboBoxStyle.DropDownList;
        _tabPosition.Items.AddRange(new object[] { "Top", "Bottom", "Left", "Right" });
        _tabPosition.SelectedIndex = Math.Clamp(config.TabPosition, 0, 3);

        Controls.Add(new Label { Text = "Syslog", Location = new Point(160, 676), AutoSize = true });
        _syslogServer.Location = new Point(215, 674);
        _syslogServer.Width = 180;
        _syslogServer.Text = config.SyslogServer ?? "";
        _syslogServer.PlaceholderText = "host or host:514";
        Controls.AddRange(new Control[] { portLabel, _port, httpPortLabel, _httpPort, languageLabel, _language, honeypotLabel, _honeypotPort, _accentButton, pskLabel, _psk, generatePsk, _autoStart, _openOnConnect, _startWithWindows, _strictVersions, _readOnly, _runAsAdmin, certificateGroup, clientsGroup, passwordLabel, _newPassword, _removePassword, totpLabel, _totpSecret, generateTotp, _removeTotp, backupCodes, temporaryCode, _followSystemTheme, _tls13Only, _compactUi, _tabPosition, _syslogServer, ok, cancel });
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

    public List<string> TotpBackupCodeHashes => _removeTotp.Checked ? new List<string>() : _backupCodeHashes;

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

    public bool FollowSystemTheme => _followSystemTheme.Checked;

    public bool Tls13Only => _tls13Only.Checked;

    public bool CompactUi => _compactUi.Checked;

    public string? TemporaryAccessCodeHash => _temporaryCodeHash;

    public int TabPosition => _tabPosition.SelectedIndex;

    public string? SyslogServer => string.IsNullOrWhiteSpace(_syslogServer.Text) ? null : _syslogServer.Text.Trim();

    public bool AutoStart => _autoStart.Checked;

    public bool OpenOnConnect => _openOnConnect.Checked;

    public bool StartWithWindows => _startWithWindows.Checked;

    public bool StrictVersions => _strictVersions.Checked;

    public bool UseClientCa => _useClientCa.Checked;

    public bool ReadOnly => _readOnly.Checked;

    public bool RunAsAdmin => _runAsAdmin.Checked;

    public string? Psk => string.IsNullOrWhiteSpace(_psk.Text) ? null : _psk.Text.Trim();
}

internal sealed class ClientMetaForm : Form
{
    private readonly TextBox _tag = new();
    private readonly TextBox _note = new();
    private readonly Panel _colorPreview = new();
    private readonly CheckBox _favorite = new();
    private readonly NumericUpDown _diskAlert = new();
    private readonly ComboBox _ticketStatus = new();
    private string _color;

    public ClientMetaForm(string machine, string tag, string note, string color, bool favorite, int diskAlertPercent, string ticketStatus = "")
    {
        _color = color;
        Text = $"Tag / note - {machine}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(420, 236);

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

        Controls.Add(new Label { Text = "Disk %", Location = new Point(330, 130), AutoSize = true });
        _diskAlert.Location = new Point(378, 126);
        _diskAlert.Width = 50;
        _diskAlert.Minimum = 0;
        _diskAlert.Maximum = 100;
        _diskAlert.Value = Math.Clamp(diskAlertPercent, 0, 100);
        Controls.Add(_diskAlert);

        Controls.Add(new Label { Text = "Ticket", Location = new Point(12, 162), AutoSize = true });
        _ticketStatus.Location = new Point(58, 158);
        _ticketStatus.Width = 150;
        _ticketStatus.DropDownStyle = ComboBoxStyle.DropDownList;
        _ticketStatus.Items.AddRange(new object[] { "", "open", "in progress", "waiting", "closed" });
        _ticketStatus.SelectedItem = ticketStatus;
        if (_ticketStatus.SelectedIndex < 0)
        {
            _ticketStatus.SelectedIndex = 0;
        }

        Controls.Add(_ticketStatus);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(246, 200), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(327, 200), Size = new Size(75, 26) };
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

    public int DiskAlertPercent => (int)_diskAlert.Value;

    public string TicketStatus => _ticketStatus.SelectedItem?.ToString() ?? "";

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
    private readonly Panel _gutter = new() { Dock = DockStyle.Left, Width = 48 };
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
        var highlight = new Button { Text = "Colors", Width = 70 };
        highlight.Click += (_, _) => ShowHighlighted();
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);
        toolbar.Controls.AddRange(new Control[] { reload, _previous, _next, _save, close, highlight, _status });

        Controls.Add(_text);
        Controls.Add(toolbar);
        _gutter.Paint += (_, eventArgs) => DrawLineNumbers(eventArgs.Graphics);
        var gutterTimer = new System.Windows.Forms.Timer { Interval = 150 };
        var lastFirstLine = -1;
        gutterTimer.Tick += (_, _) =>
        {
            var first = (int)SendMessage(_text.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
            if (first != lastFirstLine)
            {
                lastFirstLine = first;
                _gutter.Invalidate();
            }
        };
        gutterTimer.Start();
        FormClosed += (_, _) => gutterTimer.Stop();
        _text.TextChanged += (_, _) => _gutter.Invalidate();
        _text.Resize += (_, _) => _gutter.Invalidate();
        Controls.Add(_gutter);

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

    /// <summary>Opens a colored read-only view of the text, highlighted for the file's language.</summary>
    private void ShowHighlighted()
    {
        var text = _text.Text;
        if (text.Length > 1_500_000)
        {
            _status.Text = "File too large to highlight (1.5 MB max).";
            return;
        }

        using var dialog = new Form
        {
            Text = "Highlighted - " + _remotePath,
            Size = new Size(900, 640),
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        var box = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            Font = new Font("Consolas", 10f),
            WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BackColor = Color.Black,
            ForeColor = Color.Gainsboro
        };
        Highlight(box, text, Path.GetExtension(_remotePath).ToLowerInvariant());
        dialog.Controls.Add(box);
        Theme.Apply(dialog);
        dialog.ShowDialog(FindForm());
    }

    private static void Highlight(RichTextBox box, string text, string extension)
    {
        var (pattern, keywordColor) = extension switch
        {
            ".json" => (@"(?<string>""(?:\\.|[^""\\])*"")|(?<number>-?\b\d+(?:\.\d+)?\b)|(?<keyword>\b(?:true|false|null)\b)", Color.MediumSeaGreen),
            ".xml" or ".html" or ".htm" or ".xaml" => (@"(?<comment><!--.*?-->)|(?<string>""[^""]*"")|(?<keyword></?[\w:.-]+)", Color.CornflowerBlue),
            ".ps1" or ".psm1" => (@"(?<comment>#[^\n]*)|(?<string>'(?:[^']|'')*'|""(?:[^""`]|`.)*"")|(?<number>\b\d+(?:\.\d+)?\b)|(?<keyword>\$[\w:]+|\b(?:if|else|elseif|foreach|for|while|function|return|param|try|catch|finally|throw|switch|class|using|filter|process)\b)", Color.CornflowerBlue),
            ".cs" or ".csx" => (@"(?<comment>//[^\n]*|/\*.*?\*/)|(?<string>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])')|(?<number>\b\d+(?:\.\d+)?\b)|(?<keyword>\b(?:public|private|internal|static|class|record|struct|void|int|long|string|bool|double|var|new|return|if|else|foreach|for|while|try|catch|finally|throw|using|namespace|async|await|out|ref|in|override|sealed|partial|readonly|const|true|false|null)\b)", Color.CornflowerBlue),
            ".sql" => (@"(?<comment>--[^\n]*|/\*.*?\*/)|(?<string>'(?:[^']|'')*')|(?<number>\b\d+\b)|(?<keyword>\b(?:SELECT|FROM|WHERE|INSERT|UPDATE|DELETE|JOIN|LEFT|RIGHT|INNER|OUTER|ON|GROUP|ORDER|BY|HAVING|CREATE|ALTER|DROP|TABLE|INDEX|VIEW|PROCEDURE|FUNCTION|BEGIN|END|DECLARE|SET|EXEC|AND|OR|NOT|NULL|INTO|VALUES|AS|UNION|ALL|DISTINCT|TOP)\b)", Color.CornflowerBlue),
            ".ini" or ".cfg" or ".conf" => (@"(?<comment>[#;][^\n]*)|(?<string>""[^""]*"")|(?<keyword>^\s*\[[^\]]+\])", Color.CornflowerBlue),
            _ => (@"(?<comment>#[^\n]*)|(?<string>""[^""]*""|'[^']*')|(?<number>\b\d+(?:\.\d+)?\b)", Color.CornflowerBlue)
        };

        var regex = new System.Text.RegularExpressions.Regex(
            pattern,
            System.Text.RegularExpressions.RegexOptions.Compiled
            | System.Text.RegularExpressions.RegexOptions.IgnoreCase
            | System.Text.RegularExpressions.RegexOptions.Multiline
            | System.Text.RegularExpressions.RegexOptions.Singleline);
        var position = 0;
        foreach (System.Text.RegularExpressions.Match match in regex.Matches(text))
        {
            if (match.Index > position)
            {
                AppendColored(box, text[position..match.Index], box.ForeColor);
            }

            var color = match.Groups["comment"].Success ? Color.Gray
                : match.Groups["string"].Success ? Color.SandyBrown
                : match.Groups["number"].Success ? Color.MediumPurple
                : keywordColor;
            AppendColored(box, match.Value, color);
            position = match.Index + match.Length;
        }

        if (position < text.Length)
        {
            AppendColored(box, text[position..], box.ForeColor);
        }
    }

    private static void AppendColored(RichTextBox box, string text, Color color)
    {
        if (text.Length == 0)
        {
            return;
        }

        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionColor = color;
        box.AppendText(text);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int EmGetFirstVisibleLine = 0xCE;

    /// <summary>Paints the line numbers of the currently visible lines in the gutter.</summary>
    private void DrawLineNumbers(Graphics graphics)
    {
        var lineHeight = _text.Font.Height;
        if (lineHeight <= 0)
        {
            return;
        }

        var firstVisible = (int)SendMessage(_text.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
        var totalLines = _text.Lines.Length;
        using var brush = new SolidBrush(Theme.MutedText);
        for (var i = 0; i * lineHeight < _gutter.Height && firstVisible + i < totalLines; i++)
        {
            graphics.DrawString(
                (firstVisible + i + 1).ToString(),
                _text.Font,
                brush,
                new PointF(2, i * lineHeight));
        }
    }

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

internal sealed class AttributesForm : Form
{
    private readonly CheckBox _readOnly = new() { Text = "Read-only", AutoSize = true, Location = new Point(12, 12) };
    private readonly CheckBox _hidden = new() { Text = "Hidden", AutoSize = true, Location = new Point(12, 36) };
    private readonly CheckBox _system = new() { Text = "System", AutoSize = true, Location = new Point(12, 60) };
    private readonly CheckBox _archive = new() { Text = "Archive", AutoSize = true, Location = new Point(12, 84) };

    public AttributesForm(string current)
    {
        Text = "File attributes";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(240, 146);
        var attributes = current ?? "";
        _readOnly.Checked = attributes.Contains("ReadOnly", StringComparison.OrdinalIgnoreCase);
        _hidden.Checked = attributes.Contains("Hidden", StringComparison.OrdinalIgnoreCase);
        _system.Checked = attributes.Contains("System", StringComparison.OrdinalIgnoreCase);
        _archive.Checked = attributes.Contains("Archive", StringComparison.OrdinalIgnoreCase);
        Controls.AddRange(new Control[] { _readOnly, _hidden, _system, _archive });
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(66, 116), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(147, 116), Size = new Size(75, 26) };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public string Attributes
    {
        get
        {
            var parts = new List<string>();
            if (_readOnly.Checked)
            {
                parts.Add("ReadOnly");
            }

            if (_hidden.Checked)
            {
                parts.Add("Hidden");
            }

            if (_system.Checked)
            {
                parts.Add("System");
            }

            if (_archive.Checked)
            {
                parts.Add("Archive");
            }

            return parts.Count == 0 ? "Normal" : string.Join(", ", parts);
        }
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
    private readonly TextBox _parameters = new();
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

        _parameters.Width = 170;
        _parameters.PlaceholderText = "parameters (%1 %2 …)";

        var send = new Button { Text = "Send to shell", Width = 100 };
        send.Click += async (_, _) => await SendAsync();
        var copy = new Button { Text = "Copy", Width = 70 };
        var runAsJob = new Button { Text = "Run as job", Width = 85 };
        runAsJob.Click += async (_, _) =>
        {
            try
            {
                var response = await _connection.RequestAsync(
                    Commands.AdminJobStart,
                    new { command = _script.Text, shellType = _language.SelectedIndex == 1 ? "cmd" : "powershell" },
                    TimeSpan.FromSeconds(30));
                var job = response.As<JobInfoDto>();
                _status.Text = job is null ? "Job not started." : $"Job {job.Id} started (PID {job.Pid}).";
            }
            catch (Exception exception)
            {
                _status.Text = exception.Message;
            }
        };
        copy.Click += (_, _) =>
        {
            if (_script.SelectionLength > 0)
            {
                ClipboardHelper.SetText(_script.SelectedText);
            }
            else
            {
                ClipboardHelper.SetText(_script.Text);
            }
        };
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        toolbar.Controls.AddRange(new Control[] { _language, _parameters, send, runAsJob, copy, _status });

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
            var scriptParameters = _parameters.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in _script.Text.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }

                var lineToSend = line;
                for (var index = 0; index < scriptParameters.Length; index++)
                {
                    lineToSend = lineToSend.Replace($"%{index + 1}", scriptParameters[index]);
                }

                await _connection.RequestAsync(Commands.ShellWrite, new { shellId = shellId.Value, line = lineToSend }, TimeSpan.FromSeconds(10));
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

internal sealed class ShortcutForm : Form
{
    private readonly ListBox _list = new();
    private readonly TextBox _keys = new();
    private readonly Label _hint = new();
    private readonly Dictionary<string, Keys> _shortcuts;

    public ShortcutForm()
    {
        _shortcuts = ShortcutStore.All.ToDictionary(pair => pair.Key, pair => pair.Value);
        Text = "Keyboard shortcuts";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(440, 300);

        _list.Location = new Point(12, 12);
        _list.Size = new Size(190, 246);
        foreach (var action in ShortcutStore.Actions)
        {
            _list.Items.Add(action);
        }

        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItem is string action)
            {
                _keys.Text = _shortcuts[action].ToString();
            }
        };
        Controls.Add(_list);

        _keys.Location = new Point(216, 12);
        _keys.Width = 210;
        _keys.ReadOnly = true;
        _keys.KeyDown += (_, eventArgs) =>
        {
            eventArgs.SuppressKeyPress = true;
            if (eventArgs.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu)
            {
                return;
            }

            var modifiers = eventArgs.Modifiers == Keys.None ? "" : eventArgs.Modifiers + " + ";
            _keys.Text = modifiers + eventArgs.KeyCode;
            if (_list.SelectedItem is string action)
            {
                _shortcuts[action] = eventArgs.KeyData;
            }
        };
        Controls.Add(_keys);

        _hint.Text = "Click the field, then press the new shortcut.";
        _hint.Location = new Point(216, 40);
        _hint.AutoSize = true;
        Controls.Add(_hint);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(266, 262), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(347, 262), Size = new Size(75, 26) };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        _list.SelectedIndex = 0;
        Theme.Apply(this);
    }

    public Dictionary<string, Keys> Result => _shortcuts;
}

internal sealed class HexViewForm : Form
{
    private readonly RichTextBox _dump = new();
    private readonly TextBox _search = new();
    private readonly byte[] _bytes;

    public HexViewForm(string title, byte[] bytes)
    {
        _bytes = bytes;
        Text = $"Hex view - {title} ({bytes.Length} bytes)";
        Size = new Size(820, 620);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _dump.Dock = DockStyle.Fill;
        _dump.ReadOnly = true;
        _dump.Font = new Font("Consolas", 9.5f);
        _dump.WordWrap = false;
        _dump.Text = BuildDump();

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        _search.Width = 240;
        _search.PlaceholderText = "Search (text or hex like 48 65)";
        _search.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                FindNext();
            }
        };
        var find = new Button { Text = "Find", Width = 60 };
        find.Click += (_, _) => FindNext();
        bar.Controls.Add(_search);
        bar.Controls.Add(find);

        Controls.Add(_dump);
        Controls.Add(bar);
        Theme.Apply(this);
    }

    private string BuildDump()
    {
        var builder = new System.Text.StringBuilder();
        for (var offset = 0; offset < _bytes.Length; offset += 16)
        {
            builder.Append($"{offset:X8}  ");
            var count = Math.Min(16, _bytes.Length - offset);
            for (var i = 0; i < 16; i++)
            {
                builder.Append(i < count ? $"{_bytes[offset + i]:X2} " : "   ");
                if (i == 7)
                {
                    builder.Append(' ');
                }
            }

            builder.Append(' ');
            for (var i = 0; i < count; i++)
            {
                var b = _bytes[offset + i];
                builder.Append(b >= 32 && b < 127 ? (char)b : '.');
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    private void FindNext()
    {
        var query = _search.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        // "48656c" or "48 65 6c" are searched as bytes in the hex column.
        var hex = new string(query.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length >= 4 && hex.Length % 2 == 0 && query.All(c => Uri.IsHexDigit(c) || c == ' '))
        {
            query = string.Join(" ", Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()));
        }

        var start = _dump.SelectionStart + _dump.SelectionLength;
        var index = _dump.Text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            index = _dump.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        }

        if (index < 0)
        {
            return;
        }

        _dump.Select(index, query.Length);
        _dump.ScrollToCaret();
        _dump.Focus();
    }
}

internal sealed class DiskUsageForm : Form
{
    private readonly DriveInfoDto[] _drives;

    public DiskUsageForm(DriveInfoDto[] drives)
    {
        _drives = drives;
        Text = "Disk usage";
        Width = 560;
        Height = 80 + Math.Max(1, drives.Length) * 64;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Paint += (_, eventArgs) => Draw(eventArgs.Graphics);
        Theme.Apply(this);
    }

    private void Draw(Graphics graphics)
    {
        var y = 16;
        using var textBrush = new SolidBrush(Theme.TextColor);
        foreach (var drive in _drives)
        {
            var used = Math.Max(0, drive.TotalBytes - drive.FreeBytes);
            var ratio = drive.TotalBytes > 0 ? (double)used / drive.TotalBytes : 0;
            graphics.DrawString($"{drive.Name} {drive.Label}", SystemFonts.DefaultFont, textBrush, 12, y);
            var bar = new Rectangle(12, y + 18, ClientSize.Width - 40, 16);
            using (var background = new SolidBrush(Theme.SurfaceAlt))
            {
                graphics.FillRectangle(background, bar);
            }

            using (var fill = new SolidBrush(ratio > 0.9 ? Color.OrangeRed : Theme.Accent))
            {
                graphics.FillRectangle(fill, bar.X, bar.Y, (int)(bar.Width * ratio), bar.Height);
            }

            graphics.DrawString(
                $"{Format(used)} / {Format(drive.TotalBytes)} used ({ratio:P0}) - {Format(drive.FreeBytes)} free",
                SystemFonts.DefaultFont,
                textBrush,
                12,
                y + 36);
            y += 64;
        }
    }

    private static string Format(long bytes)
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

internal sealed class ProfileCompareForm : Form
{
    private readonly ComboBox _first = new();
    private readonly ComboBox _second = new();
    private readonly ListView _differences = new();
    private readonly string _profilesDirectory;

    public ProfileCompareForm(string profilesDirectory)
    {
        _profilesDirectory = profilesDirectory;
        Text = "Compare profiles";
        Size = new Size(760, 520);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
        foreach (var combo in new[] { _first, _second })
        {
            combo.Width = 220;
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            bar.Controls.Add(combo);
        }

        var compare = new Button { Text = "Compare", Width = 90 };
        compare.Click += (_, _) => CompareProfiles();
        bar.Controls.Add(compare);

        _differences.View = View.Details;
        _differences.Dock = DockStyle.Fill;
        _differences.FullRowSelect = true;
        _differences.GridLines = true;
        _differences.Columns.Add("Field", 200);
        _differences.Columns.Add("First", 250);
        _differences.Columns.Add("Second", 250);

        Controls.Add(_differences);
        Controls.Add(bar);
        LoadProfiles();
        Theme.Apply(this);
    }

    private void LoadProfiles()
    {
        try
        {
            if (!Directory.Exists(_profilesDirectory))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(_profilesDirectory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                _first.Items.Add(name);
                _second.Items.Add(name);
            }

            if (_first.Items.Count > 0)
            {
                _first.SelectedIndex = 0;
            }

            _second.SelectedIndex = _second.Items.Count > 1 ? 1 : 0;
        }
        catch
        {
            // Best effort.
        }
    }

    private void CompareProfiles()
    {
        if (_first.SelectedItem is not string firstName || _second.SelectedItem is not string secondName)
        {
            return;
        }

        try
        {
            var first = Flatten(File.ReadAllText(Path.Combine(_profilesDirectory, firstName + ".json")));
            var second = Flatten(File.ReadAllText(Path.Combine(_profilesDirectory, secondName + ".json")));
            _differences.BeginUpdate();
            _differences.Items.Clear();
            foreach (var key in first.Keys.Union(second.Keys).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                var a = first.TryGetValue(key, out var valueA) ? valueA : "";
                var b = second.TryGetValue(key, out var valueB) ? valueB : "";
                if (string.Equals(a, b, StringComparison.Ordinal))
                {
                    continue;
                }

                var item = new ListViewItem(key);
                item.SubItems.Add(a);
                item.SubItems.Add(b);
                _differences.Items.Add(item);
            }

            _differences.EndUpdate();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Compare", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Flattens a JSON document to path -> value pairs.</summary>
    private static Dictionary<string, string> Flatten(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        void Walk(System.Text.Json.JsonElement element, string path)
        {
            switch (element.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        Walk(property.Value, path.Length == 0 ? property.Name : path + "." + property.Name);
                    }

                    break;
                case System.Text.Json.JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        Walk(item, $"{path}[{index++}]");
                    }

                    break;
                default:
                    result[path] = element.ToString();
                    break;
            }
        }

        Walk(document.RootElement, "");
        return result;
    }
}

internal sealed class KeyCombosForm : Form
{
    private readonly ListBox _list = new();
    private readonly TextBox _name = new();
    private readonly TextBox _keys = new();
    private readonly Dictionary<string, int[]> _combos;

    public KeyCombosForm(Dictionary<string, int[]> combos)
    {
        _combos = new Dictionary<string, int[]>(combos);
        Text = "Key combos";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(520, 320);

        _list.Location = new Point(12, 12);
        _list.Size = new Size(300, 270);
        _list.SelectedIndexChanged += (_, _) => LoadSelected();
        Controls.Add(_list);

        Controls.Add(new Label { Text = "Name", Location = new Point(324, 12), AutoSize = true });
        _name.Location = new Point(324, 30);
        _name.Width = 180;
        Controls.Add(_name);

        Controls.Add(new Label { Text = "Keys (vk, comma separated)", Location = new Point(324, 58), AutoSize = true });
        _keys.Location = new Point(324, 76);
        _keys.Width = 180;
        _keys.PlaceholderText = "17,16,27";
        Controls.Add(_keys);

        var add = new Button { Text = "Add / update", Location = new Point(324, 106), Size = new Size(100, 26) };
        add.Click += (_, _) =>
        {
            var name = _name.Text.Trim();
            var parts = _keys.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var codes = new List<int>();
            foreach (var part in parts)
            {
                if (!int.TryParse(part, out var vk))
                {
                    MessageBox.Show(this, "Keys must be integer vk codes.", "Key combos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                codes.Add(vk);
            }

            if (name.Length == 0 || codes.Count == 0)
            {
                MessageBox.Show(this, "A name and at least one vk code are required.", "Key combos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _combos[name] = codes.ToArray();
            RefreshList();
        };
        Controls.Add(add);

        var remove = new Button { Text = "Remove", Location = new Point(434, 106), Size = new Size(70, 26) };
        remove.Click += (_, _) =>
        {
            if (_list.SelectedItem is string selected)
            {
                _combos.Remove(selected.Split(" = ")[0]);
                RefreshList();
            }
        };
        Controls.Add(remove);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(354, 282), Size = new Size(75, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(435, 282), Size = new Size(75, 26) };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        RefreshList();
        Theme.Apply(this);
    }

    public Dictionary<string, int[]> Result => _combos;

    private void RefreshList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var (name, keys) in _combos)
        {
            _list.Items.Add($"{name} = {string.Join(",", keys)}");
        }

        _list.EndUpdate();
    }

    private void LoadSelected()
    {
        if (_list.SelectedItem is not string selected)
        {
            return;
        }

        var parts = selected.Split(" = ");
        _name.Text = parts[0];
        _keys.Text = parts.Length > 1 ? parts[1] : "";
    }
}

/// <summary>Searchable documentation browser (README, ROADMAP) shipped with the dashboard.</summary>
internal sealed class DocumentationForm : Form
{
    public DocumentationForm(IReadOnlyDictionary<string, string> documents)
    {
        Text = "Argus documentation";
        Size = new Size(900, 640);
        MinimumSize = new Size(500, 300);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var search = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Search the documentation…" };
        var list = new ListBox { Dock = DockStyle.Left, Width = 220 };
        var content = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 9.5f)
        };

        void Fill(string? query)
        {
            var text = (query ?? "").Trim();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var (key, document) in documents)
            {
                if (text.Length == 0
                    || key.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || document.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    list.Items.Add(key);
                }
            }

            list.EndUpdate();
            if (list.Items.Count > 0)
            {
                list.SelectedIndex = 0;
            }
            else
            {
                content.Text = "No match.";
            }
        }

        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItem is string key && documents.TryGetValue(key, out var document))
            {
                content.Text = document;
            }
        };
        search.TextChanged += (_, _) => Fill(search.Text);

        Controls.Add(content);
        Controls.Add(list);
        Controls.Add(search);
        Theme.Apply(this);
        Fill("");
    }
}

internal sealed class TextListForm : Form
{
    public TextListForm(string title, string[] columns, string[][] rows, Action<string[]>? onRowActivate = null)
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

        if (onRowActivate is not null)
        {
            list.DoubleClick += (_, _) =>
            {
                if (list.SelectedItems.Count > 0)
                {
                    onRowActivate(list.SelectedItems[0].SubItems
                        .Cast<ListViewItem.ListViewSubItem>()
                        .Select(item => item.Text)
                        .ToArray());
                }
            };
        }

        var close = new Button { Text = "Close", Dock = DockStyle.Bottom, Height = 34, DialogResult = DialogResult.Cancel };
        var export = new Button { Text = "Export CSV", Dock = DockStyle.Bottom, Height = 30 };
        export.Click += (_, _) => ExportCsv(title, columns, rows);

        var filterBox = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Filter…" };
        filterBox.TextChanged += (_, _) =>
        {
            var filter = filterBox.Text.Trim();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var row in rows)
                {
                    if (filter.Length == 0
                        || row.Any(value => (value ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)))
                    {
                        list.Items.Add(new ListViewItem(row));
                    }
                }
            }
            finally
            {
                list.EndUpdate();
            }
        };

        Controls.Add(list);
        Controls.Add(export);
        Controls.Add(close);
        Controls.Add(filterBox);
        CancelButton = close;
        Theme.Apply(this);
    }

    private static void ExportCsv(string title, string[] columns, string[][] rows)
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV file|*.csv",
            FileName = string.Join("-", title.Split(Path.GetInvalidFileNameChars())).Trim() + ".csv"
        };
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { string.Join(",", columns.Select(Quote)) };
        lines.AddRange(rows.Select(row => string.Join(",", row.Select(Quote))));
        File.WriteAllLines(dialog.FileName, lines);
    }
}
