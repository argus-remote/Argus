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
    private readonly TextBox _outputFilter = new();
    private readonly Button _start = new();
    private readonly Button _stop = new();
    private readonly Button _send = new();
    private readonly Button _sendRaw = new();
    private readonly Button _clear = new();
    private readonly Button _copy = new();
    private readonly ComboBox _shellType = new();
    private readonly ComboBox _snippets = new();
    private readonly Button _macroRecord = new();
    private readonly Button _macroPlay = new();
    private readonly List<string> _macroLines = new();
    private readonly List<string> _history = new();
    private Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _shellStartup = new();
    private readonly Label _status = new();
    private readonly NumericUpDown _fontSize = new();
    private readonly CheckBox _autoScroll = new();
    private readonly CheckBox _tail = new();
    private readonly CheckBox _dryRun = new();
    private readonly CheckBox _shareHistory = new();
    private readonly CheckBox _watch = new();
    private readonly NumericUpDown _watchSeconds = new();
    private readonly System.Windows.Forms.Timer _watchTimer = new() { Interval = 5000 };
    private string _lastCommand = "";
    private long _commandStarted;
    private bool _macroRecording;
    private int _historyIndex = -1;
    private int? _shellId;
    private bool _disposed;

    public ShellView(AgentConnection connection)
    {
        _connection = connection;
        _history.AddRange(LoadHistory());
        _aliases = LoadAliases();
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

        var environment = new Button { Text = "Env…", Width = 60 };
        environment.Click += (_, _) =>
        {
            var value = PromptForm.Show(
                FindForm(),
                "Shell environment",
                "NAME=value; NAME2=value2 (empty = none):",
                string.Join("; ", _shellEnvironment.Select(pair => $"{pair.Key}={pair.Value}")));
            if (value is null)
            {
                return;
            }

            _shellEnvironment.Clear();
            foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var separator = part.IndexOf('=');
                if (separator > 0)
                {
                    _shellEnvironment[part[..separator].Trim()] = part[(separator + 1)..].Trim();
                }
            }

            _status.Text = $"{_shellEnvironment.Count} environment variable(s) for the next shell.";
        };

        _clear.Text = "Clear";
        _clear.Width = 60;
        _clear.Click += (_, _) => _output.Clear();

        _copy.Text = "Copy";
        _copy.Width = 60;
        _copy.Click += (_, _) =>
        {
            if (_output.TextLength > 0)
            {
                ClipboardHelper.SetText(_output.Text);
                _status.Text = "Output copied";
            }
        };

        _status.Text = "Shell not running";
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 7, 0, 0);

        var export = new Button { Text = "Export", Width = 65 };
        export.Click += ExportOutput;

        var aliases = new Button { Text = "Aliases…", Width = 75 };
        aliases.Click += (_, _) => EditAliases();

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

        var historyMacro = new Button { Text = "History → macro", Width = 110 };
        historyMacro.Click += async (_, _) =>
        {
            var count = PromptForm.Show(FindForm(), "Replay history", "Number of last commands:", "5");
            if (!int.TryParse(count, out var number) || number <= 0)
            {
                return;
            }

            _macroLines.Clear();
            _macroLines.AddRange(_history.TakeLast(number));
            if (_macroLines.Count == 0)
            {
                _status.Text = "No history to replay.";
                return;
            }

            await PlayMacroAsync();
        };

        var runAt = new Button { Text = "Run at…", Width = 70 };
        runAt.Click += async (_, _) =>
        {
            var line = _input.Text;
            if (line.Length == 0)
            {
                _status.Text = "Type the command first, then schedule it.";
                return;
            }

            var time = PromptForm.Show(FindForm(), "Run at", "Start time (HH:mm):", DateTime.Now.AddMinutes(1).ToString("HH:mm"));
            if (!TimeSpan.TryParse(time, out var at))
            {
                return;
            }

            var target = DateTime.Today + at;
            if (target < DateTime.Now)
            {
                target = target.AddDays(1);
            }

            AppendText($"> [scheduled {target:HH:mm}] {line}\r\n", false);
            _input.Clear();
            await Task.Delay(target - DateTime.Now);
            await RunLineAsync(line);
        };

        _autoScroll.Text = "Auto-scroll";
        _autoScroll.AutoSize = true;
        _autoScroll.Padding = new Padding(8, 7, 0, 0);
        _autoScroll.Checked = true;

        _tail.Text = "Tail";
        _tail.AutoSize = true;
        _tail.Padding = new Padding(8, 7, 0, 0);
        _tail.Checked = true;

        _dryRun.Text = "Dry run";
        _dryRun.AutoSize = true;
        _dryRun.Padding = new Padding(8, 7, 0, 0);

        _shareHistory.Text = "Share history";
        _shareHistory.AutoSize = true;
        _shareHistory.Padding = new Padding(8, 7, 0, 0);

        // Watch mode: re-run the last command on a timer (small monitoring loop).
        _watch.Text = "Watch";
        _watch.AutoSize = true;
        _watch.Padding = new Padding(8, 7, 0, 0);
        _watch.CheckedChanged += (_, _) =>
        {
            if (_watch.Checked)
            {
                _watchTimer.Start();
            }
            else
            {
                _watchTimer.Stop();
            }
        };
        _watchSeconds.Minimum = 1;
        _watchSeconds.Maximum = 120;
        _watchSeconds.Value = 5;
        _watchSeconds.Width = 50;
        _watchSeconds.Margin = new Padding(2, 3, 0, 0);
        _watchSeconds.ValueChanged += (_, _) => _watchTimer.Interval = (int)_watchSeconds.Value * 1000;
        _watchTimer.Tick += async (_, _) =>
        {
            if (_shellId is not null && _lastCommand.Length > 0)
            {
                await RunLineAsync(_lastCommand);
            }
        };

        // Persistent output filter: only lines containing the text are displayed.
        _outputFilter.Width = 130;
        _outputFilter.PlaceholderText = "Filter output (re: for regex)…";
        _outputFilter.Margin = new Padding(8, 3, 0, 0);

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
            _shellType, _start, _stop, environment, _clear, _copy, export, aliases, scriptEditor, _status,
            _snippets, saveSnippet, _macroRecord, _macroPlay, historyMacro, runAt, _autoScroll, _tail, _dryRun, _shareHistory, _watch, _watchSeconds, _outputFilter, _fontSize,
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

        var outputMenu = new ContextMenuStrip();
        outputMenu.Items.Add("Copy selection", null, (_, _) =>
        {
            if (_output.SelectionLength > 0)
            {
                ClipboardHelper.SetText(_output.SelectedText);
            }
        });
        outputMenu.Items.Add("Copy all", null, (_, _) =>
        {
            if (_output.TextLength > 0)
            {
                ClipboardHelper.SetText(_output.Text);
            }
        });
        outputMenu.Items.Add("Select all", null, (_, _) => _output.SelectAll());
        outputMenu.Items.Add(new ToolStripSeparator());
        outputMenu.Items.Add("Copy mentioned path", null, (_, _) => CopyMentionedPath());
        outputMenu.Items.Add("Open path in Files tab", null, (_, _) => OpenMentionedPath());
        outputMenu.Items.Add("JSON → table", null, (_, _) => ShowJsonAsTable());
        _output.ContextMenuStrip = outputMenu;

        // Ctrl+click on a path opens it in the Files tab (like a link).
        _output.MouseUp += (_, eventArgs) =>
        {
            if (!ModifierKeys.HasFlag(Keys.Control) || eventArgs.Button != MouseButtons.Left)
            {
                return;
            }

            var index = _output.GetCharIndexFromPosition(eventArgs.Location);
            if (index < 0 || index >= _output.TextLength)
            {
                return;
            }

            _output.SelectionStart = index;
            _output.SelectionLength = 0;
            OpenMentionedPath();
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

        _sendRaw.Text = "Raw";
        _sendRaw.Dock = DockStyle.Right;
        _sendRaw.Width = 60;
        _sendRaw.Enabled = false;
        _sendRaw.Click += async (_, _) => await SendAsync(true);

        inputPanel.Controls.Add(_input);
        inputPanel.Controls.Add(_send);
        inputPanel.Controls.Add(_sendRaw);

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

    private readonly Dictionary<string, string> _shellEnvironment = new();

    private async void StartShell(object? sender, EventArgs e)
    {
        try
        {
            var shellType = _shellType.SelectedIndex == 1 ? "powershell" : "cmd";
            var response = await RequestAsync(Commands.ShellStart, new
            {
                shellType,
                environment = _shellEnvironment.Count == 0 ? null : _shellEnvironment
            });
            var started = response.As<ShellStartDto>() ?? throw new InvalidDataException("Invalid shell response");
            _shellId = started.ShellId;
            _start.Enabled = false;
            _stop.Enabled = true;
            _input.Enabled = true;
            _send.Enabled = true;
            _sendRaw.Enabled = true;
            _status.Text = $"{started.ShellType} #{started.ShellId} running";
            _historyIndex = -1;
            AppendText($"{started.ShellType} shell #{started.ShellId} started.\r\n", false);
            _input.Focus();

            // Per-agent aliases: doskey macros for cmd, functions for PowerShell.
            foreach (var (name, command) in _aliases)
            {
                await RunLineAsync(_shellType.SelectedIndex == 1
                    ? $"function {name} {{ {command} $args }}"
                    : $"doskey {name}={command.Replace("$", "$$")} $*");
            }

            // Profile: startup commands (cd, set, prompt…).
            foreach (var line in _shellStartup)
            {
                await RunLineAsync(line);
            }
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
        _watchTimer.Stop();
        _watch.Checked = false;
        _start.Enabled = true;
        _stop.Enabled = false;
        _input.Enabled = false;
        _send.Enabled = false;
        _sendRaw.Enabled = false;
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

    private async void SendCommand() => await SendAsync(false);

    private async Task SendAsync(bool raw)
    {
        if (_shellId is not { } id)
        {
            return;
        }

        var line = _input.Text;
        if (!raw)
        {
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
            return;
        }

        // Raw: send the text without a newline (interactive prompts, passwords…).
        if (line.Length == 0)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ShellWrite, new { shellId = id, line, raw = true });
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RunLineAsync(string line)
    {
        if (_shellId is not { } id)
        {
            _status.Text = "Start a shell first";
            return;
        }

        // Static guard: destructive one-liners need an explicit confirmation.
        var dangers = DangerousPatterns(line);
        if (_dryRun.Checked)
        {
            AppendText($"> {line}\r\n", false);
            AppendText(
                $"[dry run] not sent{(dangers.Length > 0 ? " - " + string.Join("; ", dangers) : "")}\r\n",
                true);
            return;
        }

        if (dangers.Length > 0
            && MessageBox.Show(
                FindForm(),
                $"This command looks destructive:\n\n{line}\n\n{string.Join(Environment.NewLine, dangers.Select(danger => "• " + danger))}\n\nRun it anyway?",
                "Risky command",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            _status.Text = "Cancelled (risky command).";
            return;
        }

        _lastCommand = line;
        _commandStarted = Environment.TickCount64;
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

    // ---------------------------------------------------------------- output helpers

    private static readonly System.Text.RegularExpressions.Regex PathPattern = new(
        @"(?:[A-Za-z]:\\|\\\\)[^\s""'<>|?*]+",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Path found in the selection, or on the line under the caret.</summary>
    private string? MentionedPath()
    {
        var text = _output.SelectionLength > 0
            ? _output.SelectedText
            : _output.Lines.ElementAtOrDefault(_output.GetLineFromCharIndex(_output.SelectionStart)) ?? "";
        var match = PathPattern.Match(text);
        return match.Success ? match.Value.TrimEnd('.', ',', ';', ')', ']', '}') : null;
    }

    private void CopyMentionedPath()
    {
        var path = MentionedPath();
        if (path is null)
        {
            _status.Text = "No path found on this line.";
            return;
        }

        try
        {
            ClipboardHelper.SetText(path);
            _status.Text = $"Path copied: {path}";
        }
        catch
        {
            // Clipboard busy.
        }
    }

    private void OpenMentionedPath()
    {
        var path = MentionedPath();
        if (path is null)
        {
            _status.Text = "No path found on this line.";
            return;
        }

        // A file path opens its folder; a folder opens itself.
        var directory = Path.GetExtension(path).Length > 0
            ? Path.GetDirectoryName(path) ?? path
            : path;
        if (FindClientTab() is not { } clientTab)
        {
            _status.Text = "Files tab not reachable from here.";
            return;
        }

        clientTab.ShowRemotePath(directory);
        _status.Text = $"Opened {directory} in the Files tab";
    }

    private ClientTab? FindClientTab()
    {
        for (Control? control = Parent; control is not null; control = control.Parent)
        {
            if (control is ClientTab clientTab)
            {
                return clientTab;
            }
        }

        return null;
    }

    /// <summary>Parses the selection (or the whole output) as JSON and shows it in a grid.</summary>
    private void ShowJsonAsTable()
    {
        var text = (_output.SelectionLength > 0 ? _output.SelectedText : _output.Text).Trim();
        if (text.Length == 0)
        {
            _status.Text = "Nothing to parse.";
            return;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var elements = document.RootElement.EnumerateArray().ToList();
                var headers = new List<string>();
                foreach (var element in elements.Where(element => element.ValueKind == System.Text.Json.JsonValueKind.Object))
                {
                    foreach (var property in element.EnumerateObject())
                    {
                        if (!headers.Contains(property.Name))
                        {
                            headers.Add(property.Name);
                        }
                    }
                }

                string[][] rows;
                if (headers.Count == 0)
                {
                    headers.Add("Value");
                    rows = elements.Select(element => new[] { element.ToString() }).ToArray();
                }
                else
                {
                    rows = elements.Select(element => headers.Select(header =>
                        element.ValueKind == System.Text.Json.JsonValueKind.Object && element.TryGetProperty(header, out var value)
                            ? value.ToString()
                            : "").ToArray()).ToArray();
                }

                using var dialog = new TextListForm("JSON → table", headers.ToArray(), rows);
                dialog.ShowDialog(FindForm());
            }
            else if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                var rows = document.RootElement.EnumerateObject()
                    .Select(property => new[] { property.Name, property.Value.ToString() })
                    .ToArray();
                using var dialog = new TextListForm("JSON → table", new[] { "Key", "Value" }, rows);
                dialog.ShowDialog(FindForm());
            }
            else
            {
                _status.Text = "The output is not a JSON object or array.";
            }
        }
        catch (Exception exception)
        {
            _status.Text = "Invalid JSON: " + exception.Message;
        }
    }

    private static readonly (string Pattern, string Explanation)[] RiskyCommandPatterns =
    {
        (@"\bformat\s+[a-z]:", "format: erases a whole disk"),
        (@"\bdiskpart\b", "diskpart: can erase or repartition disks"),
        (@"del\s+/[fsq]", "del /f /s /q: permanently deletes files"),
        (@"rd\s+/s|rmdir\s+/s", "rd /s: deletes a whole folder tree"),
        (@"remove-item\b[^\n]*-recurse", "Remove-Item -Recurse: deletes a whole tree"),
        (@"stop-computer|restart-computer|\bshutdown\b", "shutdown: powers the machine off"),
        (@"initialize-disk|clear-disk", "disk commands: destroy the disk contents"),
        (@"cipher\s+/w", "cipher /w: wipes the free space"),
        (@"bcdedit", "bcdedit: changes the boot configuration"),
        (@"vssadmin\s+delete", "vssadmin delete: removes shadow copies / backups")
    };

    /// <summary>Plain-language explanations of the destructive patterns found in a command.</summary>
    private static string[] DangerousPatterns(string line) =>
        RiskyCommandPatterns
            .Where(entry => System.Text.RegularExpressions.Regex.IsMatch(
                line,
                entry.Pattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(entry => entry.Explanation)
            .ToArray();

    /// <summary>Heuristic detector of destructive commands typed in a shell.</summary>
    private static bool IsRiskyCommand(string line) => DangerousPatterns(line).Length > 0;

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

    // ---------------------------------------------------------------- aliases

    private static readonly System.Text.RegularExpressions.Regex AliasNamePattern =
        new("^[A-Za-z_][A-Za-z0-9_-]*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private string AliasPath => Path.Combine(
        AppContext.BaseDirectory,
        "aliases",
        (_connection.Hello?.Name ?? "unknown").Replace('\\', '_').Replace('/', '_') + ".txt");

    private Dictionary<string, string> LoadAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(AliasPath))
            {
                return aliases;
            }

            foreach (var line in File.ReadAllLines(AliasPath))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('@'))
                {
                    if (trimmed.Length > 1)
                    {
                        _shellStartup.Add(trimmed[1..].Trim());
                    }

                    continue;
                }

                var parts = trimmed.Split('=', 2);
                if (parts.Length == 2 && AliasNamePattern.IsMatch(parts[0].Trim()))
                {
                    aliases[parts[0].Trim()] = parts[1].Trim();
                }
            }
        }
        catch
        {
            // Unreadable alias file: start empty.
        }

        return aliases;
    }

    private void SaveAliases()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AliasPath)!);
            File.WriteAllLines(
                AliasPath,
                _shellStartup.Select(line => "@" + line)
                    .Concat(_aliases.Select(pair => $"{pair.Key}={pair.Value}")));
        }
        catch
        {
            // Best effort.
        }
    }

    private void EditAliases()
    {
        using var dialog = new Form
        {
            Text = "Aliases",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(420, 320),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };
        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 40,
            Padding = new Padding(6),
            Text = "One alias per line: name=command" + Environment.NewLine + "A @command line runs at shell start (cd, set, profile…)"
        };
        var editor = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Both,
            Font = new Font("Consolas", 9.5f),
            Text = string.Join(
                Environment.NewLine,
                _shellStartup.Select(line => "@" + line).Concat(_aliases.Select(pair => $"{pair.Key}={pair.Value}")))
        };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 30 };
        dialog.Controls.Add(editor);
        dialog.Controls.Add(hint);
        dialog.Controls.Add(ok);
        dialog.AcceptButton = ok;
        Theme.Apply(dialog);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _aliases.Clear();
        _shellStartup.Clear();
        foreach (var line in editor.Lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('@'))
            {
                if (trimmed.Length > 1)
                {
                    _shellStartup.Add(trimmed[1..].Trim());
                }

                continue;
            }

            var parts = trimmed.Split('=', 2);
            if (parts.Length == 2 && AliasNamePattern.IsMatch(parts[0].Trim()) && parts[1].Trim().Length > 0)
            {
                _aliases[parts[0].Trim()] = parts[1].Trim();
            }
        }

        SaveAliases();
        _status.Text = $"{_aliases.Count} alias(es) and {_shellStartup.Count} startup command(s) saved - applied the next time a shell starts.";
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

                BeginInvoke(() =>
                {
                    if (_commandStarted > 0)
                    {
                        _status.Text = $"First output after {Environment.TickCount64 - _commandStarted} ms";
                        _commandStarted = 0;
                    }

                    AppendText(output.Text, output.IsError);
                });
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

    /// <summary>Grep-like output filter: plain text, or a regular expression when the pattern starts with "re:".</summary>
    private static bool MatchesOutputFilter(string line, string filter)
    {
        if (filter.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return System.Text.RegularExpressions.Regex.IsMatch(
                    line,
                    filter[3..].Trim(),
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            catch
            {
                // Invalid regex: fall back on the literal filter.
            }
        }

        return line.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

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

        var filter = _outputFilter.Text.Trim();
        if (filter.Length > 0)
        {
            var kept = text.Split('\n')
                .Where(line => MatchesOutputFilter(line, filter))
                .ToArray();
            if (kept.Length == 0)
            {
                return;
            }

            text = string.Join("\n", kept);
        }

        var defaultColor = isError ? Color.IndianRed : _output.ForeColor;
        var color = defaultColor;
        var offset = 0;
        var ansi = AnsiPattern.Matches(text);
        if (ansi.Count == 0 && !isError)
        {
            // Plain text: color lines by log level (ERROR / WARN / INFO / DEBUG).
            var lines = text.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var hasNewline = index < lines.Length - 1;
                var content = hasNewline && line.EndsWith('\r') ? line[..^1] : line;
                AppendSegment(content, LevelColor(content, defaultColor));
                if (hasNewline)
                {
                    AppendSegment("\n", defaultColor);
                }
            }
        }
        else
        {
            foreach (System.Text.RegularExpressions.Match match in ansi)
            {
                AppendSegment(text[offset..match.Index], color);
                color = ApplyAnsiCodes(color, defaultColor, match.Groups[1].Value);
                offset = match.Index + match.Length;
            }

            AppendSegment(text[offset..], color);
        }

        // Tail mode: keep only the recent part of very long outputs.
        if (_tail.Checked && _output.TextLength > 400_000)
        {
            var lastLine = _output.GetLineFromCharIndex(_output.TextLength);
            var cut = _output.GetFirstCharIndexFromLine(Math.Max(0, lastLine - 4000));
            if (cut > 0)
            {
                _output.Select(0, cut);
                _output.SelectedText = "";
            }
        }

        _output.SelectionColor = _output.ForeColor;
        if (_autoScroll.Checked)
        {
            _output.ScrollToCaret();
        }
    }

    /// <summary>Level-based color for plain log lines.</summary>
    private static Color LevelColor(string line, Color defaultColor)
    {
        if (line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
            || line.Contains("FATAL", StringComparison.OrdinalIgnoreCase)
            || line.Contains("FAILED", StringComparison.OrdinalIgnoreCase))
        {
            return Color.IndianRed;
        }

        if (line.Contains("WARN", StringComparison.OrdinalIgnoreCase))
        {
            return Color.Orange;
        }

        if (line.Contains("INFO", StringComparison.OrdinalIgnoreCase))
        {
            return Color.LightSkyBlue;
        }

        if (line.Contains("DEBUG", StringComparison.OrdinalIgnoreCase)
            || line.Contains("TRACE", StringComparison.OrdinalIgnoreCase))
        {
            return Color.Gray;
        }

        return defaultColor;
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
