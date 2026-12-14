using System.Diagnostics;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>One dashboard tab per connected client, with a page for each administration area.</summary>
public sealed partial class ClientTab : UserControl
{
    private readonly AgentConnection _connection;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label _connectionStatus = new();
    private readonly Button _disconnectButton = new();
    private readonly Button _closeTabButton = new();
    private readonly System.Windows.Forms.Timer _latencyTimer = new() { Interval = 5000 };
    private bool _latencyBusy;
    private bool _cleanedUp;

    public ClientTab(AgentConnection connection)
    {
        _connection = connection;
        Dock = DockStyle.Fill;

        var bottomBar = new Panel { Dock = DockStyle.Bottom, Height = 28 };

        _connectionStatus.Dock = DockStyle.Fill;
        _connectionStatus.TextAlign = ContentAlignment.MiddleLeft;
        _connectionStatus.Padding = new Padding(8, 0, 0, 0);
        _connectionStatus.Text = $"Connected to {connection.Hello?.Name} ({connection.RemoteAddress})";
        _connectionStatus.ForeColor = Color.DarkGreen;

        _disconnectButton.Text = "Disconnect";
        _disconnectButton.AutoSize = true;
        _disconnectButton.Click += (_, _) => _ = _connection.DisposeAsync();

        _closeTabButton.Text = "Close tab";
        _closeTabButton.AutoSize = true;
        _closeTabButton.Click += (_, _) => CloseTab();

        var bottomButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 190,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };
        bottomButtons.Controls.Add(_disconnectButton);
        bottomButtons.Controls.Add(_closeTabButton);

        bottomBar.Controls.Add(_connectionStatus);
        bottomBar.Controls.Add(bottomButtons);

        _tabs.TabPages.Add(CreateDesktopTab());
        _tabs.TabPages.Add(CreateFilesTab());
        _tabs.TabPages.Add(CreateProcessesTab());
        _tabs.TabPages.Add(CreateServicesTab());
        _tabs.TabPages.Add(CreateStartupTab());
        _tabs.TabPages.Add(CreateSoftwareTab());
        _tabs.TabPages.Add(CreateShellTab());
        _tabs.TabPages.Add(CreateRegistryTab());
        _tabs.TabPages.Add(CreateNetworkTab());
        _tabs.TabPages.Add(CreateSystemTab());
        _tabs.TabPages.Add(CreateAdminTab());

        Controls.Add(_tabs);
        Controls.Add(bottomBar);

        _connection.BinaryReceived += OnBinaryReceived;
        _connection.EventReceived += OnAgentEvent;
        _connection.Closed += OnConnectionClosed;

        _latencyTimer.Tick += async (_, _) => await UpdateLatencyAsync();
        _latencyTimer.Start();

        Disposed += (_, _) => Cleanup();
        Theme.Apply(this);
    }

    private void CloseTab()
    {
        if (Parent is TabPage page && page.Parent is TabControl tabs)
        {
            tabs.TabPages.Remove(page);
            page.Dispose();
        }
    }

    private async Task UpdateLatencyAsync()
    {
        if (_latencyBusy || _connection.IsClosed)
        {
            return;
        }

        _latencyBusy = true;
        var started = Stopwatch.GetTimestamp();
        try
        {
            await _connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5));
            var milliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            _connectionStatus.Text =
                $"Connected to {_connection.Hello?.Name} ({_connection.RemoteAddress}) · {milliseconds:0} ms";
        }
        catch
        {
            // A missed ping is not fatal; keep the previous status.
        }
        finally
        {
            _latencyBusy = false;
        }
    }

    private async Task<Message> RequestAsync(string command, object? payload = null, int timeoutSeconds = 30) =>
        await _connection.RequestAsync(command, payload, TimeSpan.FromSeconds(timeoutSeconds));

    private void ShowError(Exception exception)
    {
        if (IsDisposed)
        {
            return;
        }

        MessageBox.Show(FindForm(), exception.Message, "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void OnConnectionClosed(AgentConnection connection)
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

            _latencyTimer.Stop();
            _disconnectButton.Enabled = false;
            _connectionStatus.Text = "Disconnected";
            _connectionStatus.ForeColor = Color.Firebrick;
            _tabs.Enabled = false;
        });
    }

    private void Cleanup()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;
        _latencyTimer.Stop();
        _latencyTimer.Dispose();
        _connection.BinaryReceived -= OnBinaryReceived;
        _connection.EventReceived -= OnAgentEvent;
        _connection.Closed -= OnConnectionClosed;
        CleanupDesktop();
        CleanupShell();
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }
}
