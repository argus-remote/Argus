using System.Drawing;

namespace RemoteAdmin.Client;

/// <summary>
/// Small always-on-top strip shown on the target while an administration session is active,
/// so whoever uses the machine can see it is being viewed or controlled.
/// </summary>
internal sealed class ConsentBanner : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _shown = new();
    private Form? _form;
    private Label? _label;

    public ConsentBanner(string text)
    {
        _thread = new Thread(() =>
        {
            try
            {
                _form = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    ShowInTaskbar = false,
                    TopMost = true,
                    StartPosition = FormStartPosition.Manual,
                    BackColor = Color.FromArgb(220, 20, 20, 30),
                    ForeColor = Color.White,
                    Width = 420,
                    Height = 32
                };

                _label = new Label
                {
                    Text = "● " + text,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 9f)
                };
                _form.Controls.Add(_label);

                var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
                _form.Location = new Point(area.Right - _form.Width - 16, area.Bottom - _form.Height - 16);
                _shown.Set();
                Application.Run(_form);
            }
            catch
            {
                // The banner must never take the agent down.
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

    /// <summary>Updates the message shown to the user (for example when control is taken).</summary>
    public void Update(string text)
    {
        try
        {
            _label?.BeginInvoke(new Action(() =>
            {
                if (_label is not null)
                {
                    _label.Text = "● " + text;
                }
            }));
        }
        catch
        {
            // The banner is already gone.
        }
    }

    public void Dispose()
    {
        _shown.Set();
        try
        {
            _form?.BeginInvoke(new Action(() =>
            {
                _form?.Close();
            }));
        }
        catch
        {
            // Already closed.
        }
    }
}
