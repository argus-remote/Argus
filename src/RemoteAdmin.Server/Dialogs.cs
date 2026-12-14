using RemoteAdmin.Shared;
using System.Security.Cryptography;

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

    public static string? Show(IWin32Window? owner, string title, string label, string value = "")
    {
        using var form = new PromptForm(title, label, value);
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
    private readonly TextBox _psk = new();
    private readonly CheckBox _autoStart = new();
    private readonly CheckBox _openOnConnect = new();
    private readonly CheckBox _startWithWindows = new();
    private readonly Label _certificateInfo = new();

    public SettingsForm(ServerConfig config, string fingerprint, string certificatePath)
    {
        Text = "Server settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 362);

        var portLabel = new Label { Text = "Listening port", Location = new Point(12, 12), AutoSize = true };
        _port.Location = new Point(12, 30);
        _port.Width = 100;
        _port.Minimum = 1;
        _port.Maximum = 65535;
        _port.Value = Math.Clamp(config.Port, 1, 65535);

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

        var certificateGroup = new GroupBox
        {
            Text = "TLS certificate",
            Location = new Point(12, 186),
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

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(312, 322), Size = new Size(75, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(393, 322), Size = new Size(75, 28) };

        Controls.AddRange(new Control[] { portLabel, _port, pskLabel, _psk, generatePsk, _autoStart, _openOnConnect, _startWithWindows, certificateGroup, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
    }

    public bool RegenerateCertificate { get; private set; }

    public int Port => (int)_port.Value;

    public bool AutoStart => _autoStart.Checked;

    public bool OpenOnConnect => _openOnConnect.Checked;

    public bool StartWithWindows => _startWithWindows.Checked;

    public string? Psk => string.IsNullOrWhiteSpace(_psk.Text) ? null : _psk.Text.Trim();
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
        _save.Text = "Save";
        _save.Width = 80;
        _save.Enabled = isNew;
        _save.Click += async (_, _) => await SaveAsync();
        var close = new Button { Text = "Close", Width = 80 };
        close.Click += (_, _) => Close();
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);
        toolbar.Controls.AddRange(new Control[] { reload, _save, close, _status });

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
                new { path = _remotePath, maxBytes = 4 * 1024 * 1024 },
                TimeSpan.FromSeconds(60));
            var file = response.As<TextFileDto>() ?? throw new InvalidDataException("Invalid text response");
            _text.Text = file.Text;
            _save.Enabled = !file.IsBinary && !file.Truncated;
            _status.Text = file.IsBinary
                ? "Binary file - read only"
                : file.Truncated
                    ? $"Truncated ({FormatSize(file.Size)}) - read only"
                    : $"{FormatSize(file.Size)} - editable";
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
