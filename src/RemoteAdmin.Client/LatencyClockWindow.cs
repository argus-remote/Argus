using System.Drawing;

namespace RemoteAdmin.Client;

/// <summary>
/// Animated clock shown on the target during a visual latency test: the operator compares
/// it with the same clock in the dashboard to see the delay. Own STA thread, like the
/// consent banner; it closes itself after a minute.
/// </summary>
internal sealed class LatencyClockWindow : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _shown = new();
    private Form? _form;
    private Label? _label;
    private System.Windows.Forms.Timer? _timer;
    private int _ticks;

    public LatencyClockWindow()
    {
        _thread = new Thread(Run) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _shown.Wait(2000);
    }

    private void Run()
    {
        try
        {
            _form = new Form
            {
                Text = "Argus latency clock",
                Width = 420,
                Height = 170,
                StartPosition = FormStartPosition.CenterScreen,
                TopMost = true,
                ShowInTaskbar = true,
                BackColor = Color.FromArgb(20, 20, 28),
                ForeColor = Color.White
            };

            _label = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Consolas", 32f, FontStyle.Bold),
                ForeColor = Color.FromArgb(140, 230, 140),
                Text = "00:00:00.000"
            };
            var hint = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 26,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 8f),
                ForeColor = Color.Gray,
                Text = "Compare with the clock on the dashboard - closes in 60 s"
            };

            _form.Controls.Add(_label);
            _form.Controls.Add(hint);
            _form.FormClosing += (_, _) =>
            {
                _timer?.Stop();
            };

            _timer = new System.Windows.Forms.Timer { Interval = 20 };
            _timer.Tick += (_, _) =>
            {
                _ticks++;
                if (_label is not null)
                {
                    _label.Text = DateTime.Now.ToString("HH:mm:ss.fff");
                }

                if (_ticks > 3000)
                {
                    _form?.Close();
                }
            };
            _timer.Start();
            _shown.Set();
            Application.Run(_form);
        }
        catch
        {
            // The clock must never take the agent down.
            _shown.Set();
        }
    }

    public void Dispose()
    {
        _shown.Set();
        try
        {
            _form?.BeginInvoke(new Action(() =>
            {
                _timer?.Stop();
                _form?.Close();
            }));
        }
        catch
        {
            // Already closed.
        }
    }
}
