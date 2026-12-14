using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Task-manager style process list with details, priority and suspend/resume.
public sealed partial class ClientTab
{
    private readonly DataGridView _processGrid = new();
    private readonly Button _processRefresh = new();
    private readonly CheckBox _processAutoRefresh = new();
    private readonly System.Windows.Forms.Timer _processTimer = new() { Interval = 2000 };
    private readonly TextBox _processDetails = new();
    private readonly ComboBox _processPriority = new();
    private bool _processBusy;

    private TabPage CreateProcessesTab()
    {
        var page = new TabPage("Processes");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

        _processRefresh.Text = "Refresh";
        _processRefresh.Width = 80;
        _processRefresh.Click += (_, _) => _ = RefreshProcessesAsync();

        var kill = new Button { Text = "End process", Width = 95 };
        kill.Click += (_, _) => EndSelectedProcess(false);

        var killTree = new Button { Text = "End tree", Width = 80 };
        killTree.Click += (_, _) => EndSelectedProcess(true);

        var suspend = new Button { Text = "Suspend", Width = 80 };
        suspend.Click += (_, _) => ToggleSelectedProcess(true);

        var resume = new Button { Text = "Resume", Width = 75 };
        resume.Click += (_, _) => ToggleSelectedProcess(false);

        _processAutoRefresh.Text = "Auto refresh";
        _processAutoRefresh.AutoSize = true;
        _processAutoRefresh.Padding = new Padding(8, 7, 0, 0);
        _processAutoRefresh.CheckedChanged += (_, _) =>
        {
            if (_processAutoRefresh.Checked)
            {
                _processTimer.Start();
            }
            else
            {
                _processTimer.Stop();
            }
        };
        _processTimer.Tick += (_, _) =>
        {
            if (!_connection.IsClosed)
            {
                _ = RefreshProcessesAsync();
            }
        };

        toolbar.Controls.AddRange(new Control[]
        {
            _processRefresh, kill, killTree, suspend, resume, _processAutoRefresh
        });

        _processGrid.Dock = DockStyle.Fill;
        _processGrid.ReadOnly = true;
        _processGrid.AllowUserToAddRows = false;
        _processGrid.AllowUserToDeleteRows = false;
        _processGrid.AllowUserToResizeRows = false;
        _processGrid.RowHeadersVisible = false;
        _processGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _processGrid.MultiSelect = false;
        _processGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "PID", FillWeight = 8 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 16 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "CPU %", FillWeight = 8 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Memory", FillWeight = 10 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Company", FillWeight = 16 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Path", FillWeight = 22 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Window title", FillWeight = 14 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Started", FillWeight = 10 });
        _processGrid.SelectionChanged += (_, _) => ShowProcessDetails();

        var detailsPanel = new Panel { Dock = DockStyle.Bottom, Height = 110 };

        _processDetails.Dock = DockStyle.Fill;
        _processDetails.Multiline = true;
        _processDetails.ReadOnly = true;
        _processDetails.ScrollBars = ScrollBars.Vertical;
        _processDetails.Font = new Font("Consolas", 9f);
        _processDetails.BorderStyle = BorderStyle.None;

        var priorityPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 210,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(6)
        };
        priorityPanel.Controls.Add(new Label { Text = "Priority", AutoSize = true });
        _processPriority.DropDownStyle = ComboBoxStyle.DropDownList;
        _processPriority.Width = 180;
        _processPriority.Items.AddRange(new object[] { "Idle", "BelowNormal", "Normal", "AboveNormal", "High", "RealTime" });
        _processPriority.SelectedIndex = 2;
        var applyPriority = new Button { Text = "Apply priority", Width = 180 };
        applyPriority.Click += (_, _) => ApplyPriority();
        priorityPanel.Controls.AddRange(new Control[] { _processPriority, applyPriority });

        detailsPanel.Controls.Add(_processDetails);
        detailsPanel.Controls.Add(priorityPanel);

        page.Controls.Add(_processGrid);
        page.Controls.Add(detailsPanel);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_processGrid.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = RefreshProcessesAsync();
            }

            if (_processAutoRefresh.Checked)
            {
                _processTimer.Start();
            }
        };
        page.Leave += (_, _) => _processTimer.Stop();

        return page;
    }

    private ProcessEntryDto? SelectedProcess() =>
        _processGrid.SelectedRows.Count > 0 ? _processGrid.SelectedRows[0].Tag as ProcessEntryDto : null;

    private void ShowProcessDetails()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            _processDetails.Text = "";
            return;
        }

        _processDetails.Text = string.Join(Environment.NewLine, new[]
        {
            $"PID {process.Pid} · {process.Name} · CPU {process.CpuPercent:0.0} % · {FormatSize(process.WorkingSetBytes)}",
            $"Path       : {(process.Path.Length == 0 ? "n/a" : process.Path)}",
            $"Company    : {process.Company}",
            $"Description: {process.Description}",
            $"Title      : {process.Title}",
            $"Started    : {process.StartTime?.LocalDateTime.ToString("G") ?? "n/a"}"
        });
    }

    private async Task RefreshProcessesAsync()
    {
        if (_processBusy)
        {
            return;
        }

        _processBusy = true;
        _processRefresh.Enabled = false;
        var selectedPid = SelectedProcess()?.Pid;
        try
        {
            var response = await RequestAsync(Commands.ProcessList, timeoutSeconds: 60);
            var list = response.As<ProcessListDto>() ?? throw new InvalidDataException("Invalid process list");
            _processGrid.Rows.Clear();
            foreach (var process in list.Processes)
            {
                var index = _processGrid.Rows.Add(
                    process.Pid,
                    process.Name,
                    process.CpuPercent.ToString("0.0"),
                    FormatSize(process.WorkingSetBytes),
                    process.Company,
                    process.Path,
                    process.Title,
                    process.StartTime?.LocalDateTime.ToString("g") ?? "");
                _processGrid.Rows[index].Tag = process;
                if (process.Pid == selectedPid)
                {
                    _processGrid.Rows[index].Selected = true;
                }
            }

            ShowProcessDetails();
        }
        catch (Exception exception)
        {
            if (!_connection.IsClosed)
            {
                ShowError(exception);
            }

            _processTimer.Stop();
            _processAutoRefresh.Checked = false;
        }
        finally
        {
            _processBusy = false;
            _processRefresh.Enabled = true;
        }
    }

    private async void EndSelectedProcess(bool tree)
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        var what = tree ? "End this process and all of its child processes" : "End this process";
        if (MessageBox.Show(
                FindForm(),
                $"{what}?\n\n{process.Name} (PID {process.Pid})",
                "Confirm",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ProcessKill, new { pid = process.Pid, tree });
            await RefreshProcessesAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ToggleSelectedProcess(bool suspend)
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        if (suspend && MessageBox.Show(
                FindForm(),
                $"Suspend {process.Name} (PID {process.Pid})?\nA suspended process stops responding.",
                "Confirm",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(suspend ? Commands.ProcessSuspend : Commands.ProcessResume, new { pid = process.Pid });
            _processDetails.Text += Environment.NewLine + (suspend ? "Process suspended." : "Process resumed.");
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ApplyPriority()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        var priority = _processPriority.SelectedItem?.ToString() ?? "Normal";
        try
        {
            await RequestAsync(Commands.ProcessPriority, new { pid = process.Pid, priority });
            _processDetails.Text += Environment.NewLine + $"Priority set to {priority}.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }
}
