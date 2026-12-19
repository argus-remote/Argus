using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Runs the same command on several agents at once and shows every output side by side.
/// Each agent gets its own shell; the shell exits when the command is over.
/// </summary>
internal sealed class MultiAgentShellForm : Form
{
    private sealed record AgentItem(AgentConnection Connection)
    {
        public override string ToString() => $"{Connection.Hello?.Name} ({Connection.RemoteAddress})";
    }

    private sealed class Target
    {
        public required AgentConnection Connection { get; init; }
        public required string Name { get; init; }
        public required RichTextBox Output { get; init; }
        public int? ShellId { get; set; }
        public bool Finished { get; set; }
    }

    private readonly CheckedListBox _agents = new();
    private readonly TextBox _command = new();
    private readonly ComboBox _shellType = new();
    private readonly Button _run = new();
    private readonly Button _stop = new();
    private readonly Label _status = new();
    private readonly Panel _outputHost = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly FlowLayoutPanel _outputs = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        WrapContents = false,
        FlowDirection = FlowDirection.LeftToRight
    };
    private readonly List<Target> _targets = new();
    private readonly List<(AgentConnection Connection, Action<Message> Handler)> _subscriptions = new();

    public MultiAgentShellForm(IEnumerable<AgentConnection> agents)
    {
        Text = "Multi-agent shell";
        Size = new Size(1100, 640);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;

        foreach (var agent in agents.Where(agent => !agent.IsClosed))
        {
            _agents.Items.Add(new AgentItem(agent));
        }

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36 };
        _shellType.DropDownStyle = ComboBoxStyle.DropDownList;
        _shellType.Items.AddRange(new object[] { "Command prompt", "PowerShell" });
        _shellType.SelectedIndex = 0;
        _shellType.Width = 130;
        _command.Width = 620;
        _command.PlaceholderText = "Command to run on every checked agent…";
        _command.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                _ = RunAsync();
            }
        };
        _run.Text = "Run";
        _run.Width = 70;
        _run.Click += (_, _) => _ = RunAsync();
        _stop.Text = "Stop";
        _stop.Width = 70;
        _stop.Enabled = false;
        _stop.Click += (_, _) => StopAll();
        top.Controls.AddRange(new Control[] { _shellType, _command, _run, _stop });

        _agents.Dock = DockStyle.Left;
        _agents.Width = 240;
        _agents.CheckOnClick = true;

        _outputHost.Controls.Add(_outputs);

        _status.Dock = DockStyle.Bottom;
        _status.Height = 22;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Text = "Check the agents, type a command and press Run.";

        Controls.Add(_outputHost);
        Controls.Add(_agents);
        Controls.Add(_status);
        Controls.Add(top);

        FormClosing += (_, _) => StopAll();
        Theme.Apply(this);
    }

    private async Task RunAsync()
    {
        var command = _command.Text.Trim();
        if (command.Length == 0)
        {
            _status.Text = "Type a command first.";
            return;
        }

        var selected = _agents.CheckedItems.Cast<AgentItem>().Select(item => item.Connection).ToArray();
        if (selected.Length == 0)
        {
            _status.Text = "Check at least one agent.";
            return;
        }

        StopAll();
        _outputs.Controls.Clear();
        _targets.Clear();
        _run.Enabled = false;
        _stop.Enabled = true;
        var shellType = _shellType.SelectedIndex == 1 ? "powershell" : "cmd";

        foreach (var connection in selected)
        {
            var name = connection.Hello?.Name ?? "agent";
            var output = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                Font = new Font("Consolas", 9f),
                WordWrap = false,
                BackColor = Color.Black,
                ForeColor = Color.Gainsboro
            };
            var header = new Label
            {
                Dock = DockStyle.Top,
                Height = 22,
                Padding = new Padding(4, 3, 0, 0),
                Text = $"{name} ({connection.RemoteAddress})"
            };
            var panel = new Panel { Width = 340, Height = Math.Max(160, _outputHost.Height - 30), Margin = new Padding(4) };
            panel.Controls.Add(output);
            panel.Controls.Add(header);
            _outputs.Controls.Add(panel);

            var target = new Target { Connection = connection, Name = name, Output = output };
            _targets.Add(target);
            Action<Message> handler = message => OnAgentEvent(target, message);
            _subscriptions.Add((connection, handler));
            connection.EventReceived += handler;

            try
            {
                var response = await connection.RequestAsync(Commands.ShellStart, new { shellType }, TimeSpan.FromSeconds(15));
                var started = response.As<ShellStartDto>() ?? throw new InvalidDataException("Invalid shell response");
                target.ShellId = started.ShellId;
                Append(target, $"--- {started.ShellType} shell #{started.ShellId} ---{Environment.NewLine}");
                await connection.RequestAsync(Commands.ShellWrite, new { shellId = started.ShellId, line = command }, TimeSpan.FromSeconds(10));
                // The shell processes lines in order: exit runs once the command is over.
                await connection.RequestAsync(Commands.ShellWrite, new { shellId = started.ShellId, line = "exit" }, TimeSpan.FromSeconds(10));
            }
            catch (Exception exception)
            {
                Append(target, "error: " + exception.Message + Environment.NewLine);
                target.Finished = true;
            }
        }

        _status.Text = $"Running on {_targets.Count} agent(s)…";
    }

    private void OnAgentEvent(Target target, Message message)
    {
        if (message.Command == Commands.ShellOutput)
        {
            var output = message.As<ShellOutputDto>();
            if (output is null || target.ShellId != output.ShellId)
            {
                return;
            }

            Append(target, output.Text, output.IsError);
        }
        else if (message.Command == Commands.ShellExit)
        {
            var exit = message.As<ShellExitDto>();
            if (exit is null || target.ShellId != exit.ShellId)
            {
                return;
            }

            target.Finished = true;
            Append(target, $"{Environment.NewLine}--- exit code {exit.ExitCode} ---{Environment.NewLine}");
            MaybeFinish();
        }
    }

    private static void Append(Target target, string text, bool isError = false)
    {
        if (target.Output.IsDisposed)
        {
            return;
        }

        try
        {
            target.Output.BeginInvoke(() =>
            {
                if (target.Output.IsDisposed || target.Output.TextLength > 300_000)
                {
                    return;
                }

                target.Output.SelectionStart = target.Output.TextLength;
                target.Output.SelectionLength = 0;
                target.Output.SelectionColor = isError ? Color.IndianRed : target.Output.ForeColor;
                target.Output.AppendText(text);
                target.Output.SelectionColor = target.Output.ForeColor;
                target.Output.ScrollToCaret();
            });
        }
        catch
        {
            // The output went away with its form.
        }
    }

    private void MaybeFinish()
    {
        if (_targets.Count > 0 && _targets.All(target => target.Finished))
        {
            _status.Text = "Every agent finished.";
            _run.Enabled = true;
            _stop.Enabled = false;
        }
    }

    /// <summary>Unsubscribes and stops the shells still running.</summary>
    private void StopAll()
    {
        foreach (var (connection, handler) in _subscriptions.ToArray())
        {
            connection.EventReceived -= handler;
        }

        _subscriptions.Clear();
        foreach (var target in _targets.ToArray())
        {
            if (target.ShellId is { } shellId && !target.Finished && !target.Connection.IsClosed)
            {
                _ = StopShellAsync(target.Connection, shellId);
            }
        }

        _run.Enabled = true;
        _stop.Enabled = false;
    }

    private static async Task StopShellAsync(AgentConnection connection, int shellId)
    {
        try
        {
            await connection.RequestAsync(Commands.ShellStop, new { shellId }, TimeSpan.FromSeconds(5));
        }
        catch
        {
            // The agent may be gone.
        }
    }
}
