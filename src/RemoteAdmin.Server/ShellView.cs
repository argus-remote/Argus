using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// One interactive remote shell (cmd.exe or PowerShell) with its own output, input,
/// history, snippets and macros. Several can run at once for the same client.
/// </summary>
internal sealed class ShellView : UserControl
{
    private readonly AgentConnection _connection;
    private readonly RichTextBox _output = new();
    private readonly TextBox _input = new();
    private readonly Button _start = new();
    private readonly Button _stop = new();
    private readonly Button _send = new();
    private readonly Button _clear = new();
    private readonly Button _copy = new();
    private readonly ComboBox _shellType = new();
    private readonly ComboBox _snippets = new();
    private readonly Button _macroRecord = new();
    private readonly Button _macroPlay = new();
    private readonly List<string> _macroLines = new();
    private readonly List<string> _history = new();
    private readonly Label _status = new();
    private readonly NumericUpDown _fontSize = new();
    private readonly CheckBox _autoScroll = new();
    private readonly CheckBox _shareHistory = new();
    private bool _macroRecording;
    private int _historyIndex = -1;
    private int? _shellId;
    private bool _disposed;

    public ShellView(AgentConnection connection)
    {
        _connection = connection;
        _history.AddRange(LoadHistory());
        _connection.EventReceived += OnAgentEvent;
        BuildUi();
        Disposed += (_, _) => Cleanup();
        Theme.Apply(this);
    }

    public string OutputText => _output.Text;

    private void BuildUi()
    {
        Dock = DockStyle.Fill;
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };

        _shellType.DropDownStyle = ComboBoxStyle.DropDownList;
        _shellType.Items.AddRange(new object[] { "Command prompt", "PowerShell" });
        _shellType.SelectedIndex = 0;
        _shellType.Width = 130;

        _start.Text = "Start";
        _start.Width = 60;
        _start.Click += StartShell;

        _stop.Text = "Stop";
        _stop.Width = 60;
        _stop.Enabled = false;
        _stop.Click += StopShell;

        _clear.Text = "Clear";
        _clear.Width = 60;
        _clear.Click += (_, _) => _output.Clear();

        _copy.Text = "Copy";
        _copy.Width = 60;
        _copy.Click += (_, _) =>
        {
            if (_output.TextLength > 0)
            {
                Clipboard.SetText(_output.Text);
                _status.Text = "Output copied";
            }
        };

        _status.Text = "Shell not running";
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);

        var export = new Button { Text = "Export", Width = 65 };
        export.Click += ExportOutput;

        var scriptEditor = new Button { Text = "Editor…", Width = 75 };
        scriptEditor.Click += (_, _) =>
        {
            using var editor = new ScriptEditorForm(_connection, () => _shellId);
            editor.ShowDialog(FindForm());
        };

        _snippets.DropDownStyle = ComboBoxStyle.DropDownList;
        _snippets.Width = 150;
        foreach (var snippet in LoadSnippets())
        {
            _snippets.Items.Add(snippet);
        }

        _snippets.SelectedIndexChanged += (_, _) =>
        {
            if (_snippets.SelectedItem is string snippet)
            {
                _input.Text = snippet;
                _input.Focus();
            }
        };

        var saveSnippet = new Button { Text = "Save snippet", Width = 90 };
        saveSnippet.Click += (_, _) => SaveSnippet();

        _macroRecord.Text = "● Macro";
        _macroRecord.Width = 80;
        _macroRecord.Click += (_, _) =>
        {
            _macroRecording = !_macroRecording;
            if (_macroRecording)
            {
                _macroLines.Clear();
                _macroRecord.Text = "■ Macro";
            }
            else
            {
                _macroRecord.Text = "● Macro";
            }

            _status.Text = _macroRecording ? "Recording macro…" : $"{_macroLines.Count} command(s) recorded";
        };

        _macroPlay.Text = "▶ Macro";
        _macroPlay.Width = 80;
        _macroPlay.Click += async (_, _) => await PlayMacroAsync();

        _autoScroll.Text = "Auto-scroll";
        _autoScroll.AutoSize = true;
        _autoScroll.Padding = new Padding(8, 7, 0, 0);
        _autoScroll.Checked = true;

        _shareHistory.Text = "Share history";
        _shareHistory.AutoSize = true;
        _shareHistory.Padding = new Padding(8, 7, 0, 0);

        _fontSize.Minimum = 6;
        _fontSize.Maximum = 24;
        _fontSize.Value = 9.5m;
        _fontSize.DecimalPlaces = 1;
        _fontSize.Increment = 0.5m;
        _fontSize.Width = 50;
        _fontSize.Margin = new Padding(8, 3, 0, 0);
        _fontSize.ValueChanged += (_, _) => _output.Font = new Font("Consolas", (float)_fontSize.Value);

        toolbar.Controls.AddRange(new Control[]
        {
            _shellType, _start, _stop, _clear, _copy, export, scriptEditor, _status,
            _snippets, saveSnippet, _macroRecord, _macroPlay, _autoScroll, _shareHistory, _fontSize,
            Quick("whoami"), Quick("ipconfig"), Quick("systeminfo"), Quick("tasklist")
        });

        Button Quick(string command)
        {
            var button = new Button { Text = command, Width = 80 };
            button.Click += async (_, _) => await RunLineAsync(command);
            return button;
        }

        _output.Dock = DockStyle.Fill;
        _output.ReadOnly = true;
        _output.BackColor = Color.Black;
        _output.ForeColor = Color.Gainsboro;
        _output.Font = new Font("Consolas", 9.5f);
        _output.WordWrap = false;
        _output.ScrollBars = RichTextBoxScrollBars.Both;
        _output.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Control && eventArgs.KeyCode == Keys.F)
            {
                eventArgs.SuppressKeyPress = true;
                SearchOutput();
            }
        };

        var inputPanel = new Panel { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(2) };
        _input.Dock = DockStyle.Fill;
        _input.Enabled = false;
        _input.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                SendCommand();
            }
            else if (eventArgs.KeyCode == Keys.Up)
            {
                eventArgs.SuppressKeyPress = true;
                NavigateHistory(-1);
            }
            else if (eventArgs.KeyCode == Keys.Down)
            {
                eventArgs.SuppressKeyPress = true;
                NavigateHistory(1);
            }
            else if (eventArgs.KeyCode == Keys.Tab)
            {
                eventArgs.SuppressKeyPress = true;
                CompleteFromHistory();
            }
        };

        _send.Text = "Send";
        _send.Dock = DockStyle.Right;
        _send.Width = 80;
        _send.Enabled = false;
        _send.Click += (_, _) => SendCommand();

        inputPanel.Controls.Add(_input);
        inputPanel.Controls.Add(_send);

        Controls.Add(_output);
        Controls.Add(inputPanel);
        Controls.Add(toolbar);
    }

    private Task<Message> RequestAsync(string command, object? payload = null, int timeoutSeconds = 30)
    {
        if (RoleContext.ReadOnly && RoleContext.IsWriteCommand(command))
        {
            throw new InvalidOperationException("Read-only mode: this action is blocked.");
        }

        return _connection.RequestAsync(command, payload, TimeSpan.FromSeconds(timeoutSeconds));
    }

    private void ShowError(Exception exception) =>
        MessageBox.Show(FindForm(), exception.Message, "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Error);

    private void SearchOutput()
    {
        var query = PromptForm.Show(FindForm(), "Search output", "Text:");
        if (string.IsNullOrEmpty(query))
        {
            return;
        }

        var start = Math.Min(_output.TextLength, _output.SelectionStart + _output.SelectionLength);
        var index = _output.Text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            index = _output.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        }

        if (index < 0)
        {
            _status.Text = $"'{query}' not found";
            return;
        }

        _output.Focus();
        _output.Select(index, query.Length);
        _output.ScrollToCaret();
        _status.Text = $"Found at offset {index}";
    }

    /// <summary>Tab completes the current input from the most recent matching history line.</summary>
    private void CompleteFromHistory()
    {
        var prefix = _input.Text;
        var match = _history.LastOrDefault(line =>
            line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && line.Length > prefix.Length);
        if (match is null)
        {
            return;
        }

        _input.Text = match;
        _input.SelectionStart = _input.TextLength;
    }

    private void NavigateHistory(int direction)
    {
        if (_history.Count == 0)
        {
            return;
        }

        if (_historyIndex < 0)
        {
            _historyIndex = _history.Count;
        }

        _historyIndex = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        _input.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
        _input.SelectionStart = _input.TextLength;
    }

    private async void StartShell(object? sender, EventArgs e)
    {
        try
        {
            var shellType = _shellType.SelectedIndex == 1 ? "powershell" : "cmd";
            var response = await RequestAsync(Commands.ShellStart, new { shellType });
            var started = response.As<ShellStartDto>() ?? throw new InvalidDataException("Invalid shell response");
            _shellId = started.ShellId;
            _start.Enabled = false;
            _stop.Enabled = true;
            _input.Enabled = true;
            _send.Enabled = true;
            _status.Text = $"{started.ShellType} #{started.ShellId} running";
            _historyIndex = -1;
            AppendText($"{started.ShellType} shell #{started.ShellId} started.\r\n", false);
            _input.Focus();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void StopShell(object? sender, EventArgs e)
    {
        var id = _shellId;
        _shellId = null;
        _start.Enabled = true;
        _stop.Enabled = false;
        _input.Enabled = false;
        _send.Enabled = false;
        _status.Text = "Shell not running";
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

    private async void SendCommand()
    {
        if (_shellId is null)
        {
            return;
        }

        var line = _input.Text;
        _input.Clear();
        if (line.Length > 0)
        {
            _history.Add(line);
            SaveHistoryLine(line);
            _historyIndex = -1;
            if (_macroRecording)
            {
                _macroLines.Add(line);
            }
        }

        await RunLineAsync(line);
    }

    private async Task RunLineAsync(string line)
    {
        if (_shellId is not { } id)
        {
            _status.Text = "Start a shell first";
            return;
        }

        AppendText($"> {line}\r\n", false);
        try
        {
            await RequestAsync(Commands.ShellWrite, new { shellId = id, line });
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private static string SnippetsPath => Path.Combine(AppContext.BaseDirectory, "shell-snippets.txt");

    private static List<string> LoadSnippets()
    {
        try
        {
            return File.Exists(SnippetsPath)
                ? File.ReadAllLines(SnippetsPath).Where(line => line.Trim().Length > 0).ToList()
                : new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private void SaveSnippet()
    {
        var line = _input.Text.Trim();
        if (line.Length == 0)
        {
            return;
        }

        if (!_snippets.Items.Contains(line))
        {
            _snippets.Items.Add(line);
        }

        try
        {
            File.WriteAllLines(SnippetsPath, _snippets.Items.Cast<object>().Select(item => item.ToString() ?? ""));
        }
        catch
        {
            // Snippets are best effort.
        }
    }

    /// <summary>Replays the recorded commands in this shell.</summary>
    private async Task PlayMacroAsync()
    {
        if (_shellId is null || _macroLines.Count == 0)
        {
            _status.Text = "Nothing to replay (start a shell and record a macro).";
            return;
        }

        _status.Text = $"Replaying {_macroLines.Count} command(s)…";
        var variables = new Dictionary<string, string>();
        foreach (var line in _macroLines.ToArray())
        {
            var lineToRun = line;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(line, "%\\d"))
            {
                var token = match.Value;
                if (!variables.TryGetValue(token, out var value))
                {
                    value = PromptForm.Show(FindForm(), "Macro variable", $"Value for {token}:") ?? "";
                    variables[token] = value;
                }

                lineToRun = lineToRun.Replace(token, value);
            }

            await RunLineAsync(lineToRun);
            await Task.Delay(200);
        }

        _status.Text = "Macro replayed.";
    }

    private string HistoryKey =>
        _shareHistory.Checked
            ? "shared"
            : (_connection.Hello?.Name ?? "unknown").Replace('\\', '_').Replace('/', '_');

    private string HistoryPath => Path.Combine(AppContext.BaseDirectory, "history", HistoryKey + ".txt");

    private List<string> LoadHistory()
    {
        try
        {
            return File.Exists(HistoryPath)
                ? File.ReadAllLines(HistoryPath).Where(line => line.Length > 0).ToList()
                : new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private void SaveHistoryLine(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
            var lines = File.Exists(HistoryPath) ? File.ReadAllLines(HistoryPath).ToList() : new List<string>();
            if (lines.Count > 0 && lines[^1] == line)
            {
                return;
            }

            lines.Add(line);
            if (lines.Count > 200)
            {
                lines.RemoveRange(0, lines.Count - 200);
            }

            File.WriteAllLines(HistoryPath, lines);
        }
        catch
        {
            // History is best effort.
        }
    }

    private void ExportOutput(object? sender, EventArgs e)
    {
        if (_output.TextLength == 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "HTML file|*.html|Text file|*.txt",
            FileName = $"shell-{DateTime.Now:yyyyMMdd-HHmmss}.html"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        if (dialog.FilterIndex == 2)
        {
            File.WriteAllText(dialog.FileName, _output.Text);
        }
        else
        {
            File.WriteAllText(dialog.FileName, BuildHtml());
        }

        _status.Text = $"Exported {Path.GetFileName(dialog.FileName)}";
    }

    /// <summary>Converts the colored output to HTML spans (capped to keep it fast).</summary>
    private string BuildHtml()
    {
        const int maxChars = 100_000;
        var text = _output.Text;
        var length = Math.Min(text.Length, maxChars);
        var builder = new System.Text.StringBuilder(
            "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Argus shell</title></head>" +
            "<body style=\"background:#111;color:#ddd\"><pre style=\"font-family:Consolas,monospace;font-size:13px\">");
        var index = 0;
        while (index < length)
        {
            _output.Select(index, 1);
            var color = _output.SelectionColor;
            var start = index;
            while (index < length)
            {
                _output.Select(index, 1);
                if (_output.SelectionColor != color)
                {
                    break;
                }

                index++;
            }

            var run = System.Net.WebUtility.HtmlEncode(text[start..index]);
            builder.Append($"<span style=\"color:#{color.R:X2}{color.G:X2}{color.B:X2}\">{run}</span>");
        }

        builder.Append("</pre></body></html>");
        _output.Select(0, 0);
        return builder.ToString();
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

                BeginInvoke(() => AppendText(output.Text, output.IsError));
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
                    _start.Enabled = true;
                    _stop.Enabled = false;
                    _input.Enabled = false;
                    _send.Enabled = false;
                    _status.Text = $"Shell exited ({exit.ExitCode})";
                    AppendText($"Shell exited with code {exit.ExitCode}.\r\n", true);
                });
                break;
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex AnsiPattern =
        new(@"\x1B\[([0-9;]*)m", System.Text.RegularExpressions.RegexOptions.Compiled);

    private void AppendText(string text, bool isError)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_output.TextLength > 500_000)
        {
            _output.Clear();
        }

        var defaultColor = isError ? Color.IndianRed : _output.ForeColor;
        var color = defaultColor;
        var offset = 0;
        foreach (System.Text.RegularExpressions.Match match in AnsiPattern.Matches(text))
        {
            AppendSegment(text[offset..match.Index], color);
            color = ApplyAnsiCodes(color, defaultColor, match.Groups[1].Value);
            offset = match.Index + match.Length;
        }

        AppendSegment(text[offset..], color);
        _output.SelectionColor = _output.ForeColor;
        if (_autoScroll.Checked)
        {
            _output.ScrollToCaret();
        }
    }

    private void AppendSegment(string segment, Color color)
    {
        if (segment.Length == 0)
        {
            return;
        }

        _output.SelectionStart = _output.TextLength;
        _output.SelectionLength = 0;
        _output.SelectionColor = color;
        _output.AppendText(segment);
    }

    /// <summary>Applies SGR codes (30-37, 90-97, reset) on top of the current color.</summary>
    private static Color ApplyAnsiCodes(Color current, Color defaultColor, string codes)
    {
        var parts = codes.Split(';');
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out var code))
            {
                continue;
            }

            // 256-color foreground: ESC[38;5;N m
            if (code == 38 && index + 2 < parts.Length && parts[index + 1] == "5" && int.TryParse(parts[index + 2], out var palette))
            {
                current = Color256(palette);
                index += 2;
                continue;
            }

            current = code switch
            {
                0 => defaultColor,
                30 => Color.Black,
                31 => Color.IndianRed,
                32 => Color.LightGreen,
                33 => Color.Khaki,
                34 => Color.CornflowerBlue,
                35 => Color.MediumOrchid,
                36 => Color.CadetBlue,
                37 => Color.Gainsboro,
                90 => Color.Gray,
                91 => Color.Salmon,
                92 => Color.LimeGreen,
                93 => Color.Yellow,
                94 => Color.DodgerBlue,
                95 => Color.Violet,
                96 => Color.Cyan,
                97 => Color.White,
                _ => current
            };
        }

        return current;
    }

    /// <summary>xterm 256-color palette (16 base + 216 cube + 24 grays).</summary>
    private static Color Color256(int index)
    {
        index = Math.Clamp(index, 0, 255);
        if (index < 16)
        {
            return index switch
            {
                0 => Color.Black,
                1 => Color.DarkRed,
                2 => Color.DarkGreen,
                3 => Color.Olive,
                4 => Color.Navy,
                5 => Color.Purple,
                6 => Color.Teal,
                7 => Color.Silver,
                8 => Color.Gray,
                9 => Color.Red,
                10 => Color.Lime,
                11 => Color.Yellow,
                12 => Color.Blue,
                13 => Color.Fuchsia,
                14 => Color.Aqua,
                _ => Color.White
            };
        }

        if (index < 232)
        {
            var value = index - 16;
            return Color.FromArgb(value / 36 * 51, value / 6 % 6 * 51, value % 6 * 51);
        }

        var level = 8 + (index - 232) * 10;
        return Color.FromArgb(level, level, level);
    }

    private void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _connection.EventReceived -= OnAgentEvent;
        var id = _shellId;
        _shellId = null;
        if (id is not null && !_connection.IsClosed)
        {
            _ = StopQuietlyAsync(id.Value);
        }
    }

    private async Task StopQuietlyAsync(int id)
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
