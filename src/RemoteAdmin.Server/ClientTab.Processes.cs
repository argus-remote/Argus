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

        _processAutoRefresh.Text = "Auto refresh";
        _processAutoRefresh.AutoSize = true;
        _processAutoRefresh.Padding = new Padding(8, 7, 0, 0);

        _processTree.Text = "Tree";
        _processTree.AutoSize = true;
        _processTree.Padding = new Padding(8, 7, 0, 0);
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
            _processRefresh, _processFilter, kill, killTree, suspend, resume, runAs, modules, memory, limits, windowsButton, _processAutoRefresh, _processTree, _autoPriority, _watchdog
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
        processMenu.Items.Add("CPU affinity…", null, (_, _) => _ = ShowAffinityAsync());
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
                       + process.Name;
            var index = _processGrid.Rows.Add(
                process.Pid,
                name,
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
            }

            var alive = list.Processes.Select(process => process.Pid).ToHashSet();
            foreach (var pid in _processCpuHistory.Keys.Where(pid => !alive.Contains(pid)).ToArray())
            {
                _processCpuHistory.Remove(pid);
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
            long total = regions.Sum(region => region.Size);
            using var dialog = new TextListForm(
                $"Memory map - {process.Name} (PID {process.Pid}) - {FormatSize(total)}",
                new[] { "Base", "Size", "State", "Type", "Protect" },
                regions.Select(region => new[] { region.BaseAddress, FormatSize(region.Size), region.State, region.Type, region.Protect }).ToArray());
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
