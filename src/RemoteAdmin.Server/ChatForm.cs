using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Modeless chat window between the operator and the user of the target machine.
/// Lines from the agent arrive on the receive thread and are marshalled to the UI.
/// </summary>
internal sealed class ChatForm : Form
{
    private readonly RichTextBox _transcript = new();
    private readonly TextBox _input = new();
    private readonly Button _send = new();
    private readonly Label _status = new();
    private readonly Func<string, Task> _sendLine;
    private readonly Action _onClose;
    private bool _closed;

    public ChatForm(string target, Func<string, Task> sendLine, Action onClose)
    {
        _sendLine = sendLine;
        _onClose = onClose;

        Text = $"Chat - {target}";
        Width = 480;
        Height = 420;
        MinimumSize = new Size(320, 220);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;

        _transcript.Dock = DockStyle.Fill;
        _transcript.ReadOnly = true;
        _transcript.BorderStyle = BorderStyle.FixedSingle;
        _transcript.DetectUrls = false;
        _transcript.Font = new Font("Segoe UI", 9f);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(4) };
        _send.Text = "Send";
        _send.Dock = DockStyle.Right;
        _send.Width = 70;
        _send.Click += (_, _) => SendCurrent();
        _input.Dock = DockStyle.Fill;
        _input.PlaceholderText = "Message to the target user…";
        _input.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                SendCurrent();
            }
        };
        _status.Dock = DockStyle.Bottom;
        _status.Height = 22;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Padding = new Padding(4, 0, 0, 0);
        _status.Text = "The chat opens on the target when you send the first message.";
        bottom.Controls.Add(_input);
        bottom.Controls.Add(_send);

        Controls.Add(_transcript);
        Controls.Add(bottom);
        Controls.Add(_status);
        AcceptButton = _send;

        FormClosing += (_, _) =>
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _onClose();
        };

        Theme.Apply(this);
        Localization.Translate(this);
    }

    /// <summary>Adds a line from the target (or a buffered operator line) to the transcript.</summary>
    public void Append(ChatLineDto line)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (IsDisposed || _transcript.IsDisposed)
            {
                return;
            }

            var fromOperator = line.From.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase);
            _transcript.SelectionStart = _transcript.TextLength;
            _transcript.SelectionLength = 0;
            _transcript.SelectionColor = fromOperator ? Color.RoyalBlue : Color.ForestGreen;
            _transcript.AppendText($"[{line.Time}] {line.From}: {line.Text}{Environment.NewLine}");
            _transcript.SelectionColor = _transcript.ForeColor;
            _transcript.ScrollToCaret();
        });
    }

    /// <summary>The target user closed the window on their side.</summary>
    public void TargetClosed()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (IsDisposed)
            {
                return;
            }

            _status.Text = "The target user closed the chat - sending a message opens it again.";
            _status.ForeColor = Color.Firebrick;
            _transcript.AppendText($"--- the target user closed the chat ---{Environment.NewLine}");
        });
    }

    private async void SendCurrent()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || !_input.Enabled)
        {
            return;
        }

        _input.Text = "";
        Append(new ChatLineDto(Environment.UserName, text, DateTime.Now.ToString("HH:mm:ss")));
        try
        {
            await _sendLine(text);
            _status.Text = "Sent.";
            _status.ForeColor = SystemColors.ControlText;
        }
        catch (Exception exception)
        {
            _status.Text = "Not sent: " + exception.Message;
            _status.ForeColor = Color.Firebrick;
        }
    }
}
