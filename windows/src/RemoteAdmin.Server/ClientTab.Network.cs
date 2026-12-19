using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Active TCP/UDP connections plus ping and DNS tools.
public sealed partial class ClientTab
{
    private readonly DataGridView _networkGrid = new();
    private readonly TextBox _networkHost = new();
    private readonly NumericUpDown _networkPort = new();
    private readonly RichTextBox _networkOutput = new();
    private readonly NumericUpDown _socksPort = new();
    private readonly Button _socksButton = new();
    private readonly Label _socksStatus = new();
    private SocksProxy? _socks;

    private TabPage CreateNetworkTab()
    {
        var page = new TabPage("Network");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true };

        var refresh = new Button { Text = "Refresh", Width = 80 };
        refresh.Click += (_, _) => _ = LoadConnectionsAsync();

        _networkHost.Width = 200;
        _networkHost.PlaceholderText = "Host or IP (e.g. 8.8.8.8)";

        _networkPort.Width = 70;
        _networkPort.Minimum = 1;
        _networkPort.Maximum = 65535;
        _networkPort.Value = 4444;

        var ping = new Button { Text = "Ping", Width = 60 };
        ping.Click += PingHostButton;

        var resolve = new Button { Text = "Resolve", Width = 70 };
        resolve.Click += ResolveHostButton;

        var testPort = new Button { Text = "Test port", Width = 80 };
        testPort.Click += TestPortButton;

        var trace = new Button { Text = "Trace", Width = 60 };
        trace.Click += TraceHostButton;

        var showIpConfig = new Button { Text = "IP config", Width = 80 };
        showIpConfig.Click += async (_, _) =>
        {
            try
            {
                var response = await RequestAsync(Commands.AdminShell, new { command = "ipconfig /all" }, 60);
                var result = response.As<AdminShellResultDto>();
                _networkOutput.AppendText((result?.Output ?? "") + Environment.NewLine);
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        };

        var renewNetwork = new Button { Text = "Renew DHCP / DNS", Width = 135 };        renewNetwork.Click += async (_, _) =>
        {
            try
            {
                var response = await RequestAsync(Commands.AdminNetworkRenew, null, 60);
                var result = response.As<AdminShellResultDto>();
                _networkOutput.AppendText((result?.Output ?? "") + Environment.NewLine);
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        };

        var clear = new Button { Text = "Clear output", Width = 90 };
        clear.Click += (_, _) => _networkOutput.Clear();

        _socksPort.Width = 60;
        _socksPort.Minimum = 1;
        _socksPort.Maximum = 65535;
        _socksPort.Value = 1080;
        _socksButton.Text = "Start SOCKS5";
        _socksButton.Width = 95;
        _socksButton.Click += (_, _) => ToggleSocksProxy();
        _socksStatus.AutoSize = true;
        _socksStatus.Padding = new Padding(8, 7, 0, 0);
        _socksStatus.Text = "SOCKS5 stopped";

        toolbar.Controls.AddRange(new Control[]
        {
            refresh, _networkHost, _networkPort, ping, resolve, testPort, trace, showIpConfig, renewNetwork, clear,
            _socksPort, _socksButton, _socksStatus
        });

        _networkGrid.Dock = DockStyle.Fill;
        _networkGrid.ReadOnly = true;
        _networkGrid.AllowUserToAddRows = false;
        _networkGrid.AllowUserToDeleteRows = false;
        _networkGrid.AllowUserToResizeRows = false;
        _networkGrid.RowHeadersVisible = false;
        _networkGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _networkGrid.MultiSelect = false;
        _networkGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _networkGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Proto", FillWeight = 8 });
        _networkGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Local", FillWeight = 20 });
        _networkGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Remote", FillWeight = 20 });
        _networkGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "State", FillWeight = 14 });
        _networkGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "PID", FillWeight = 8 });
        _networkGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Process", FillWeight = 20 });
        _networkGrid.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C)
            {
                CopySelectedConnection();
            }
        };
        var connectionMenu = new ContextMenuStrip();
        connectionMenu.Items.Add("Copy row", null, (_, _) => CopySelectedConnection());
        _networkGrid.ContextMenuStrip = connectionMenu;

        _networkOutput.Dock = DockStyle.Fill;
        _networkOutput.ReadOnly = true;
        _networkOutput.BackColor = Color.Black;
        _networkOutput.ForeColor = Color.Gainsboro;
        _networkOutput.Font = new Font("Consolas", 9.5f);
        _networkOutput.WordWrap = false;

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        split.Controls.Add(_networkGrid, 0, 0);
        split.Controls.Add(_networkOutput, 0, 1);

        page.Controls.Add(split);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_networkGrid.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = LoadConnectionsAsync();
            }
        };
        return page;
    }

    private async Task LoadConnectionsAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.NetworkConnections, timeoutSeconds: 60);
            var list = response.As<NetworkConnectionListDto>() ?? throw new InvalidDataException("Invalid connection list");
            _networkGrid.Rows.Clear();
            foreach (var connection in list.Connections)
            {
                _networkGrid.Rows.Add(
                    connection.Protocol,
                    connection.Local,
                    connection.Remote,
                    connection.State,
                    connection.Pid,
                    connection.Process);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ToggleSocksProxy()
    {
        if (_socks is not null)
        {
            _socks.Dispose();
            _socks = null;
            _socksButton.Text = "Start SOCKS5";
            _socksStatus.Text = "SOCKS5 stopped";
            return;
        }

        try
        {
            _socks = new SocksProxy(_connection, (int)_socksPort.Value);
            _socksButton.Text = "Stop SOCKS5";
            _socksStatus.Text = $"SOCKS5 on 127.0.0.1:{_socks.Port}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void CleanupNetwork()
    {
        _socks?.Dispose();
        _socks = null;
    }

    private async void PingHostButton(object? sender, EventArgs e)
    {
        var host = _networkHost.Text.Trim();
        if (host.Length == 0)
        {
            return;
        }

        AppendNetwork($"Pinging {host}…\r\n");
        try
        {
            var response = await RequestAsync(Commands.NetworkPing, new { host, count = 4 }, 60);
            var result = response.As<PingResultDto>();
            AppendNetwork((result?.Output ?? "") + "\r\n");
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ResolveHostButton(object? sender, EventArgs e)
    {
        var host = _networkHost.Text.Trim();
        if (host.Length == 0)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.NetworkResolve, new { host }, 30);
            var result = response.As<ResolveResultDto>();
            AppendNetwork($"{result?.Host}:\r\n{string.Join("\r\n", result?.Addresses ?? Array.Empty<string>())}\r\n");
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void TestPortButton(object? sender, EventArgs e)
    {
        var host = _networkHost.Text.Trim();
        if (host.Length == 0)
        {
            return;
        }

        try
        {
            var port = (int)_networkPort.Value;
            AppendNetwork($"Testing {host}:{port}…\r\n");
            var response = await RequestAsync(Commands.NetworkTestPort, new { host, port, timeoutMs = 5000 }, 30);
            var result = response.As<PortTestDto>();
            AppendNetwork(result is null
                ? "No result.\r\n"
                : $"{result.Host}:{result.Port} -> {(result.Reachable ? "OPEN" : "closed / unreachable")} ({result.ElapsedMs:0} ms){(result.Error.Length > 0 ? " - " + result.Error : "")}\r\n");
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void TraceHostButton(object? sender, EventArgs e)
    {
        var host = _networkHost.Text.Trim();
        if (host.Length == 0)
        {
            return;
        }

        AppendNetwork($"Tracing {host}…\r\n");
        try
        {
            var response = await RequestAsync(Commands.NetworkTrace, new { host }, 120);
            AppendNetwork((response.As<PingResultDto>()?.Output ?? "") + "\r\n");
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void CopySelectedConnection()
    {
        if (_networkGrid.SelectedRows.Count == 0)
        {
            return;
        }

        var row = _networkGrid.SelectedRows[0];
        ClipboardHelper.SetText(string.Join("\t", row.Cells.Cast<DataGridViewCell>().Select(cell => cell.Value?.ToString() ?? "")));
    }

    private void AppendNetwork(string text)
    {
        if (_networkOutput.TextLength > 200_000)
        {
            _networkOutput.Clear();
        }

        _networkOutput.AppendText(text);
        _networkOutput.ScrollToCaret();
    }
}
