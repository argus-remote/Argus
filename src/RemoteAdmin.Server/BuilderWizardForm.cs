namespace RemoteAdmin.Server;

/// <summary>
/// Three-question assistant for the client builder: usage profile, server address and
/// autostart method. The builder applies the answers to its own controls.
/// </summary>
internal sealed class BuilderWizardForm : Form
{
    private readonly RadioButton _standard = new() { Text = "Standard admin (visible, UAC prompt)", Checked = true };
    private readonly RadioButton _discreet = new() { Text = "Discreet (hidden files, no UAC)" };
    private readonly RadioButton _stealth = new() { Text = "Stealth (hidden, random delay, waits for network)" };
    private readonly TextBox _host = new();
    private readonly NumericUpDown _port = new();
    private readonly RadioButton _startup = new() { Text = "Startup folder", Checked = true };
    private readonly RadioButton _runKey = new() { Text = "Run key" };
    private readonly RadioButton _task = new() { Text = "Scheduled task" };

    public BuilderWizardForm(string host, int port, bool hidden, string autostart)
    {
        Text = "Guided configuration";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 330);

        Controls.Add(new Label
        {
            Text = "1. Usage profile",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Location = new Point(14, 12)
        });
        var y = 34;
        foreach (var radio in new[] { _standard, _discreet, _stealth })
        {
            radio.AutoSize = true;
            radio.Location = new Point(20, y);
            Controls.Add(radio);
            y += 24;
        }

        if (hidden)
        {
            _discreet.Checked = true;
        }

        Controls.Add(new Label
        {
            Text = "2. Server address",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Location = new Point(14, 116)
        });
        _host.Location = new Point(20, 138);
        _host.Width = 280;
        _host.Text = host;
        _host.PlaceholderText = "host name or IP";
        _port.Location = new Point(310, 138);
        _port.Width = 80;
        _port.Minimum = 1;
        _port.Maximum = 65535;
        _port.Value = Math.Clamp(port, 1, 65535);
        Controls.Add(_host);
        Controls.Add(_port);

        Controls.Add(new Label
        {
            Text = "3. Autostart",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Location = new Point(14, 178)
        });
        y = 200;
        foreach (var radio in new[] { _startup, _runKey, _task })
        {
            radio.AutoSize = true;
            radio.Location = new Point(20, y);
            Controls.Add(radio);
            y += 24;
        }

        _startup.Checked = autostart == "startup";
        _runKey.Checked = autostart == "runkey";
        _task.Checked = autostart == "task";

        var ok = new Button { Text = "Apply", DialogResult = DialogResult.OK, Location = new Point(280, 292), Size = new Size(80, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(366, 292), Size = new Size(80, 28) };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);
        Localization.Translate(this);
    }

    public string Profile => _standard.Checked ? "Standard" : _discreet.Checked ? "Discreet" : "Stealth";

    public string ServerHost => _host.Text.Trim();

    public int ServerPort => (int)_port.Value;

    public string Autostart => _startup.Checked ? "startup" : _runKey.Checked ? "runkey" : "task";
}
