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
    private readonly CheckBox _processTree = new();
    private readonly CheckBox _autoPriority = new();
    private readonly TextBox _processFilter = new();
    private ProcessEntryDto[] _processEntries = Array.Empty<ProcessEntryDto>();
    private int _processSortColumn = -1;
    private bool _processSortAscending = true;
    private readonly CheckBox _watchdog = new();
    private readonly System.Windows.Forms.Timer _watchdogTimer = new() { Interval = 10_000 };
    private string _watchdogName = "";
    private string _watchdogPath = "";
    private long _lastWatchdogStart;
    private bool _watchdogBusy;
    private readonly Dictionary<int, long> _autoPriorityDone = new();
    private readonly Dictionary<int, List<double>> _processCpuHistory = new();
    private readonly Dictionary<int, List<long>> _processMemoryHistory = new();
    private readonly Dictionary<int, List<int>> _processHandleHistory = new();
    private readonly Dictionary<int, LeakReport> _leakReports = new();
    private readonly HashSet<int> _leakSuspects = new();

    private sealed record LeakReport(
        int Pid,
        string Name,
        int Samples,
        long FirstBytes,
        long LastBytes,
        double SlopePerSample,
        double R2,
        int HandleGrowth);
    private Dictionary<int, string>? _processSnapshot;
    private readonly Dictionary<string, string> _priorityRules = new(LoadPriorityRules(), StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _priorityRuleDone = new();
    private readonly HashSet<string> _processFavorites = LoadProcessFavorites();

    private static string ProcessFavoritesPath => Path.Combine(AppContext.BaseDirectory, "process-favorites.txt");

    private static HashSet<string> LoadProcessFavorites()
    {
        try
        {
            return File.Exists(ProcessFavoritesPath)
                ? new HashSet<string>(File.ReadAllLines(ProcessFavoritesPath), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveProcessFavorites()
    {
        try
        {
            File.WriteAllLines(ProcessFavoritesPath, _processFavorites);
        }
        catch
        {
            // Best effort.
        }
    }

    private static string PriorityRulesPath => Path.Combine(AppContext.BaseDirectory, "process-priority-rules.json");

    private static Dictionary<string, string> LoadPriorityRules()
    {
        try
        {
            return File.Exists(PriorityRulesPath)
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(PriorityRulesPath))
                  ?? new Dictionary<string, string>()
                : new Dictionary<string, string>();
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    private void SavePriorityRules()
    {
        try
        {
            File.WriteAllText(PriorityRulesPath, System.Text.Json.JsonSerializer.Serialize(
                _priorityRules,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Best effort.
        }
    }

    /// <summary>Applies the user's "process name = priority" rules once per process.</summary>
    private void ApplyPriorityRules(ProcessEntryDto[] processes)
    {
        if (_priorityRules.Count == 0)
        {
            return;
        }

        foreach (var process in processes)
        {
            if (_priorityRuleDone.Contains(process.Pid))
            {
                continue;
            }

            var rule = _priorityRules.FirstOrDefault(pair =>
                process.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)
                || process.Name.Equals(Path.GetFileNameWithoutExtension(pair.Key), StringComparison.OrdinalIgnoreCase));
            if (rule.Key is null)
            {
                continue;
            }

            _priorityRuleDone.Add(process.Pid);
            _ = SendInputAsync(Commands.ProcessPriority, new { pid = process.Pid, priority = rule.Value });
        }
    }

    private void EditPriorityRules()
    {
        using var dialog = new Form
        {
            Text = "Priority rules",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(400, 320),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };
        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 40,
            Padding = new Padding(6),
            Text = "One rule per line: process=priority" + Environment.NewLine
                   + "Priorities: Idle, BelowNormal, Normal, AboveNormal, High"
        };
        var editor = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Both,
            Font = new Font("Consolas", 9.5f),
            Text = string.Join(Environment.NewLine, _priorityRules.Select(pair => $"{pair.Key}={pair.Value}"))
        };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 30 };
        dialog.Controls.Add(editor);
        dialog.Controls.Add(hint);
        dialog.Controls.Add(ok);
        dialog.AcceptButton = ok;
        Theme.Apply(dialog);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _priorityRules.Clear();
        foreach (var line in editor.Lines)
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Length > 0 && parts[1].Trim().Length > 0)
            {
                _priorityRules[parts[0].Trim()] = parts[1].Trim();
            }
        }

        SavePriorityRules();
        _priorityRuleDone.Clear();
    }

    private readonly Panel _cpuGraph = new() { Dock = DockStyle.Bottom, Height = 70 };
    private readonly List<float> _cpuHistory = new();
    private long _lastCpuAlert;
    private long _totalRamBytes;
    private bool _processBusy;

    private TabPage CreateProcessesTab()
    {
        var page = new TabPage("Processes");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

        _processRefresh.Text = "Refresh";
        _processRefresh.Width = 80;
        _processRefresh.Click += (_, _) => _ = RefreshProcessesAsync();

        _processFilter.Width = 150;
        _processFilter.PlaceholderText = "Filter processes…";
        _processFilter.TextChanged += (_, _) => RenderProcesses(SelectedProcess()?.Pid ?? -1);

        var kill = new Button { Text = "End process", Width = 95 };
        kill.Click += (_, _) => EndSelectedProcess(false);

        var killTree = new Button { Text = "End tree", Width = 80 };
        killTree.Click += (_, _) => EndSelectedProcess(true);

        var suspend = new Button { Text = "Suspend", Width = 80 };
        suspend.Click += (_, _) => ToggleSelectedProcess(true);

        var resume = new Button { Text = "Resume", Width = 75 };
        resume.Click += (_, _) => ToggleSelectedProcess(false);

        var runAs = new Button { Text = "Run as…", Width = 75 };
        runAs.Click += (_, _) => _ = RunAsAsync();

        var modules = new Button { Text = "Modules…", Width = 80 };
        modules.Click += ShowProcessModules;

        var memory = new Button { Text = "Memory…", Width = 75 };
        memory.Click += ShowProcessMemory;

        var limits = new Button { Text = "Limits…", Width = 70 };
        limits.Click += (_, _) => _ = RunWithLimitsAsync();

        var windowsButton = new Button { Text = "Windows…", Width = 80 };
        windowsButton.Click += (_, _) => _ = ShowWindowsAsync();

        var killByName = new Button { Text = "Kill by name…", Width = 105 };
        killByName.Click += (_, _) => _ = KillProcessesByNameAsync();

        var servicesButton = new Button { Text = "Services…", Width = 80 };
        servicesButton.Click += (_, _) => _ = ShowProcessServicesAsync();

        var snapshotButton = new Button { Text = "Snapshot", Width = 80 };
        snapshotButton.Click += (_, _) => CompareProcessSnapshot();

        var suspendUser = new Button { Text = "Suspend user…", Width = 105 };
        suspendUser.Click += (_, _) => _ = SuspendUserAsync(true);

        var resumeUser = new Button { Text = "Resume user…", Width = 105 };
        resumeUser.Click += (_, _) => _ = SuspendUserAsync(false);

        var priorityRules = new Button { Text = "Rules…", Width = 70 };
        priorityRules.Click += (_, _) => EditPriorityRules();

        var leaksButton = new Button { Text = "Leaks…", Width = 70 };
        leaksButton.Click += (_, _) => ShowLeakReport();

        _processAutoRefresh.Text = "Auto refresh";
        _processAutoRefresh.AutoSize = true;
        _processAutoRefresh.Padding = new Padding(8, 7, 0, 0);

        _processTree.Text = "Tree";
        _processTree.AutoSize = true;
        _processTree.Padding = new Padding(8, 7, 0, 0);
        _processTree.Checked = true; // parent/child tree expanded by default
        _processTree.CheckedChanged += (_, _) => _ = RefreshProcessesAsync();

        _autoPriority.Text = "Auto-lower > 50 %";
        _autoPriority.AutoSize = true;
        _autoPriority.Padding = new Padding(8, 7, 0, 0);
        _autoPriority.CheckedChanged += (_, _) => _ = RefreshProcessesAsync();

        _watchdog.Text = "Watchdog";
        _watchdog.AutoSize = true;
        _watchdog.Padding = new Padding(8, 7, 0, 0);
        _watchdog.CheckedChanged += (_, _) => ToggleWatchdog();
        _watchdogTimer.Tick += async (_, _) => await WatchdogTickAsync();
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
            _processRefresh, _processFilter, kill, killTree, suspend, resume, runAs, modules, memory, limits, windowsButton, killByName, servicesButton, snapshotButton, suspendUser, resumeUser, priorityRules, leaksButton, _processAutoRefresh, _processTree, _autoPriority, _watchdog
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
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Private", FillWeight = 10 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Paged", FillWeight = 10 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Company", FillWeight = 16 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Path", FillWeight = 22 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Window title", FillWeight = 14 });
        _processGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Started", FillWeight = 10 });
        _processGrid.SelectionChanged += (_, _) => ShowProcessDetails();

        var columnMenu = new ContextMenuStrip();
        foreach (DataGridViewColumn column in _processGrid.Columns)
        {
            var item = new ToolStripMenuItem(column.HeaderText) { Checked = true, CheckOnClick = true };
            var captured = column;
            item.CheckedChanged += (_, _) => captured.Visible = item.Checked;
            columnMenu.Items.Add(item);
        }

        _processGrid.ColumnHeaderMouseClick += (_, eventArgs) =>
        {
            if (eventArgs.Button == MouseButtons.Right)
            {
                columnMenu.Show(_processGrid, _processGrid.PointToClient(Cursor.Position));
                return;
            }

            if (_processSortColumn == eventArgs.ColumnIndex)
            {
                _processSortAscending = !_processSortAscending;
            }
            else
            {
                _processSortColumn = eventArgs.ColumnIndex;
                _processSortAscending = true;
            }

            RenderProcesses(SelectedProcess()?.Pid ?? -1);
        };

        var processMenu = new ContextMenuStrip();
        processMenu.Items.Add("Minimize window", null, (_, _) => _ = WindowActionAsync("minimize"));
        processMenu.Items.Add("Restore window", null, (_, _) => _ = WindowActionAsync("restore"));
        processMenu.Items.Add("Maximize window", null, (_, _) => _ = WindowActionAsync("maximize"));
        processMenu.Items.Add("Always on top", null, (_, _) => _ = WindowActionAsync("ontop"));
        processMenu.Items.Add("Remove on top", null, (_, _) => _ = WindowActionAsync("normal"));
        processMenu.Items.Add("Toggle favorite", null, (_, _) => ToggleProcessFavorite());
        processMenu.Items.Add("Threads…", null, (_, _) => _ = ShowThreadsAsync());
        processMenu.Items.Add("Signature…", null, (_, _) => _ = ShowSignatureAsync());
        processMenu.Items.Add("Owner…", null, (_, _) => _ = ShowOwnerAsync());
        processMenu.Items.Add("Run as SYSTEM…", null, (_, _) => _ = RunAsSystemAsync());
        processMenu.Items.Add("CPU affinity…", null, (_, _) => _ = ShowAffinityAsync());
        processMenu.Items.Add("Cache / workspace…", null, (_, _) => _ = ShowProcessWorkspaceAsync());
        processMenu.Items.Add("Network connections…", null, (_, _) => _ = ShowProcessConnectionsAsync());
        _processGrid.ContextMenuStrip = processMenu;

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

        var ioPriority = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        ioPriority.Items.AddRange(new object[] { "VeryLow", "Low", "Normal", "High" });
        ioPriority.SelectedIndex = 2;
        var applyIo = new Button { Text = "Apply I/O priority", Width = 180 };
        applyIo.Click += (_, _) => _ = ApplyIoPriorityAsync(ioPriority.SelectedItem?.ToString() ?? "Normal");
        priorityPanel.Controls.Add(new Label { Text = "I/O priority", AutoSize = true });
        priorityPanel.Controls.AddRange(new Control[] { ioPriority, applyIo });

        detailsPanel.Controls.Add(_processDetails);
        detailsPanel.Controls.Add(priorityPanel);

        page.Controls.Add(_processGrid);
        page.Controls.Add(_cpuGraph);
        page.Controls.Add(detailsPanel);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_processGrid.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = RefreshProcessesAsync();
            }

            if (_totalRamBytes == 0 && !_connection.IsClosed)
            {
                _ = LoadTotalRamAsync();
            }

            if (_processAutoRefresh.Checked)
            {
                _processTimer.Start();
            }
        };
        page.Leave += (_, _) => _processTimer.Stop();

        _cpuGraph.Paint += (_, eventArgs) =>
        {
            var graphics = eventArgs.Graphics;
            graphics.Clear(Theme.IsDark ? Color.FromArgb(28, 28, 28) : Color.White);
            var height = _cpuGraph.Height;
            if (_cpuHistory.Count >= 2)
            {
                var step = _cpuGraph.Width / (float)Math.Max(1, _cpuHistory.Count - 1);
                using var pen = new Pen(Color.LimeGreen, 1.5f);
                for (var i = 1; i < _cpuHistory.Count; i++)
                {
                    graphics.DrawLine(
                        pen,
                        (i - 1) * step,
                        height - Math.Clamp(_cpuHistory[i - 1], 0, 100) / 100f * height,
                        i * step,
                        height - Math.Clamp(_cpuHistory[i], 0, 100) / 100f * height);
                }
            }

            using var textBrush = new SolidBrush(Theme.IsDark ? Color.Gainsboro : Color.Black);
            graphics.DrawString(
                _cpuHistory.Count > 0 ? $"CPU {_cpuHistory[^1]:0.0} %" : "CPU -",
                SystemFonts.DefaultFont,
                textBrush,
                4,
                2);
        };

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
            $"CPU trend  : {Sparkline(process.Pid)}",
            $"Agent      : {(_connection.Hello?.Elevated == true ? "elevated (admin actions possible)" : "standard user (no elevation)")}",
            $"Path       : {(process.Path.Length == 0 ? "n/a" : process.Path)}",
            $"Company    : {process.Company}",
            $"Description: {process.Description}",
            $"Title      : {process.Title}",
            $"Started    : {process.StartTime?.LocalDateTime.ToString("G") ?? "n/a"}"
        });
    }

    /// <summary>Last CPU samples of a process as a block sparkline.</summary>
    private string Sparkline(int pid)
    {
        const string blocks = "▁▂▃▄▅▆▇█";
        if (!_processCpuHistory.TryGetValue(pid, out var values) || values.Count == 0)
        {
            return "-";
        }

        return string.Concat(values.Select(value =>
                   blocks[(int)Math.Clamp(value / 100.0 * (blocks.Length - 1), 0, blocks.Length - 1)]))
               + $"  (max {values.Max():0.0} %)";
    }

    private async Task LoadTotalRamAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.SystemHardware, timeoutSeconds: 60);
            _totalRamBytes = response.As<HardwareInfoDto>()?.RamTotalBytes ?? 0;
        }
        catch
        {
            // Memory alerts stay off when the total is unknown.
        }
    }

    /// <summary>Warns once every 5 minutes when CPU stays above 90 % or memory use exceeds 90 % of the RAM.</summary>
    private void CheckResourceAlerts(ProcessEntryDto[] processes)
    {
        if (_connection.IsClosed || Environment.TickCount64 - _lastCpuAlert < 300_000)
        {
            return;
        }

        var cpu = _cpuHistory.Count >= 3 ? _cpuHistory.TakeLast(3).Average() : 0;
        var memory = processes.Sum(process => process.WorkingSetBytes);
        var memoryRatio = _totalRamBytes > 0 ? (double)memory / _totalRamBytes : 0;
        if (cpu <= 90 && memoryRatio <= 0.9)
        {
            return;
        }

        _lastCpuAlert = Environment.TickCount64;
        var detail = cpu > 90
            ? $"CPU at {cpu:0} % for 3 samples"
            : $"memory at {memoryRatio:P0} ({FormatSize(memory)} / {FormatSize(_totalRamBytes)})";
        _processDetails.Text = $"⚠ Resource alert: {detail}";
    }

    /// <summary>Fills the grid from the last process list, applying the filter and the sort.</summary>
    private void RenderProcesses(int selectedPid)
    {
        var filter = _processFilter.Text.Trim();
        IEnumerable<ProcessEntryDto> entries = _processEntries;
        if (filter.Length > 0)
        {
            entries = entries.Where(process =>
                process.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || process.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || process.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || process.Pid.ToString() == filter);
        }

        if (_processSortColumn >= 0)
        {
            entries = (_processSortColumn, _processSortAscending) switch
            {
                (0, true) => entries.OrderBy(process => process.Pid),
                (0, false) => entries.OrderByDescending(process => process.Pid),
                (2, true) => entries.OrderBy(process => process.CpuPercent),
                (2, false) => entries.OrderByDescending(process => process.CpuPercent),
                (3, true) => entries.OrderBy(process => process.WorkingSetBytes),
                (3, false) => entries.OrderByDescending(process => process.WorkingSetBytes),
                (_, true) => entries.OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase),
                _ => entries.OrderByDescending(process => process.Name, StringComparer.OrdinalIgnoreCase)
            };
        }
        else if (!_processTree.Checked)
        {
            entries = entries.OrderByDescending(process => _processFavorites.Contains(process.Name));
        }

        var array = entries.ToArray();
        _processGrid.Rows.Clear();
        var ordered = _processTree.Checked
            ? BuildProcessTree(array)
            : array.Select(process => (Process: process, Depth: 0));
        foreach (var (process, depth) in ordered)
        {
            var name = (depth == 0 ? "" : new string(' ', depth * 2) + "└ ")
                       + (_processFavorites.Contains(process.Name) ? "★ " : "")
                       + (_leakSuspects.Contains(process.Pid) ? "⚠ " : "")
                       + process.Name;
            var index = _processGrid.Rows.Add(
                process.Pid,
                name,
                process.CpuPercent.ToString("0.0"),
                FormatSize(process.WorkingSetBytes),
                FormatSize(process.PrivateBytes),
                FormatSize(process.PagedBytes),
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
            _processEntries = list.Processes;
            foreach (var process in list.Processes)
            {
                if (!_processCpuHistory.TryGetValue(process.Pid, out var history))
                {
                    history = new List<double>();
                    _processCpuHistory[process.Pid] = history;
                }

                history.Add(process.CpuPercent);
                if (history.Count > 24)
                {
                    history.RemoveAt(0);
                }

                if (!_processMemoryHistory.TryGetValue(process.Pid, out var memoryHistory))
                {
                    memoryHistory = new List<long>();
                    _processMemoryHistory[process.Pid] = memoryHistory;
                }

                // Private bytes track committed memory (what actually leaks); fall back to the
                // working set when the OS refuses the private counter (protected process).
                memoryHistory.Add(process.PrivateBytes > 0 ? process.PrivateBytes : process.WorkingSetBytes);
                if (memoryHistory.Count > 24)
                {
                    memoryHistory.RemoveAt(0);
                }

                if (!_processHandleHistory.TryGetValue(process.Pid, out var handleHistory))
                {
                    handleHistory = new List<int>();
                    _processHandleHistory[process.Pid] = handleHistory;
                }

                handleHistory.Add(process.Handles);
                if (handleHistory.Count > 24)
                {
                    handleHistory.RemoveAt(0);
                }
            }

            DetectMemoryLeaks();

            var alive = list.Processes.Select(process => process.Pid).ToHashSet();
            foreach (var pid in _processCpuHistory.Keys.Where(pid => !alive.Contains(pid)).ToArray())
            {
                _processCpuHistory.Remove(pid);
            }

            foreach (var pid in _processMemoryHistory.Keys.Where(pid => !alive.Contains(pid)).ToArray())
            {
                _processMemoryHistory.Remove(pid);
                _processHandleHistory.Remove(pid);
                _leakReports.Remove(pid);
            }

            foreach (var pid in _priorityRuleDone.Where(pid => !alive.Contains(pid)).ToArray())
            {
                _priorityRuleDone.Remove(pid);
            }

            RenderProcesses(selectedPid ?? -1);
            ShowProcessDetails();

            _cpuHistory.Add((float)Math.Clamp(list.Processes.Sum(process => process.CpuPercent), 0, 100));
            if (_cpuHistory.Count > 120)
            {
                _cpuHistory.RemoveAt(0);
            }

            _cpuGraph.Invalidate();
            CheckResourceAlerts(list.Processes);
            ApplyAutoPriority(list.Processes);
            ApplyPriorityRules(list.Processes);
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

    /// <summary>Depth-first order of the process list, children under their parent.</summary>
    private static IEnumerable<(ProcessEntryDto Process, int Depth)> BuildProcessTree(ProcessEntryDto[] processes)
    {
        var byParent = processes.GroupBy(process => process.ParentPid)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase).ToList());
        var pids = processes.Select(process => process.Pid).ToHashSet();
        var visited = new HashSet<int>();

        IEnumerable<(ProcessEntryDto, int)> Walk(ProcessEntryDto process, int depth)
        {
            if (!visited.Add(process.Pid))
            {
                yield break;
            }

            yield return (process, depth);
            if (!byParent.TryGetValue(process.Pid, out var children))
            {
                yield break;
            }

            foreach (var child in children)
            {
                foreach (var item in Walk(child, depth + 1))
                {
                    yield return item;
                }
            }
        }

        foreach (var root in processes.Where(process => !pids.Contains(process.ParentPid))
                     .OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var item in Walk(root, 0))
            {
                yield return item;
            }
        }

        foreach (var leftover in processes.Where(process => !visited.Contains(process.Pid)))
        {
            foreach (var item in Walk(leftover, 0))
            {
                yield return item;
            }
        }
    }

    private async void ShowProcessModules(object? sender, EventArgs e)
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessModules, new { pid = process.Pid }, 60);
            var modules = response.As<ProcessModuleListDto>()?.Modules ?? Array.Empty<ProcessModuleDto>();
            using var dialog = new TextListForm(
                $"Modules - {process.Name} (PID {process.Pid})",
                new[] { "Name", "Size", "Version", "Path" },
                modules.Select(module => new[] { module.Name, FormatSize(module.Size), module.Version, module.FileName }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ShowProcessMemory(object? sender, EventArgs e)
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessMemoryMap, new { pid = process.Pid }, 60);
            var regions = response.As<MemoryMapDto>()?.Regions ?? Array.Empty<MemoryRegionDto>();
            static bool IsSuspicious(MemoryRegionDto region) =>
                !region.Type.Contains("IMAGE", StringComparison.OrdinalIgnoreCase)
                && region.Protect.Contains("EXEC", StringComparison.OrdinalIgnoreCase);
            long total = regions.Sum(region => region.Size);
            var suspicious = regions.Count(IsSuspicious);
            using var dialog = new TextListForm(
                $"Memory map - {process.Name} (PID {process.Pid}) - {FormatSize(total)}"
                + (suspicious > 0 ? $" - ⚠ {suspicious} executable non-image region(s)" : ""),
                new[] { "Base", "Size", "State", "Type", "Protect" },
                regions.Select(region => new[]
                {
                    (IsSuspicious(region) ? "⚠ " : "") + region.BaseAddress,
                    FormatSize(region.Size),
                    region.State,
                    region.Type,
                    region.Protect
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowThreadsAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessThreads, new { pid = process.Pid }, 60);
            var list = response.As<ThreadListDto>() ?? new ThreadListDto(Array.Empty<ThreadDto>());
            using var dialog = new TextListForm(
                $"Threads - {process.Name} (PID {process.Pid})",
                new[] { "ID", "State", "Wait", "Priority", "CPU (ms)" },
                list.Threads.Select(thread => new[]
                {
                    thread.Id.ToString(), thread.State, thread.WaitReason, thread.Priority, thread.CpuMs.ToString()
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Cache and workspace figures of the selected process: memory, handles, I/O and modules.</summary>
    private async Task ShowProcessWorkspaceAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        var rows = new List<string[]>
        {
            new[] { "Working set", FormatSize(process.WorkingSetBytes), "physical memory in use" },
            new[] { "Private bytes", FormatSize(process.PrivateBytes), "not shared with others" },
            new[] { "Paged bytes", FormatSize(process.PagedBytes), "pagefile-backed (cache)" },
            new[] { "Virtual size", FormatSize(process.VirtualBytes), "reserved address space" },
            new[] { "Handles", process.Handles.ToString(), "" },
            new[] { "Threads", process.Threads.ToString(), "" }
        };

        try
        {
            var ioResponse = await RequestAsync(Commands.AdminProcessIo, timeoutSeconds: 60);
            if (ioResponse.As<ProcessIoListDto>()?.Processes.FirstOrDefault(entry => entry.Pid == process.Pid) is { } io)
            {
                rows.Add(new[] { "I/O read", FormatSize(io.ReadBytes), $"{io.ReadOperations} operation(s)" });
                rows.Add(new[] { "I/O written", FormatSize(io.WriteBytes), $"{io.WriteOperations} operation(s)" });
            }

            var modulesResponse = await RequestAsync(Commands.ProcessModules, new { pid = process.Pid }, 60);
            var modules = modulesResponse.As<ProcessModuleListDto>()?.Modules ?? Array.Empty<ProcessModuleDto>();
            rows.Add(new[] { "Modules", modules.Length.ToString(), FormatSize(modules.Sum(module => module.Size)) });

            using var dialog = new TextListForm(
                $"Cache / workspace - {process.Name} (PID {process.Pid})",
                new[] { "Metric", "Value", "Detail" },
                rows.ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowAffinityAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        var value = PromptForm.Show(FindForm(), "CPU affinity", "Mask in hex (empty = read only) :", "");
        long mask = 0;
        if (!string.IsNullOrWhiteSpace(value))
        {
            try
            {
                mask = Convert.ToInt64(value.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase), 16);
            }
            catch
            {
                MessageBox.Show(FindForm(), "Invalid hex mask.", "CPU affinity", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessAffinity, new { pid = process.Pid, mask }, 30);
            var affinity = response.As<AffinityDto>();
            MessageBox.Show(FindForm(), $"Affinity mask: 0x{affinity?.Mask:X}", "CPU affinity", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowProcessConnectionsAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.NetworkConnections, null, 60);
            var list = response.As<NetworkConnectionListDto>() ?? new NetworkConnectionListDto(Array.Empty<NetworkConnectionDto>());
            using var dialog = new TextListForm(
                $"Connections - {process.Name} (PID {process.Pid})",
                new[] { "Protocol", "Local", "Remote", "State" },
                list.Connections
                    .Where(connection => connection.Pid == process.Pid)
                    .Select(connection => new[] { connection.Protocol, connection.Local, connection.Remote, connection.State })
                    .ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowWindowsAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.ProcessWindows, null, 30);
            var list = response.As<WindowListDto>() ?? new WindowListDto(Array.Empty<WindowEntryDto>());
            using var dialog = new TextListForm(
                "Windows (double-click to bring to front)",
                new[] { "Handle", "PID", "Class", "Title" },
                list.Windows.Select(window => new[]
                {
                    window.Handle.ToString(),
                    window.Pid.ToString(),
                    window.ClassName,
                    window.Title
                }).ToArray(),
                row =>
                {
                    if (long.TryParse(row[0], out var handle))
                    {
                        _ = RequestAsync(Commands.ProcessWindowActivate, new { handle }, 15);
                    }
                });
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RunAsSystemAsync()
    {
        var process = SelectedProcess();
        var program = PromptForm.Show(FindForm(), "Run as SYSTEM", "Program:", process?.Path ?? "");
        if (string.IsNullOrWhiteSpace(program))
        {
            return;
        }

        var arguments = PromptForm.Show(FindForm(), "Run as SYSTEM", "Arguments:", "");
        if (arguments is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminRunAsSystem, new { path = program.Trim(), arguments }, 60);
            _processDetails.Text = $"Started {program.Trim()} as SYSTEM.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowOwnerAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessOwner, new { pid = process.Pid }, 30);
            var owner = response.As<OwnerDto>();
            MessageBox.Show(
                FindForm(),
                $"Owner: {owner?.Domain}\\{owner?.User}",
                $"Owner - {process.Name}",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowSignatureAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessSignature, new { pid = process.Pid }, 60);
            var signature = response.As<SignatureDto>();
            MessageBox.Show(
                FindForm(),
                signature is { Signed: true }
                    ? "Signed by:\n" + signature.Signer
                    : "Not signed (or no signature could be read).",
                $"Signature - {process.Name}",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RunWithLimitsAsync()
    {
        var values = Prompt(
            "Run with memory limit",
            ("Program", ""),
            ("Arguments", ""),
            ("Memory limit (MB)", "512"));
        if (values is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(
                Commands.AdminJobRun,
                new
                {
                    fileName = values[0],
                    arguments = values[1],
                    memoryLimitMb = int.TryParse(values[2], out var megabytes) ? megabytes : 0
                },
                60);
            var result = response.As<ProcessRunDto>();
            _processDetails.Text = $"Started {result?.FileName} in a job object (PID {result?.Pid}).";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Starts watching the selected process; it is restarted when it disappears.</summary>
    private void ToggleWatchdog()
    {
        if (!_watchdog.Checked)
        {
            _watchdogTimer.Stop();
            _watchdogName = "";
            _watchdogPath = "";
            return;
        }

        var process = SelectedProcess();
        if (process is null || process.Path.Length == 0)
        {
            _watchdog.Checked = false;
            _processDetails.Text = "Select a process with a known path to watch it.";
            return;
        }

        _watchdogName = process.Name;
        _watchdogPath = process.Path;
        _lastWatchdogStart = 0;
        _watchdogTimer.Start();
        _processDetails.Text = $"Watchdog: {_watchdogName} ({_watchdogPath}) - restarting if it stops.";
    }

    private async Task WatchdogTickAsync()
    {
        if (_watchdogBusy || _watchdogName.Length == 0 || _connection.IsClosed)
        {
            return;
        }

        _watchdogBusy = true;
        try
        {
            var response = await RequestAsync(Commands.ProcessList, timeoutSeconds: 60);
            var list = response.As<ProcessListDto>();
            if (list is null)
            {
                return;
            }

            var running = list.Processes.Any(process =>
                process.Name.Equals(_watchdogName, StringComparison.OrdinalIgnoreCase));
            if (running || Environment.TickCount64 - _lastWatchdogStart < 30_000)
            {
                return;
            }

            _lastWatchdogStart = Environment.TickCount64;
            var startResponse = await RequestAsync(Commands.AdminStartProcess, new { path = _watchdogPath, arguments = "" }, 30);
            var started = startResponse.As<ProcessRunDto>();
            _processDetails.Text = $"Watchdog restarted {_watchdogName} (PID {started?.Pid}).";
            WatchdogAlert?.Invoke($"{_watchdogName} disappeared - restarted (PID {started?.Pid}).");
            AuditLog.Write("watchdog.restart", $"{_watchdogName} {_watchdogPath}");
        }
        catch
        {
            // A missed watchdog tick is retried on the next one.
        }
        finally
        {
            _watchdogBusy = false;
        }
    }

    private void ToggleProcessFavorite()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        if (!_processFavorites.Remove(process.Name))
        {
            _processFavorites.Add(process.Name);
        }

        SaveProcessFavorites();
        _ = RefreshProcessesAsync();
    }

    private async Task WindowActionAsync(string action)
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ProcessWindow, new { pid = process.Pid, action }, 15);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RunAsAsync()
    {
        var values = Prompt(
            "Run as another user",
            ("Program", ""),
            ("Arguments", ""),
            ("User name", ""),
            ("Password", ""),
            ("Domain (empty = local)", ""));
        if (values is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(
                Commands.AdminRunAs,
                new
                {
                    fileName = values[0],
                    arguments = values[1],
                    userName = values[2],
                    password = values[3],
                    domain = values[4]
                },
                60);
            var result = response.As<ProcessRunDto>();
            _processDetails.Text = $"Started {result?.FileName} as another user (PID {result?.Pid}).";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "svchost", "explorer", "dwm", "fontdrvhost", "spoolsv", "MsMpEng", "SystemSettings",
        "RemoteAdmin.Client", "RemoteAdmin.Server"
    };

    /// <summary>
    /// Opt-in policy: processes above 50 % CPU get BelowNormal priority (once per minute each),
    /// never for system or RemoteAdmin processes.
    /// </summary>
    private void ApplyAutoPriority(ProcessEntryDto[] processes)
    {
        if (!_autoPriority.Checked || _connection.IsClosed)
        {
            return;
        }

        var now = Environment.TickCount64;
        foreach (var process in processes)
        {
            if (process.CpuPercent < 50 || process.Pid <= 4 || ProtectedProcesses.Contains(process.Name))
            {
                continue;
            }

            if (_autoPriorityDone.TryGetValue(process.Pid, out var last) && now - last < 60_000)
            {
                continue;
            }

            _autoPriorityDone[process.Pid] = now;
            _ = SendInputAsync(Commands.ProcessPriority, new { pid = process.Pid, priority = "BelowNormal" });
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

    /// <summary>
    /// Flags processes whose committed memory grows steadily (least-squares trend with a
    /// good fit) or whose handle count keeps climbing - both typical leak signatures.
    /// </summary>
    private void DetectMemoryLeaks()
    {
        _leakSuspects.Clear();
        _leakReports.Clear();
        var names = _processEntries.ToDictionary(process => process.Pid, process => process.Name);
        foreach (var (pid, history) in _processMemoryHistory)
        {
            if (history.Count < 8 || history.All(value => value == 0))
            {
                continue;
            }

            var first = history[0];
            var last = history[^1];
            var netGrowth = last - first;
            var (slope, r2) = LeakTrend.Linear(history);
            var handleGrowth = _processHandleHistory.TryGetValue(pid, out var handles) && handles.Count >= 8
                ? handles[^1] - handles[0]
                : 0;

            var memoryLeak = netGrowth >= 16L * 1024 * 1024 && slope > 0 && r2 >= 0.6;
            var handleLeak = handleGrowth >= 150;
            if (!memoryLeak && !handleLeak)
            {
                continue;
            }

            _leakSuspects.Add(pid);
            _leakReports[pid] = new LeakReport(
                pid,
                names.TryGetValue(pid, out var name) ? name : $"PID {pid}",
                history.Count,
                first,
                last,
                slope,
                r2,
                handleGrowth);
        }
    }

    private void ShowLeakReport()
    {
        if (_leakReports.Count == 0)
        {
            MessageBox.Show(
                FindForm(),
                "No leak suspect yet.\n\nThe detector needs at least 8 refreshes with auto refresh enabled for a process.\n"
                + "A process is flagged when its private memory keeps growing (trend ≥ 16 MB with a good fit)\n"
                + "or when its handle count climbs by 150+.",
                "Memory leaks",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var form = new Form
        {
            Text = "Memory leak suspects",
            Width = 720,
            Height = 380,
            StartPosition = FormStartPosition.CenterParent
        };
        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true
        };
        list.Columns.Add("PID", 60);
        list.Columns.Add("Process", 160);
        list.Columns.Add("Samples", 70);
        list.Columns.Add("Growth", 100);
        list.Columns.Add("Per refresh", 100);
        list.Columns.Add("Fit R²", 70);
        list.Columns.Add("Handles Δ", 80);
        foreach (var report in _leakReports.Values.OrderByDescending(entry => entry.SlopePerSample))
        {
            var item = new ListViewItem(new[]
            {
                report.Pid.ToString(),
                report.Name,
                report.Samples.ToString(),
                FormatSize(report.LastBytes - report.FirstBytes),
                FormatSize((long)Math.Max(0, report.SlopePerSample)),
                report.R2.ToString("0.00"),
                report.HandleGrowth.ToString("+0;-0;0")
            });
            list.Items.Add(item);
        }

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, FlowDirection = FlowDirection.RightToLeft };
        var close = new Button { Text = "Close", Width = 80, DialogResult = DialogResult.OK };
        var copy = new Button { Text = "Copy", Width = 80 };
        copy.Click += (_, _) =>
        {
            var text = string.Join(Environment.NewLine, _leakReports.Values.Select(report =>
                $"{report.Pid}\t{report.Name}\t{report.Samples}\t{report.LastBytes - report.FirstBytes}\t{report.HandleGrowth}"));
            if (text.Length > 0)
            {
                ClipboardHelper.SetText("PID\tProcess\tSamples\tGrowth\tHandles\n" + text);
            }
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(copy);
        form.Controls.Add(list);
        form.Controls.Add(buttons);
        form.ShowDialog(FindForm());
    }

    private async Task KillProcessesByNameAsync()
    {
        var name = PromptForm.Show(FindForm(), "Kill by name", "Process name:", _processFilter.Text.Trim());
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var matches = _processEntries
            .Where(process => process.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length == 0)
        {
            _processDetails.Text = $"No process named '{name.Trim()}'.";
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"End {matches.Length} process(es) named '{name.Trim()}'?\n\nPIDs: {string.Join(", ", matches.Select(match => match.Pid))}",
                "Confirm",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        var errors = new List<string>();
        foreach (var process in matches)
        {
            try
            {
                await RequestAsync(Commands.ProcessKill, new { pid = process.Pid, tree = false });
            }
            catch (Exception exception)
            {
                errors.Add($"PID {process.Pid}: {exception.Message}");
            }
        }

        await RefreshProcessesAsync();
        if (errors.Count > 0)
        {
            ShowError(new InvalidOperationException(string.Join(Environment.NewLine, errors)));
        }
    }

    private async Task ShowProcessServicesAsync()
    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ServicesList, timeoutSeconds: 60);
            var services = response.As<ServiceListDto>()?.Services ?? Array.Empty<ServiceEntryDto>();
            var matching = services.Where(service => service.ProcessId == process.Pid).ToArray();
            using var dialog = new TextListForm(
                $"Services of {process.Name} ({process.Pid})",
                new[] { "Service", "Display name", "Status", "Startup" },
                matching.Select(service => new[] { service.Name, service.DisplayName, service.Status, service.StartupType }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>First click stores the current process list, second click shows what started or exited.</summary>
    private void CompareProcessSnapshot()
    {
        var current = _processEntries.ToDictionary(process => process.Pid, process => process.Name);
        if (_processSnapshot is null)
        {
            _processSnapshot = current;
            _processDetails.Text = $"Snapshot taken ({current.Count} processes). Click Snapshot again to compare.";
            return;
        }

        var previous = _processSnapshot;
        _processSnapshot = null;
        var rows = current.Where(pair => !previous.ContainsKey(pair.Key))
            .Select(pair => new[] { "started", pair.Value, pair.Key.ToString() })
            .Concat(previous.Where(pair => !current.ContainsKey(pair.Key))
                .Select(pair => new[] { "exited", pair.Value, pair.Key.ToString() }))
            .OrderBy(row => row[0])
            .ThenBy(row => row[1], StringComparer.OrdinalIgnoreCase)
            .ToArray();
        using var dialog = new TextListForm($"Process changes ({rows.Length})", new[] { "Change", "Process", "PID" }, rows);
        dialog.ShowDialog(FindForm());
    }

    private async void ToggleSelectedProcess(bool suspend)    {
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

    private async Task SuspendUserAsync(bool suspend)
    {
        var user = PromptForm.Show(
            FindForm(),
            suspend ? "Suspend a user's processes" : "Resume a user's processes",
            "User name (e.g. alice or DOMAIN\\alice):",
            Environment.UserName);
        if (string.IsNullOrWhiteSpace(user))
        {
            return;
        }

        if (suspend && MessageBox.Show(
                FindForm(),
                $"Suspend every process of '{user.Trim()}'?\n\nThat user's session freezes until you use Resume user.",
                "Suspend user",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ProcessSuspendUser, new { user = user.Trim(), suspend }, 120);
            var result = response.As<AdminShellResultDto>();
            MessageBox.Show(FindForm(), result?.Output ?? "Done.", "Suspend user", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ApplyIoPriorityAsync(string priority)    {
        var process = SelectedProcess();
        if (process is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ProcessIoPriority, new { pid = process.Pid, priority }, 15);
            _processDetails.Text += Environment.NewLine + $"I/O priority set to {priority}.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }
}
