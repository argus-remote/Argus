namespace RemoteAdmin.Server;

/// <summary>
/// Documentation assistant: type a question, it matches keywords against the built-in help
/// topics and shows the relevant sheets. Deterministic - no language model is involved.
/// </summary>
internal sealed class HelpAssistantForm : Form
{
    private sealed record Topic(string Title, string[] Keywords, string Text)
    {
        public override string ToString() => Title;
    }

    private static readonly Topic[] Topics =
    {
        new("Connect an agent",
            new[] { "agent", "connect", "client", "deploy", "install" },
            "Deploy the agent with the Client builder, then start it: the server accepts it on the listening port (4444 by default).\n\n"
            + "The agent appears in the client list; double-click it (or use Open dashboard) to administer it.\n"
            + "Authentication combines the pinned server certificate, the optional PSK, the client certificate (mTLS or internal CA) and the anti-replay nonce."),
        new("Build a client",
            new[] { "builder", "build", "client", "exe", "package", "wizard" },
            "Menu Build client… opens the builder: identification, connection (hosts, port, PSK, fingerprint), publication (install folder, autostart, hidden files), version/icon/signing.\n\n"
            + "The Wizard… button proposes three guided profiles (Standard, Discreet, Stealth) and an autostart method.\n"
            + "The output folder contains the agent, the install/uninstall scripts and a build report with SHA-256 hashes."),
        new("Remote desktop",
            new[] { "desktop", "screen", "view", "control", "monitor", "zoom", "pan" },
            "Desktop tab: Start streams the selected monitor (or all monitors), with JPEG or H.264.\n\n"
            + "Take control asks the remote user before forwarding input. View modes: Fit, 100 %, Stretch, Exact.\n"
            + "Ctrl+wheel zooms, middle-drag pans, F11 toggles fullscreen. The remote cursor is overlaid at high frequency; Snapshot + A/B compare shows before/after."),
        new("Transfer files",
            new[] { "files", "transfer", "download", "upload", "queue", "pause", "resume", "priority" },
            "Files tab: two panes (local left, remote right). Download, Upload, drag & drop in both directions.\n\n"
            + "Transfers go through a queue (2 at a time): right-click a transfer for Pause, Resume, Priority (high/normal/low) or Cancel. A paused transfer resumes from the bytes already received."),
        new("Browse inside a zip",
            new[] { "zip", "archive", "mount", "folder" },
            "Double-click a .zip in the remote pane to browse it like a read-only folder: entries can be read and downloaded.\n"
            + "Type an archive path (C:\\dir\\a.zip\\inner) in the path box to go straight there. Nested paths work with readText, download and WebDAV."),
        new("Stream a remote video",
            new[] { "video", "stream", "media", "play", "webdav" },
            "Right-click a media file → Stream locally (browser): the loopback WebDAV endpoint serves HTTP Range requests, so the browser plays it progressively without a full download.\n\n"
            + "For MJPEG AVI files, Preview video frames… steps through the recording frame by frame."),
        new("Chat with the target",
            new[] { "chat", "message", "talk", "user" },
            "Desktop tab → Chat…: a chat window opens on the target machine; the user there can answer and the replies land in the dashboard chat (buffered if you closed it)."),
        new("Run shells",
            new[] { "shell", "command", "powershell", "cmd", "console", "multi" },
            "Shell tab: several concurrent shells, tabs, split view, snippets, macros, per-agent history and aliases.\n\n"
            + "Output filter: plain text, or a regular expression with the re: prefix (re:error|warn).\n"
            + "The ☰ menu → Multi-agent shell… runs one command on several agents and shows the outputs side by side."),
        new("Cross-mount between agents",
            new[] { "cross", "mount", "peer", "between", "agents" },
            "Files tab → Tools → Cross-mount with another agent…: two panes (this agent / another connected agent) to browse both and copy files between them."),
        new("Schedule a transfer",
            new[] { "schedule", "night", "later", "plan" },
            "When you start a download (single or multiple files), the builder asks for an optional start time (HH:mm, empty = now). "
            + "The transfer row waits in the list until then; pause during the wait keeps it delayed."),
        new("Record the session",
            new[] { "record", "avi", "capture", "video", "screenshot" },
            "Desktop tab → ● Record writes an MJPEG AVI (with audio when enabled). Annotations and the remote cursor are burned into the frames.\n"
            + "Auto capture saves a PNG every 5 s. Save screenshot exports the current picture.\n"
            + "When S3 is configured, finished recordings are uploaded automatically."),
        new("Annotate the screen",
            new[] { "annotate", "annotation", "whiteboard", "draw", "history" },
            "Desktop tab → Annotate: draw lines, rectangles, arrows or a laser pointer over the stream.\n"
            + "Annotations are stored per machine (shared between tabs) and their history can be restored (History…)."),
        new("Read-only mode",
            new[] { "read", "only", "role", "permission", "block" },
            "☰ menu → Read-only mode: every state-changing command is blocked before reaching the agent "
            + "(no input, no upload, no kill, no chat…). Viewing and downloads stay available."),
        new("Notifications",
            new[] { "notification", "alert", "telegram", "webhook", "slack", "teams", "home", "assistant" },
            "Tray balloons are grouped and can be muted. Optional push channels in server.json:\n"
            + "telegramBotToken/telegramChatId → Telegram, webhookUrl → any webhook (Slack/Teams incoming webhook, Home Assistant…)."),
        new("High availability",
            new[] { "ha", "replica", "standby", "backup", "failover" },
            "Set replicaFolder (and replicaIntervalSeconds) in server.json: the dashboard state (config, client metadata, audit, sessions) is replicated to the standby folder.\n\n"
            + "To fail over: stop the primary, start the standby from that folder - the agents reconnect to it. Live connections are not replicated."),
        new("Store captures in S3",
            new[] { "s3", "object", "storage", "bucket", "minio" },
            "Set s3Endpoint, s3Bucket, s3AccessKey and s3SecretKey in server.json: recordings are uploaded when they stop, "
            + "and the local pane's Upload to S3… pushes any file (path-style buckets, AWS signature V4)."),
        new("Security & certificates",
            new[] { "security", "certificate", "psk", "tls", "totp", "password", "audit" },
            "The server certificate is pinned by the agent; the internal CA signs client certificates; the PSK is optional.\n"
            + "The dashboard can require a password and TOTP 2FA; the audit log is append-only with a hash chain (verify it from the ☰ menu)."),
        new("Troubleshoot a disconnection",
            new[] { "disconnect", "error", "timeout", "reconnect", "troubleshoot" },
            "The agent reconnects with backoff and jitter and fails over between the configured hosts.\n"
            + "Check the Log tab of the dashboard, the ☰ menu → Incidents report… (audit.log) and the agent console or agent.log on the target."),
        new("Keyboard shortcuts",
            new[] { "shortcut", "keyboard", "hotkey", "keys" },
            "☰ menu → Keyboard shortcuts shows the list, Edit shortcuts… changes them (persisted). "
            + "The desktop view also handles F11 (fullscreen), Ctrl+wheel (zoom) and the push-to-talk key.")
    };

    private readonly TextBox _query = new();
    private readonly ListBox _results = new();
    private readonly RichTextBox _details = new();

    public HelpAssistantForm()
    {
        Text = "Help assistant";
        Size = new Size(780, 540);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _query.Dock = DockStyle.Top;
        _query.PlaceholderText = "Ask about connecting, transfers, chat, S3, HA…";
        _query.TextChanged += (_, _) => ApplyFilter();
        _query.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Down && _results.Items.Count > 0)
            {
                _results.SelectedIndex = 0;
                _details.Focus();
            }
        };

        _results.Dock = DockStyle.Left;
        _results.Width = 250;
        _results.IntegralHeight = false;
        _results.SelectedIndexChanged += (_, _) => ShowSelected();

        _details.Dock = DockStyle.Fill;
        _details.ReadOnly = true;
        _details.BorderStyle = BorderStyle.None;
        _details.Font = new Font("Segoe UI", 9.5f);

        Controls.Add(_details);
        Controls.Add(_results);
        Controls.Add(_query);
        ApplyFilter();
        Theme.Apply(this);
        Localization.Translate(this);
    }

    private void ApplyFilter()
    {
        var words = _query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<Topic> matches = Topics;
        if (words.Length > 0)
        {
            matches = Topics.Where(topic => words.Any(word =>
                topic.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
                || topic.Text.Contains(word, StringComparison.OrdinalIgnoreCase)
                || topic.Keywords.Any(keyword => keyword.Contains(word, StringComparison.OrdinalIgnoreCase))));
        }

        _results.BeginUpdate();
        try
        {
            _results.Items.Clear();
            foreach (var topic in matches)
            {
                _results.Items.Add(topic);
            }
        }
        finally
        {
            _results.EndUpdate();
        }

        if (_results.Items.Count > 0)
        {
            _results.SelectedIndex = 0;
        }
        else
        {
            _details.Text = "No matching topic. Try another word (agent, files, chat, S3, HA…).";
        }
    }

    private void ShowSelected()
    {
        if (_results.SelectedItem is Topic topic)
        {
            _details.Text = topic.Title + Environment.NewLine + new string('─', topic.Title.Length) + Environment.NewLine + topic.Text;
        }
    }
}
