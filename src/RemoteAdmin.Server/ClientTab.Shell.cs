using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Interactive remote shell (cmd.exe or PowerShell) with history and output tools.
public sealed partial class ClientTab
{
    private readonly RichTextBox _shellOutput = new();
    private readonly TextBox _shellInput = new();
    private readonly Button _shellStart = new();
    private readonly Button _shellStop = new();
    private readonly Button _shellSend = new();
    private readonly Button _shellClear = new();
    private readonly Button _shellCopy = new();
    private readonly ComboBox _shellType = new();
    private readonly Label _shellStatus = new();
    private readonly List<string> _shellHistory = new();
    private int _shellHistoryIndex = -1;
    private int? _shellId;

    private TabPage CreateShellTab()
    {
        var page = new TabPage("Shell");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true };

        _shellType.DropDownStyle = ComboBoxStyle.DropDownList;
        _shellType.Items.AddRange(new object[] { "Command prompt", "PowerShell" });
        _shellType.SelectedIndex = 0;
        _shellType.Width = 130;

        _shellStart.Text = "Start";
        _shellStart.Width = 60;
        _shellStart.Click += ShellStart;

        _shellStop.Text = "Stop";
        _shellStop.Width = 60;
        _shellStop.Enabled = false;
        _shellStop.Click += ShellStop;

        _shellClear.Text = "Clear";
        _shellClear.Width = 60;
        _shellClear.Click += (_, _) => _shellOutput.Clear();

        _shellCopy.Text = "Copy";
        _shellCopy.Width = 60;
        _shellCopy.Click += (_, _) =>
        {
            if (_shellOutput.TextLength > 0)
            {
                Clipboard.SetText(_shellOutput.Text);
                _shellStatus.Text = "Output copied";
            }
        };

        _shellStatus.Text = "Shell not running";
        _shellStatus.AutoSize = true;
        _shellStatus.Padding = new Padding(8, 7, 0, 0);

        var export = new Button { Text = "Export", Width = 65 };
        export.Click += ExportShellOutput;

        toolbar.Controls.AddRange(new Control[]
        {
            _shellType, _shellStart, _shellStop, _shellClear, _shellCopy, export, _shellStatus,
            Quick("whoami"), Quick("ipconfig"), Quick("systeminfo"), Quick("tasklist")
        });

        Button Quick(string command)
        {
            var button = new Button { Text = command, Width = 80 };
            button.Click += async (_, _) => await RunShellLineAsync(command);
            return button;
        }

        _shellOutput.Dock = DockStyle.Fill;
        _shellOutput.ReadOnly = true;
        _shellOutput.BackColor = Color.Black;
        _shellOutput.ForeColor = Color.Gainsboro;
        _shellOutput.Font = new Font("Consolas", 9.5f);
        _shellOutput.WordWrap = false;
        _shellOutput.ScrollBars = RichTextBoxScrollBars.Both;

        var inputPanel = new Panel { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(2) };
        _shellInput.Dock = DockStyle.Fill;
        _shellInput.Enabled = false;
        _shellInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                SendShellCommand();
            }
            else if (e.KeyCode == Keys.Up)
            {
                e.SuppressKeyPress = true;
                NavigateHistory(-1);
            }
            else if (e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                NavigateHistory(1);
            }
        };

        _shellSend.Text = "Send";
        _shellSend.Dock = DockStyle.Right;
        _shellSend.Width = 80;
        _shellSend.Enabled = false;
        _shellSend.Click += (_, _) => SendShellCommand();

        inputPanel.Controls.Add(_shellInput);
        inputPanel.Controls.Add(_shellSend);

        page.Controls.Add(_shellOutput);
        page.Controls.Add(inputPanel);
        page.Controls.Add(toolbar);
        return page;
    }

    private void NavigateHistory(int direction)
    {
        if (_shellHistory.Count == 0)
        {
            return;
        }

        if (_shellHistoryIndex < 0)
        {
            _shellHistoryIndex = _shellHistory.Count;
        }

        _shellHistoryIndex = Math.Clamp(_shellHistoryIndex + direction, 0, _shellHistory.Count);
        _shellInput.Text = _shellHistoryIndex < _shellHistory.Count ? _shellHistory[_shellHistoryIndex] : "";
        _shellInput.SelectionStart = _shellInput.TextLength;
    }

    private async void ShellStart(object? sender, EventArgs e)
    {
        try
        {
            var shellType = _shellType.SelectedIndex == 1 ? "powershell" : "cmd";
            var response = await RequestAsync(Commands.ShellStart, new { shellType });
            var started = response.As<ShellStartDto>() ?? throw new InvalidDataException("Invalid shell response");
            _shellId = started.ShellId;
            _shellStart.Enabled = false;
            _shellStop.Enabled = true;
            _shellInput.Enabled = true;
            _shellSend.Enabled = true;
            _shellStatus.Text = $"{started.ShellType} #{started.ShellId} running";
            _shellHistory.Clear();
            _shellHistoryIndex = -1;
            AppendShellText($"{started.ShellType} shell #{started.ShellId} started.\r\n", false);
            _shellInput.Focus();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ShellStop(object? sender, EventArgs e)
    {
        var id = _shellId;
        _shellId = null;
        _shellStart.Enabled = true;
        _shellStop.Enabled = false;
        _shellInput.Enabled = false;
        _shellSend.Enabled = false;
        _shellStatus.Text = "Shell not running";
        if (id is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ShellStop, new { shellId = id });
        }
        catch
        {
            // Connection may be gone.
        }
    }

    private async void SendShellCommand()
    {
        if (_shellId is null)
        {
            return;
        }

        var line = _shellInput.Text;
        _shellInput.Clear();
        if (line.Length > 0)
        {
            _shellHistory.Add(line);
            _shellHistoryIndex = -1;
        }

        await RunShellLineAsync(line);
    }

    private async Task RunShellLineAsync(string line)
    {
        if (_shellId is not { } id)
        {
            _shellStatus.Text = "Start a shell first";
            return;
        }

        AppendShellText($"> {line}\r\n", false);
        try
        {
            await RequestAsync(Commands.ShellWrite, new { shellId = id, line });
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ExportShellOutput(object? sender, EventArgs e)
    {
        if (_shellOutput.TextLength == 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "Text file|*.txt",
            FileName = $"shell-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        File.WriteAllText(dialog.FileName, _shellOutput.Text);
        _shellStatus.Text = $"Exported {Path.GetFileName(dialog.FileName)}";
    }

    private void OnAgentEvent(Message message)
    {
        switch (message.Command)
        {
            case Commands.ShellOutput:
            {
                var output = message.As<ShellOutputDto>();
                if (output is null || output.ShellId != _shellId)
                {
                    return;
                }

                if (IsDisposed || !IsHandleCreated)
                {
                    return;
                }

                BeginInvoke(() => AppendShellText(output.Text, output.IsError));
                break;
            }

            case Commands.ShellExit:
            {
                var exit = message.As<ShellExitDto>();
                if (exit is null || exit.ShellId != _shellId)
                {
                    return;
                }

                _shellId = null;
                if (IsDisposed || !IsHandleCreated)
                {
                    return;
                }

                BeginInvoke(() =>
                {
                    _shellStart.Enabled = true;
                    _shellStop.Enabled = false;
                    _shellInput.Enabled = false;
                    _shellSend.Enabled = false;
                    _shellStatus.Text = "Shell exited";
                    AppendShellText("Shell exited.\r\n", true);
                });
                break;
            }
        }
    }

    private void AppendShellText(string text, bool isError)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_shellOutput.TextLength > 500_000)
        {
            _shellOutput.Clear();
        }

        _shellOutput.SelectionStart = _shellOutput.TextLength;
        _shellOutput.SelectionLength = 0;
        _shellOutput.SelectionColor = isError ? Color.IndianRed : _shellOutput.ForeColor;
        _shellOutput.AppendText(text);
        _shellOutput.SelectionColor = _shellOutput.ForeColor;
        _shellOutput.ScrollToCaret();
    }

    private void CleanupShell()
    {
        var id = _shellId;
        _shellId = null;
        if (id is not null && !_connection.IsClosed)
        {
            _ = StopShellQuietlyAsync(id.Value);
        }
    }

    private async Task StopShellQuietlyAsync(int id)
    {
        try
        {
            await _connection.RequestAsync(Commands.ShellStop, new { shellId = id }, TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Connection already gone.
        }
    }
}
