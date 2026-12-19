using System.Diagnostics;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Visual latency test: shows the same animated clock as the window opened on the target,
/// plus the measured round-trip time for reference.
/// </summary>
internal sealed class LatencyClockForm : Form
{
    private readonly Label _time = new();
    private readonly Label _rtt = new();
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 20 };
    private readonly System.Windows.Forms.Timer _ping = new() { Interval = 2000 };
    private bool _pingBusy;

    public LatencyClockForm(AgentConnection connection)
    {
        Text = "Visual latency test";
        Width = 460;
        Height = 200;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _time.Dock = DockStyle.Fill;
        _time.TextAlign = ContentAlignment.MiddleCenter;
        _time.Font = new Font("Consolas", 32f, FontStyle.Bold);
        _time.Text = "00:00:00.000";

        _rtt.Dock = DockStyle.Bottom;
        _rtt.Height = 26;
        _rtt.TextAlign = ContentAlignment.MiddleCenter;
        _rtt.Text = "Measuring the round-trip time…";

        var hint = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = SystemColors.GrayText,
            Text = "Compare with the clock shown on the target machine."
        };

        Controls.Add(_time);
        Controls.Add(hint);
        Controls.Add(_rtt);

        _clock.Tick += (_, _) => _time.Text = DateTime.Now.ToString("HH:mm:ss.fff");
        _clock.Start();

        _ping.Tick += async (_, _) => await MeasureAsync(connection);
        _ping.Start();
        _ = MeasureAsync(connection);

        FormClosed += (_, _) =>
        {
            _clock.Stop();
            _ping.Stop();
            _clock.Dispose();
            _ping.Dispose();
        };

        Theme.Apply(this);
        Localization.Translate(this);
    }

    private async Task MeasureAsync(AgentConnection connection)
    {
        if (_pingBusy || connection.IsClosed)
        {
            return;
        }

        _pingBusy = true;
        var started = Stopwatch.GetTimestamp();
        try
        {
            await connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5));
            var milliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            _rtt.Text = $"Round-trip: {milliseconds:0} ms - the clock gap also includes the two machines' clock offset";
        }
        catch
        {
            _rtt.Text = "Round-trip: unreachable";
        }
        finally
        {
            _pingBusy = false;
        }
    }
}
