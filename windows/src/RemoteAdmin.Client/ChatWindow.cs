using System.Drawing;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Chat window shown on the target machine so the operator and the person in front of
/// it can exchange messages during an administration session.
/// </summary>
internal sealed class ChatWindow : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _shown = new();
    private readonly Action<string> _send;
    private readonly Action _closed;
    private Form? _form;
    private TextBox? _output;
    private volatile bool _closingFromRemote;

    public ChatWindow(string title, Action<string> send, Action closed)
    {
        _send = send;
        _closed = closed;
        _thread = new Thread(() =>
        {
            try
            {
                _form = new Form
                {
                    Text = title,
                    Width = 470,
                    Height = 330,
                    StartPosition = FormStartPosition.CenterScreen,
                    TopMost = true,
                    MinimizeBox = true
                };
                _output = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    Dock = DockStyle.Fill,
                    ScrollBars = ScrollBars.Vertical,
                    BackColor = Color.Black,
                    ForeColor = Color.Gainsboro,
                    Font = new Font("Segoe UI", 9f)
                };
                var input = new TextBox { Dock = DockStyle.Bottom, Height = 26 };
                var send = new Button { Text = "Send", Dock = DockStyle.Bottom, Height = 28 };
                void Submit()
                {
                    var text = input.Text.Trim();
                    if (text.Length == 0)
                    {
                        return;
                    }

                    input.Clear();
                    Append(new ChatLineDto("You", text, DateTime.Now.ToString("HH:mm:ss")));
                    _send(text);
                }

                send.Click += (_, _) => Submit();
                input.KeyDown += (_, eventArgs) =>
                {
                    if (eventArgs.KeyCode == Keys.Enter)
                    {
                        eventArgs.SuppressKeyPress = true;
                        Submit();
                    }
                };
                _form.FormClosed += (_, _) =>
                {
                    if (!_closingFromRemote)
                    {
                        _closed();
                    }
                };
                _form.Controls.Add(_output);
                _form.Controls.Add(input);
                _form.Controls.Add(send);
                _shown.Set();
                Application.Run(_form);
            }
            catch
            {
                // The chat must never take the agent down.
                _shown.Set();
            }
        })
        {
            IsBackground = true
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _shown.Wait(2000);
    }

    public void Append(ChatLineDto line)
    {
        var text = $"[{line.Time}] {line.From}: {line.Text}{Environment.NewLine}";
        try
        {
            _output?.BeginInvoke(new Action(() =>
            {
                if (_output is { IsDisposed: false })
                {
                    _output.AppendText(text);
                }
            }));
        }
        catch
        {
            // The window was closed.
        }
    }

    /// <summary>Brings the window to the front when a new operator line arrives.</summary>
    public void FocusWindow()
    {
        try
        {
            _form?.BeginInvoke(new Action(() =>
            {
                if (_form is not { IsDisposed: false })
                {
                    return;
                }

                if (_form.WindowState == FormWindowState.Minimized)
                {
                    _form.WindowState = FormWindowState.Normal;
                }

                _form.Activate();
            }));
        }
        catch
        {
            // The window was closed.
        }
    }

    public void CloseFromRemote()
    {
        _closingFromRemote = true;
        try
        {
            _form?.BeginInvoke(new Action(() => _form?.Close()));
        }
        catch
        {
            // Already closed.
        }
    }

    public void Dispose() => CloseFromRemote();
}
