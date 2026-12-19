namespace RemoteAdmin.Server;

/// <summary>
/// Guided training scenario: a short ordered tour of the main workflows. "Show me" switches
/// to the matching tab of the client dashboard, or opens the builder.
/// </summary>
internal sealed class GuidedTourForm : Form
{
    private sealed record Step(string Title, string Text, string? Section, Action? Extra)
    {
        public override string ToString() => Title;
    }

    private readonly ClientTab? _clientTab;
    private readonly List<Step> _steps;
    private readonly ListBox _list = new();
    private readonly RichTextBox _details = new();
    private readonly Button _showMe = new();
    private readonly Button _next = new();
    private readonly Button _back = new();
    private readonly Label _progress = new();
    private bool _updating;
    private int _index;

    public GuidedTourForm(ClientTab? clientTab, Action openBuilder)
    {
        _clientTab = clientTab;
        _steps = new List<Step>
        {
            new("1. Connect an agent",
                "Start the server (Start) and deploy an agent built with the Client builder. When it connects it appears in the Clients list.\n\n"
                + "The row shows its address, OS, version and latency.", null, null),
            new("2. Open a dashboard",
                "Double-click a client (or right-click → Open dashboard). Every administration area is a tab inside this window.\n\n"
                + "Right-click → Open in a new tab opens a second dashboard on the same agent (multi-operator).", null, null),
            new("3. Stream the desktop",
                "Desktop tab → Start streams the screen. Take control asks the remote user first.\n\n"
                + "Try Snapshot + A/B compare, annotations, Ctrl+wheel zoom and F11.", "Desktop", null),
            new("4. Transfer files",
                "Files tab: the left pane is your machine, the right pane the target.\n\n"
                + "Drag & drop works both ways; transfers queue (right-click for pause, resume, priority).", "Files", null),
            new("5. Open a shell",
                "Shell tab → Start, then type commands. Tabs, split view, history, aliases and the re: output filter are available.", "Shell", null),
            new("6. Chat with the user",
                "Desktop tab → Chat… opens a chat on the remote machine and shows the answers here.", "Desktop", null),
            new("7. Record the session",
                "Desktop tab → ● Record writes an MJPEG AVI; annotations and the remote cursor are burned in.\n\n"
                + "Finished recordings go to S3 when it is configured.", "Desktop", null),
            new("8. Build your own agent",
                "The builder configures hosts, stealth options, autostart and signing - the Wizard… proposes guided profiles.", null, openBuilder)
        };

        Text = "Guided tour";
        Size = new Size(780, 520);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _list.Dock = DockStyle.Left;
        _list.Width = 240;
        _list.IntegralHeight = false;
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (!_updating && _list.SelectedIndex >= 0)
            {
                SelectStep(_list.SelectedIndex);
            }
        };

        _details.Dock = DockStyle.Fill;
        _details.ReadOnly = true;
        _details.BorderStyle = BorderStyle.None;
        _details.Font = new Font("Segoe UI", 9.5f);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _back.Text = "◀ Back";
        _back.Width = 80;
        _back.Click += (_, _) => SelectStep(_index - 1);
        _next.Text = "Next ▶";
        _next.Width = 90;
        _next.Click += (_, _) =>
        {
            if (_index >= _steps.Count - 1)
            {
                Close();
                return;
            }

            SelectStep(_index + 1);
        };
        _showMe.Text = "Show me";
        _showMe.Width = 90;
        _showMe.Click += (_, _) => ShowMe();
        _progress.AutoSize = true;
        _progress.Padding = new Padding(10, 10, 0, 0);
        bottom.Controls.AddRange(new Control[] { _back, _next, _showMe, _progress });

        Controls.Add(_details);
        Controls.Add(_list);
        Controls.Add(bottom);

        _updating = true;
        foreach (var step in _steps)
        {
            _list.Items.Add(step);
        }

        _updating = false;
        SelectStep(0);
        Theme.Apply(this);
        Localization.Translate(this);
    }

    private void SelectStep(int index)
    {
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        _updating = true;
        try
        {
            _list.SelectedIndex = _index;
        }
        finally
        {
            _updating = false;
        }

        var step = _steps[_index];
        _details.Text = step.Title + Environment.NewLine
                        + new string('─', step.Title.Length) + Environment.NewLine + Environment.NewLine
                        + step.Text;
        _back.Enabled = _index > 0;
        _next.Text = _index == _steps.Count - 1 ? "Finish" : "Next ▶";
        _progress.Text = $"{_index + 1} / {_steps.Count}";
        _showMe.Enabled = step.Section is not null || step.Extra is not null;
    }

    private void ShowMe()
    {
        var step = _steps[_index];
        if (step.Section is { } section)
        {
            if (_clientTab is null)
            {
                _details.AppendText(Environment.NewLine + Environment.NewLine + "(Open a client dashboard first to see this tab.)");
            }
            else
            {
                _clientTab.ShowSection(section);
            }
        }

        step.Extra?.Invoke();
    }
}
