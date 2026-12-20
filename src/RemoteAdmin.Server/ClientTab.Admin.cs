using System.Text;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Admin tools (elevated agents): local users, scheduled tasks and event log.
public sealed partial class ClientTab
{
    private readonly Label _adminBanner = new();
    private readonly ListView _adminUsers = new();
    private readonly ListView _adminTasks = new();
    private readonly CheckBox _hideSystemTasks = new();
    private readonly ListView _adminEvents = new();
    private readonly ComboBox _adminEventLog = new();
    private readonly NumericUpDown _adminEventCount = new();
    private readonly ListView _adminGroups = new();
    private readonly ListView _adminDrivers = new();
    private readonly CheckBox _adminFwDomain = new();
    private readonly CheckBox _adminFwPrivate = new();
    private readonly CheckBox _adminFwPublic = new();
    private readonly CheckBox _adminRdp = new();
    private readonly TextBox _adminFwFilter = new();
    private readonly ListView _adminFwRules = new();
    private readonly ListView _adminPrinters = new();
    private readonly TextBox _adminWslOutput = new();
    private readonly CheckBox _adminRecentErrors = new();
    private readonly ListView _adminUpdates = new();
    private readonly ListView _adminFeatures = new();
    private readonly ListView _adminTimeline = new();
    private readonly TextBox _adminTimelineFilter = new();
    private readonly List<string[]> _timelineEntries = new();
    private readonly ListView _adminJobs = new();
    private readonly ListView _adminDisks = new();
    private readonly ListView _adminDevices = new();
    private readonly TextBox _adminDeviceFilter = new();
    private PnPDeviceDto[] _deviceEntries = Array.Empty<PnPDeviceDto>();
    private readonly TextBox _adminJobOutput = new();
    private FirewallRuleDto[] _firewallRules = Array.Empty<FirewallRuleDto>();
    private readonly TextBox _adminCommand = new();
    private readonly TextBox _adminOutput = new();
    private readonly Button _adminRun = new();
    private readonly TextBox _adminCmdCommand = new();
    private readonly TextBox _adminCmdOutput = new();
    private readonly Button _adminCmdRun = new();
    private bool _adminLoaded;

    private bool AdminElevated => _connection.Hello?.Elevated == true;

    private TabPage CreateAdminTab()
    {
        var page = new TabPage("Admin");

        _adminBanner.Dock = DockStyle.Top;
        _adminBanner.Height = 26;
        _adminBanner.TextAlign = ContentAlignment.MiddleLeft;
        _adminBanner.Padding = new Padding(8, 0, 0, 0);
        _adminBanner.Text = AdminElevated
            ? "Elevated permissions: YES (kept at logon) - user management, scheduled tasks, security log and admin shell are available."
            : "Elevated permissions: NO - admin actions are disabled. Click here to request administrator rights (UAC on the target).";
        _adminBanner.ForeColor = AdminElevated ? Color.DarkGreen : Color.DarkOrange;
        if (!AdminElevated)
        {
            _adminBanner.Cursor = Cursors.Hand;
            _adminBanner.Click += (_, _) => _ = ElevateAgentAsync();
        }
        page.Controls.Add(_adminBanner);

        var subTabs = new TabControl { Dock = DockStyle.Fill };
        subTabs.TabPages.Add(WrapSubTab("Users", CreateUsersBox()));
        subTabs.TabPages.Add(WrapSubTab("Tasks", CreateTasksBox()));
        subTabs.TabPages.Add(WrapSubTab("Event log", CreateEventsBox()));
        subTabs.TabPages.Add(CreateGroupsSubTab());
        subTabs.TabPages.Add(CreateDriversSubTab());
        subTabs.TabPages.Add(CreateFirewallSubTab());
        subTabs.TabPages.Add(CreatePrintersSubTab());
        subTabs.TabPages.Add(CreateDisksSubTab());
        subTabs.TabPages.Add(CreateDevicesSubTab());
        subTabs.TabPages.Add(CreateWslSubTab());
        subTabs.TabPages.Add(CreateUpdatesSubTab());
        subTabs.TabPages.Add(CreateFeaturesSubTab());
        subTabs.TabPages.Add(CreateDiagnosticsSubTab());
        subTabs.TabPages.Add(CreateJobsSubTab());
        subTabs.TabPages.Add(CreateTimelineSubTab());
        subTabs.TabPages.Add(CreateAdminShellSubTab());
        subTabs.TabPages.Add(CreateAdminCmdSubTab());

        // Docking: the Fill control must come first in the Controls collection
        // (it is laid out last), otherwise the banner hides the sub-tab headers.
        page.Controls.Add(subTabs);
        page.Controls.SetChildIndex(subTabs, 0);

        page.Enter += (_, _) =>
        {
            if (_adminLoaded || _connection.IsClosed)
            {
                return;
            }

            _adminLoaded = true;
            _ = LoadAdminUsersAsync();
            _ = LoadAdminTasksAsync();
            _ = LoadAdminEventsAsync();
            _ = LoadAdminGroupsAsync();
            _ = LoadAdminDriversAsync();
            _ = LoadFirewallAsync();
            _ = LoadAdminPrintersAsync();
            _ = LoadAdminDisksAsync();
            _ = LoadAdminDevicesAsync();
            _ = LoadJobsAsync();
            _ = LoadTimelineAsync();
        };

        return page;
    }

    private static TabPage WrapSubTab(string title, Control content)
    {
        var tab = new TabPage(title);
        content.Dock = DockStyle.Fill;
        tab.Controls.Add(content);
        return tab;
    }

    private TabPage CreateAdminShellSubTab()
    {
        var tab = new TabPage("PowerShell (admin)");
        var panel = new Panel { Dock = DockStyle.Fill };

        var bar = new Panel { Dock = DockStyle.Top, Height = 34 };
        _adminRun.Text = "Run";
        _adminRun.Width = 90;
        _adminRun.Location = new Point(0, 3);
        _adminRun.Click += (_, _) => _ = RunAdminShellAsync();
        var elevated = new Button { Text = "Run elevated…", Width = 110, Location = new Point(96, 3) };
        elevated.Click += (_, _) => _ = RunElevatedAsync();
        bar.Controls.Add(_adminRun);
        bar.Controls.Add(elevated);
        bar.Controls.Add(new Label
        {
            Text = "Runs powershell.exe on the target with the agent's rights (elevated if the agent is).",
            AutoSize = true,
            Location = new Point(100, 9),
            Tag = "muted"
        });

        _adminCommand.Multiline = true;
        _adminCommand.Dock = DockStyle.Top;
        _adminCommand.Height = 64;
        _adminCommand.Font = new Font("Consolas", 9f);
        _adminCommand.PlaceholderText = "Get-Service | Where-Object Status -eq 'Stopped'";

        _adminOutput.Multiline = true;
        _adminOutput.ReadOnly = true;
        _adminOutput.ScrollBars = ScrollBars.Both;
        _adminOutput.WordWrap = false;
        _adminOutput.Dock = DockStyle.Fill;
        _adminOutput.Font = new Font("Consolas", 9f);

        panel.Controls.Add(_adminOutput);
        panel.Controls.Add(_adminCommand);
        panel.Controls.Add(bar);
        tab.Controls.Add(panel);
        return tab;
    }

    private TabPage CreateAdminCmdSubTab()
    {
        var tab = new TabPage("CMD (admin)");
        var panel = new Panel { Dock = DockStyle.Fill };

        var bar = new Panel { Dock = DockStyle.Top, Height = 34 };
        _adminCmdRun.Text = "Run";
        _adminCmdRun.Width = 90;
        _adminCmdRun.Location = new Point(0, 3);
        _adminCmdRun.Click += (_, _) => _ = RunAdminCmdAsync();
        bar.Controls.Add(_adminCmdRun);
        bar.Controls.Add(new Label
        {
            Text = "Runs cmd.exe on the target with the agent's rights (elevated if the agent is).",
            AutoSize = true,
            Location = new Point(100, 9),
            Tag = "muted"
        });

        _adminCmdCommand.Multiline = true;
        _adminCmdCommand.Dock = DockStyle.Top;
        _adminCmdCommand.Height = 64;
        _adminCmdCommand.Font = new Font("Consolas", 9f);
        _adminCmdCommand.PlaceholderText = "ipconfig /all";

        _adminCmdOutput.Multiline = true;
        _adminCmdOutput.ReadOnly = true;
        _adminCmdOutput.ScrollBars = ScrollBars.Both;
        _adminCmdOutput.WordWrap = false;
        _adminCmdOutput.Dock = DockStyle.Fill;
        _adminCmdOutput.Font = new Font("Consolas", 9f);

        panel.Controls.Add(_adminCmdOutput);
        panel.Controls.Add(_adminCmdCommand);
        panel.Controls.Add(bar);
        tab.Controls.Add(panel);
        return tab;
    }

    private async Task RunAdminCmdAsync()
    {
        var command = _adminCmdCommand.Text.Trim();
        if (command.Length == 0)
        {
            return;
        }

        _adminCmdRun.Enabled = false;
        _adminCmdOutput.Text = "Running…";
        try
        {
            var response = await RequestAsync(Commands.AdminCmd, new { command }, 180);
            var result = response.As<AdminShellResultDto>();
            _adminCmdOutput.Text = (result?.Output ?? "")
                                   + Environment.NewLine + Environment.NewLine
                                   + $"[exit code {result?.ExitCode}]";
        }
        catch (Exception exception)
        {
            _adminCmdOutput.Text = exception.Message;
        }
        finally
        {
            _adminCmdRun.Enabled = true;
        }
    }

    private async Task RunAdminShellAsync()
    {
        var command = _adminCommand.Text.Trim();
        if (command.Length == 0)
        {
            return;
        }

        _adminRun.Enabled = false;
        _adminOutput.Text = "Running…";
        try
        {
            var response = await RequestAsync(Commands.AdminShell, new { command }, 180);
            var result = response.As<AdminShellResultDto>();
            _adminOutput.Text = (result?.Output ?? "")
                                 + Environment.NewLine + Environment.NewLine
                                 + $"[exit code {result?.ExitCode}]";
        }
        catch (Exception exception)
        {
            _adminOutput.Text = exception.Message;
        }
        finally
        {
            _adminRun.Enabled = true;
        }
    }

    private async Task RunElevatedAsync()
    {
        var command = PromptForm.Show(
            FindForm(),
            "Run elevated",
            "PowerShell command (a UAC prompt appears on the target):",
            "Get-Process | Select-Object -First 5");
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminElevatedCommand, new { command }, 120);
            _adminOutput.Text = "Elevated process started on the target - UAC must be accepted there.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Asks the agent to restart itself elevated through the Windows UAC prompt.</summary>
    private async Task ElevateAgentAsync()
    {
        if (AdminElevated)
        {
            return;
        }

        var confirm = MessageBox.Show(
            FindForm(),
            "The agent will request administrator rights on the target machine: a Windows UAC prompt will appear there. Accept it on the target to restart the agent elevated. Continue?",
            "Elevated permissions",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminElevate, null, 60);
            var result = response.As<ElevateResultDto>();
            MessageBox.Show(
                FindForm(),
                result?.Message ?? "Elevation requested.",
                "Elevated permissions",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private Control CreateUsersBox()
    {
        var box = new GroupBox { Text = "Local users", Dock = DockStyle.Fill };

        _adminUsers.View = View.Details;
        _adminUsers.FullRowSelect = true;
        _adminUsers.GridLines = true;
        _adminUsers.Dock = DockStyle.Fill;
        _adminUsers.Columns.Add("Name", 120);
        _adminUsers.Columns.Add("Admin", 55);
        _adminUsers.Columns.Add("Enabled", 60);
        _adminUsers.Columns.Add("Full name", 150);
        _adminUsers.Columns.Add("Description", 300);

        var buttons = AdminButtonBar();
        buttons.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminUsersAsync()));
        buttons.Controls.Add(AdminButton("Create…", () => _ = CreateAdminUserAsync(), true));
        buttons.Controls.Add(AdminButton("Delete", () => _ = DeleteAdminUserAsync(), true));
        buttons.Controls.Add(AdminButton("Enable/Disable", () => _ = ToggleAdminUserActiveAsync(), true));
        buttons.Controls.Add(AdminButton("Password…", () => _ = ChangeAdminUserPasswordAsync(), true));
        buttons.Controls.Add(AdminButton("Toggle admin", () => _ = ToggleAdminUserAdminAsync(), true));
        buttons.Controls.Add(AdminButton("Rename…", () => _ = RenameAdminUserAsync(), true));

        box.Controls.Add(_adminUsers);
        box.Controls.Add(buttons);
        return box;
    }

    private Control CreateTasksBox()
    {
        var box = new GroupBox { Text = "Scheduled tasks", Dock = DockStyle.Fill };

        _adminTasks.View = View.Details;
        _adminTasks.FullRowSelect = true;
        _adminTasks.GridLines = true;
        _adminTasks.Dock = DockStyle.Fill;
        _adminTasks.Columns.Add("Name", 320);
        _adminTasks.Columns.Add("Status", 100);
        _adminTasks.Columns.Add("Action", 150);
        _adminTasks.Columns.Add("Run as", 160);
        _adminTasks.Columns.Add("Scope", 80);

        _hideSystemTasks.Text = "Hide system tasks";
        _hideSystemTasks.AutoSize = true;
        _hideSystemTasks.Margin = new Padding(4, 8, 0, 0);
        _hideSystemTasks.CheckedChanged += (_, _) => _ = LoadAdminTasksAsync();

        var buttons = AdminButtonBar();
        buttons.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminTasksAsync()));
        buttons.Controls.Add(AdminButton("Create…", () => _ = CreateAdminTaskAsync(), true));
        buttons.Controls.Add(AdminButton("Delete", () => _ = DeleteAdminTaskAsync(), true));
        buttons.Controls.Add(AdminButton("Enable", () => _ = ChangeTaskAsync(true), true));
        buttons.Controls.Add(AdminButton("Disable", () => _ = ChangeTaskAsync(false), true));
        buttons.Controls.Add(AdminButton("History", () => _ = ShowTaskHistoryAsync()));
        buttons.Controls.Add(_hideSystemTasks);

        box.Controls.Add(_adminTasks);
        box.Controls.Add(buttons);
        return box;
    }

    private Control CreateEventsBox()
    {
        var box = new GroupBox { Text = "Event log", Dock = DockStyle.Fill };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, WrapContents = false };
        _adminEventLog.DropDownStyle = ComboBoxStyle.DropDownList;
        _adminEventLog.Width = 130;
        _adminEventLog.Items.AddRange(new object[] { "System", "Application", "Security" });
        _adminEventLog.SelectedIndex = 0;

        _adminEventCount.Minimum = 10;
        _adminEventCount.Maximum = 500;
        _adminEventCount.Value = 100;
        _adminEventCount.Increment = 10;
        _adminEventCount.Width = 70;

        bar.Controls.Add(new Label { Text = "Log", AutoSize = true, Padding = new Padding(0, 6, 4, 0) });
        bar.Controls.Add(_adminEventLog);
        bar.Controls.Add(new Label { Text = "Entries", AutoSize = true, Padding = new Padding(8, 6, 4, 0) });
        bar.Controls.Add(_adminEventCount);

        _adminRecentErrors.Text = "Errors (24 h)";
        _adminRecentErrors.AutoSize = true;
        _adminRecentErrors.Padding = new Padding(8, 6, 0, 0);
        bar.Controls.Add(_adminRecentErrors);
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminEventsAsync()));
        bar.Controls.Add(AdminButton("Summary", ShowEventsSummary));

        _adminEvents.View = View.Details;
        _adminEvents.FullRowSelect = true;
        _adminEvents.GridLines = true;
        _adminEvents.Dock = DockStyle.Fill;
        _adminEvents.Columns.Add("Time", 130);
        _adminEvents.Columns.Add("Level", 70);
        _adminEvents.Columns.Add("Source", 140);
        _adminEvents.Columns.Add("Message", 620);

        box.Controls.Add(_adminEvents);
        box.Controls.Add(bar);
        return box;
    }

    private TabPage CreateGroupsSubTab()
    {
        var tab = new TabPage("Groups");
        _adminGroups.View = View.Details;
        _adminGroups.FullRowSelect = true;
        _adminGroups.GridLines = true;
        _adminGroups.Dock = DockStyle.Fill;
        _adminGroups.Columns.Add("Name", 150);
        _adminGroups.Columns.Add("Description", 220);
        _adminGroups.Columns.Add("Members", 420);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminGroupsAsync()));
        bar.Controls.Add(AdminButton("Add member…", () => _ = ChangeGroupMemberAsync(true), true));
        bar.Controls.Add(AdminButton("Remove member", () => _ = ChangeGroupMemberAsync(false), true));

        tab.Controls.Add(_adminGroups);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task LoadAdminGroupsAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminGroupsList);
            var list = response.As<LocalGroupListDto>() ?? new LocalGroupListDto(Array.Empty<LocalGroupDto>());
            _adminGroups.BeginUpdate();
            _adminGroups.Items.Clear();
            foreach (var group in list.Groups)
            {
                var item = new ListViewItem(group.Name);
                item.SubItems.Add(group.Description);
                item.SubItems.Add(string.Join(", ", group.Members));
                item.Tag = group;
                _adminGroups.Items.Add(item);
            }

            _adminGroups.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ChangeGroupMemberAsync(bool add)
    {
        if (_adminGroups.SelectedItems.Count == 0 || _adminGroups.SelectedItems[0].Tag is not LocalGroupDto group)
        {
            return;
        }

        var account = PromptForm.Show(
            FindForm(),
            add ? "Add member" : "Remove member",
            $"Account for group {group.Name}:");
        if (string.IsNullOrWhiteSpace(account))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminGroupMember, new { group = group.Name, account = account.Trim(), add }, 30);
            await LoadAdminGroupsAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateDriversSubTab()
    {
        var tab = new TabPage("Drivers");
        _adminDrivers.View = View.Details;
        _adminDrivers.FullRowSelect = true;
        _adminDrivers.GridLines = true;
        _adminDrivers.Dock = DockStyle.Fill;
        _adminDrivers.Columns.Add("Name", 150);
        _adminDrivers.Columns.Add("Display name", 280);
        _adminDrivers.Columns.Add("Start", 80);
        _adminDrivers.Columns.Add("Image path", 340);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminDriversAsync()));
        bar.Controls.Add(AdminButton("Enable", () => _ = SetDriverAsync(true), true));
        bar.Controls.Add(AdminButton("Disable", () => _ = SetDriverAsync(false), true));

        tab.Controls.Add(_adminDrivers);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task SetDriverAsync(bool enabled)
    {
        if (_adminDrivers.SelectedItems.Count == 0 || _adminDrivers.SelectedItems[0].Tag is not DriverDto driver)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminDriverSet, new { name = driver.Name, enabled }, 30);
            await LoadAdminDriversAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task LoadAdminDriversAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminDriversList, timeoutSeconds: 60);
            var list = response.As<DriverListDto>() ?? new DriverListDto(Array.Empty<DriverDto>());
            _adminDrivers.BeginUpdate();
            _adminDrivers.Items.Clear();
            foreach (var driver in list.Drivers)
            {
                var item = new ListViewItem(driver.Name);
                item.SubItems.Add(driver.DisplayName);
                item.SubItems.Add(driver.StartMode);
                item.SubItems.Add(driver.ImagePath);
                item.Tag = driver;
                _adminDrivers.Items.Add(item);
            }

            _adminDrivers.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateFirewallSubTab()
    {
        var tab = new TabPage("Firewall / RDP");
        var panel = new Panel { Dock = DockStyle.Fill };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
        foreach (var (checkBox, text) in new[]
                 {
                     (_adminFwDomain, "Domain"),
                     (_adminFwPrivate, "Private"),
                     (_adminFwPublic, "Public")
                 })
        {
            checkBox.Text = text;
            checkBox.AutoSize = true;
            checkBox.Padding = new Padding(4, 7, 4, 0);
            bar.Controls.Add(checkBox);
        }

        bar.Controls.Add(AdminButton("Apply", () => _ = ApplyFirewallAsync(), true));

        _adminRdp.Text = "RDP enabled";
        _adminRdp.AutoSize = true;
        _adminRdp.Padding = new Padding(14, 7, 4, 0);
        bar.Controls.Add(_adminRdp);
        bar.Controls.Add(AdminButton("Apply RDP", () => _ = ApplyRdpAsync(), true));

        var filterBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        _adminFwFilter.Width = 240;
        _adminFwFilter.PlaceholderText = "Filter rules…";
        _adminFwFilter.TextChanged += (_, _) => RefreshFirewallRules();
        filterBar.Controls.Add(new Label { Text = "Rules", AutoSize = true, Padding = new Padding(0, 6, 4, 0) });
        filterBar.Controls.Add(_adminFwFilter);
        filterBar.Controls.Add(AdminButton("Refresh", () => _ = LoadFirewallAsync()));
        filterBar.Controls.Add(AdminButton("Export", ExportFirewallRules));
        filterBar.Controls.Add(AdminButton("Add rule…", () => _ = CreateFirewallRuleAsync(), true));

        _adminFwRules.View = View.Details;
        _adminFwRules.FullRowSelect = true;
        _adminFwRules.GridLines = true;
        _adminFwRules.Dock = DockStyle.Fill;
        _adminFwRules.Columns.Add("Name", 280);
        _adminFwRules.Columns.Add("Dir", 45);
        _adminFwRules.Columns.Add("Action", 55);
        _adminFwRules.Columns.Add("On", 40);
        _adminFwRules.Columns.Add("Application", 220);
        _adminFwRules.Columns.Add("Ports", 80);
        var ruleMenu = new ContextMenuStrip();
        ruleMenu.Items.Add("Enable rule", null, (_, _) => _ = SetFirewallRuleAsync(true));
        ruleMenu.Items.Add("Disable rule", null, (_, _) => _ = SetFirewallRuleAsync(false));
        _adminFwRules.ContextMenuStrip = ruleMenu;

        panel.Controls.Add(_adminFwRules);
        panel.Controls.Add(filterBar);
        panel.Controls.Add(bar);
        tab.Controls.Add(panel);
        return tab;
    }

    private async Task LoadFirewallAsync()
    {
        try
        {
            var stateResponse = await RequestAsync(Commands.AdminFirewallState);
            if (stateResponse.As<FirewallStateDto>() is { } state)
            {
                _adminFwDomain.Checked = state.Domain;
                _adminFwPrivate.Checked = state.Private;
                _adminFwPublic.Checked = state.Public;
            }

            var rdpResponse = await RequestAsync(Commands.AdminRdpState);
            _adminRdp.Checked = rdpResponse.As<RdpStateDto>()?.Enabled ?? false;

            var rulesResponse = await RequestAsync(Commands.AdminFirewallRules, timeoutSeconds: 60);
            _firewallRules = rulesResponse.As<FirewallRuleListDto>()?.Rules ?? Array.Empty<FirewallRuleDto>();
            RefreshFirewallRules();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SetFirewallRuleAsync(bool enabled)
    {
        if (_adminFwRules.SelectedItems.Count == 0 || _adminFwRules.SelectedItems[0].Tag is not FirewallRuleDto rule)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminFirewallRuleSet, new { name = rule.Name, enabled }, 30);
            await LoadFirewallAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Guided creation of a firewall rule (defaults for the common cases).</summary>
    private async Task CreateFirewallRuleAsync()
    {
        var values = Prompt(
            "Add firewall rule",
            ("Name", "Argus rule"),
            ("Direction (in/out)", "in"),
            ("Action (allow/block)", "allow"),
            ("Protocol (TCP/UDP/any)", "TCP"),
            ("Local ports (empty = any)", ""),
            ("Program (empty = any)", ""));
        if (values is null)
        {
            return;
        }

        if (values[0].Trim().Length == 0)
        {
            MessageBox.Show(FindForm(), "A rule name is required.", "Firewall", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminFirewallRuleCreate, new
            {
                name = values[0],
                direction = values[1],
                action = values[2],
                protocol = values[3],
                localPorts = values[4],
                program = values[5]
            }, 60);
            await LoadFirewallAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ExportFirewallRules()    {
        if (_firewallRules.Length == 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "firewall-rules.csv" };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        var lines = new List<string> { "Name,Direction,Action,Enabled,Application,Ports,Protocol" };
        lines.AddRange(_firewallRules.Select(rule => string.Join(
            ",",
            new[] { rule.Name, rule.Direction, rule.Action, rule.Enabled ? "yes" : "no", rule.Application, rule.LocalPorts, rule.Protocol }
                .Select(value => "\"" + (value ?? "").Replace("\"", "\"\"") + "\""))));
        File.WriteAllLines(dialog.FileName, lines);
    }

    private void RefreshFirewallRules()    {
        var filter = _adminFwFilter.Text.Trim();
        _adminFwRules.BeginUpdate();
        try
        {
            _adminFwRules.Items.Clear();
            foreach (var rule in _firewallRules)
            {
                if (filter.Length > 0
                    && !rule.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !rule.Application.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var item = new ListViewItem(rule.Name);
                item.SubItems.Add(rule.Direction);
                item.SubItems.Add(rule.Action);
                item.SubItems.Add(rule.Enabled ? "on" : "off");
                item.SubItems.Add(rule.Application);
                item.SubItems.Add(rule.LocalPorts);
                item.Tag = rule;
                _adminFwRules.Items.Add(item);
            }
        }
        finally
        {
            _adminFwRules.EndUpdate();
        }
    }

    private async Task ApplyFirewallAsync()
    {
        try
        {
            await RequestAsync(
                Commands.AdminFirewallSet,
                new FirewallSetRequest(_adminFwDomain.Checked, _adminFwPrivate.Checked, _adminFwPublic.Checked),
                30);
            await LoadFirewallAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ApplyRdpAsync()
    {
        try
        {
            await RequestAsync(Commands.AdminRdpSet, new RdpStateDto(_adminRdp.Checked), 30);
            await LoadFirewallAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreatePrintersSubTab()
    {
        var tab = new TabPage("Printers");
        _adminPrinters.View = View.Details;
        _adminPrinters.FullRowSelect = true;
        _adminPrinters.GridLines = true;
        _adminPrinters.Dock = DockStyle.Fill;
        _adminPrinters.Columns.Add("Name", 260);
        _adminPrinters.Columns.Add("Driver", 220);
        _adminPrinters.Columns.Add("Port", 120);
        _adminPrinters.Columns.Add("Share", 140);
        _adminPrinters.Columns.Add("Status", 90);
        _adminPrinters.Columns.Add("Offline", 60);
        _adminPrinters.Columns.Add("Jobs", 50);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminPrintersAsync()));
        bar.Controls.Add(AdminButton("Set default", () => _ = SetDefaultPrinterAsync(), true));
        bar.Controls.Add(AdminButton("Queue…", () => _ = ShowPrintQueueAsync()));
        bar.Controls.Add(AdminButton("Cancel job…", () => _ = CancelPrintJobAsync(), true));

        tab.Controls.Add(_adminPrinters);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task ShowPrintQueueAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminPrintQueue, null, 30);
            var list = response.As<PrintJobListDto>() ?? new PrintJobListDto(Array.Empty<PrintJobDto>());
            using var dialog = new TextListForm(
                "Print queue",
                new[] { "Job", "Document", "Owner", "Pages", "Status" },
                list.Jobs.Select(job => new[] { job.Id.ToString(), job.Document, job.Owner, job.Pages.ToString(), job.Status }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task CancelPrintJobAsync()
    {
        var value = PromptForm.Show(FindForm(), "Cancel print job", "Job ID:");
        if (!int.TryParse(value, out var id))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminPrintCancel, new { id }, 30);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SetDefaultPrinterAsync()
    {
        if (_adminPrinters.SelectedItems.Count == 0 || _adminPrinters.SelectedItems[0].Tag is not PrinterDto printer)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminPrinterDefault, new { name = printer.Name }, 30);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task LoadAdminPrintersAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminPrintersList);
            var list = response.As<PrinterListDto>() ?? new PrinterListDto(Array.Empty<PrinterDto>());
            _adminPrinters.BeginUpdate();
            _adminPrinters.Items.Clear();
            foreach (var printer in list.Printers)
            {
                var item = new ListViewItem(printer.Name);
                item.SubItems.Add(printer.Driver);
                item.SubItems.Add(printer.Port);
                item.Tag = printer;
                item.SubItems.Add(printer.ShareName);
                item.SubItems.Add(printer.Status);
                item.SubItems.Add(printer.Offline ? "yes" : "");
                item.SubItems.Add(printer.Jobs.ToString());
                _adminPrinters.Items.Add(item);
            }

            _adminPrinters.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateDisksSubTab()
    {
        var tab = new TabPage("Disks");
        _adminDisks.View = View.Details;
        _adminDisks.FullRowSelect = true;
        _adminDisks.GridLines = true;
        _adminDisks.Dock = DockStyle.Fill;
        _adminDisks.Columns.Add("Model", 260);
        _adminDisks.Columns.Add("Interface", 90);
        _adminDisks.Columns.Add("Media", 120);
        _adminDisks.Columns.Add("Size", 100);
        _adminDisks.Columns.Add("Status", 90);
        _adminDisks.Columns.Add("Partitions", 80);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminDisksAsync()));
        bar.Controls.Add(AdminButton("Clean temp + recycle bin", () => _ = CleanupAsync(), true));
        bar.Controls.Add(AdminButton("Speed test", () => _ = RunDiskSpeedAsync()));
        bar.Controls.Add(AdminButton("Partitions…", () => _ = ShowPartitionsAsync()));
        bar.Controls.Add(AdminButton("Usage graph", () => _ = ShowDiskUsageGraphAsync()));
        bar.Controls.Add(AdminButton("SMART…", () => _ = ShowSmartAsync()));
        bar.Controls.Add(AdminButton("Volumes…", () => _ = ShowVolumesAsync()));
        bar.Controls.Add(AdminButton("Assign letter…", () => _ = AssignLetterAsync(), true));
        bar.Controls.Add(AdminButton("Pagefile…", () => _ = ShowPageFileAsync()));
        bar.Controls.Add(AdminButton("Set pagefile…", () => _ = SetPageFileAsync(), true));
        bar.Controls.Add(AdminButton("Restore point…", () => _ = CreateRestorePointAsync(), true));
        bar.Controls.Add(AdminButton("Restore points…", () => _ = ShowRestorePointsAsync()));
        bar.Controls.Add(AdminButton("Optimize volume…", () => _ = OptimizeVolumeAsync(), true));
        bar.Controls.Add(AdminButton("Schedule optimize…", () => _ = ScheduleOptimizeAsync(), true));

        tab.Controls.Add(_adminDisks);
        tab.Controls.Add(bar);
        return tab;
    }

    /// <summary>Analyzes or optimizes one volume with defrag.exe (TRIM on SSDs, defrag on HDDs).</summary>
    private async Task OptimizeVolumeAsync()
    {
        var drive = PromptForm.Show(FindForm(), "Optimize volume", "Drive letter (e.g. C):", "C");
        if (string.IsNullOrWhiteSpace(drive))
        {
            return;
        }

        var letter = drive.Trim().TrimEnd(':').ToUpperInvariant();
        if (letter.Length != 1 || !char.IsLetter(letter[0]))
        {
            MessageBox.Show(FindForm(), "Enter a single drive letter.", "Optimize volume", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var choice = MessageBox.Show(
            FindForm(),
            $"Analyze {letter}: ?\n\nYes = analyze only\nNo = optimize (TRIM/defrag, can take a long time)\nCancel = do nothing",
            "Optimize volume",
            MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Question);
        if (choice == DialogResult.Cancel)
        {
            return;
        }

        if (choice == DialogResult.No
            && MessageBox.Show(
                FindForm(),
                $"Optimize {letter}: now? It can take a long time.",
                "Optimize volume",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        var command = choice == DialogResult.Yes
            ? $"defrag.exe {letter}: /A /V"
            : $"defrag.exe {letter}: /O /U";
        try
        {
            var response = await RequestAsync(Commands.AdminShell, new { command }, 3600);
            var result = response.As<AdminShellResultDto>();
            using var dialog = new TextListForm($"defrag {letter}:", new[] { "Output" }, new[] { new[] { result?.Output ?? "" } });
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Creates a weekly SYSTEM task that runs defrag/TRIM on one volume.</summary>
    private async Task ScheduleOptimizeAsync()
    {
        var drive = PromptForm.Show(FindForm(), "Schedule optimize", "Drive letter (e.g. C):", "C");
        if (string.IsNullOrWhiteSpace(drive))
        {
            return;
        }

        var letter = drive.Trim().TrimEnd(':').ToUpperInvariant();
        if (letter.Length != 1 || !char.IsLetter(letter[0]))
        {
            MessageBox.Show(FindForm(), "Enter a single drive letter.", "Schedule optimize", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var when = PromptForm.Show(FindForm(), "Schedule optimize", "Day and time (e.g. SUN 03:00):", "SUN 03:00");
        if (string.IsNullOrWhiteSpace(when))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminTaskCreate, new
            {
                name = $"Argus-Optimize-{letter}",
                command = $"defrag.exe {letter}: /O",
                schedule = "WEEKLY",
                time = when.Trim(),
                runAsSystem = true
            }, 60);
            MessageBox.Show(
                FindForm(),
                $"Weekly optimize of {letter}: scheduled ({when.Trim()}, as SYSTEM).",
                "Schedule optimize",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            await LoadAdminTasksAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task LoadAdminDisksAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminDisksList, timeoutSeconds: 60);
            var list = response.As<DiskListDto>() ?? new DiskListDto(Array.Empty<DiskDto>());
            _adminDisks.BeginUpdate();
            _adminDisks.Items.Clear();
            foreach (var disk in list.Disks)
            {
                var item = new ListViewItem(disk.Model);
                item.SubItems.Add(disk.InterfaceType);
                item.SubItems.Add(disk.MediaType);
                item.SubItems.Add(FormatSize(disk.SizeBytes));
                item.SubItems.Add(disk.Status);
                item.SubItems.Add(disk.Partitions.ToString());
                _adminDisks.Items.Add(item);
            }

            _adminDisks.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateDevicesSubTab()
    {
        var tab = new TabPage("Devices");
        _adminDevices.View = View.Details;
        _adminDevices.FullRowSelect = true;
        _adminDevices.GridLines = true;
        _adminDevices.Dock = DockStyle.Fill;
        _adminDevices.Columns.Add("Name", 260);
        _adminDevices.Columns.Add("Manufacturer", 180);
        _adminDevices.Columns.Add("Status", 80);
        _adminDevices.Columns.Add("Class", 110);
        _adminDevices.Columns.Add("Device ID", 320);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        _adminDeviceFilter.Width = 240;
        _adminDeviceFilter.PlaceholderText = "Filter devices…";
        _adminDeviceFilter.TextChanged += (_, _) => RefreshDevices();
        bar.Controls.Add(_adminDeviceFilter);
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminDevicesAsync()));

        tab.Controls.Add(_adminDevices);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task CleanupAsync()
    {
        if (MessageBox.Show(
                FindForm(),
                "Delete temp files and empty the recycle bin on the target?\n\nThis cannot be undone.",
                "Cleanup",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminCleanup, null, 120);
            var result = response.As<CleanupResultDto>();
            MessageBox.Show(
                FindForm(),
                $"{result?.FilesDeleted} file(s) deleted - {FormatSize(result?.BytesFreed ?? 0)} freed.",
                "Cleanup",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowPageFileAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminPageFileList, null, 30);
            var list = response.As<PageFileListDto>() ?? new PageFileListDto(Array.Empty<PageFileDto>());
            using var dialog = new TextListForm(
                "Pagefile",
                new[] { "Path", "Initial (MB)", "Max (MB)" },
                list.Entries.Select(entry => new[] { entry.Path, entry.InitialMb.ToString(), entry.MaxMb.ToString() }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SetPageFileAsync()
    {
        var path = PromptForm.Show(FindForm(), "Pagefile", @"Pagefile path (e.g. C:\pagefile.sys):", @"C:\pagefile.sys");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var initial = PromptForm.Show(FindForm(), "Pagefile", "Initial size (MB):", "4096");
        var max = PromptForm.Show(FindForm(), "Pagefile", "Maximum size (MB):", "8192");
        if (!long.TryParse(initial, out var initialMb) || !long.TryParse(max, out var maxMb))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminPageFileSet, new { path, initialMb, maxMb }, 60);
            MessageBox.Show(FindForm(), "Pagefile updated (a restart is needed).", "Pagefile", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowRestorePointsAsync()
    {
        try
        {
            var response = await RequestAsync(
                Commands.AdminShell,
                new { command = "Get-ComputerRestorePoint | Select-Object SequenceNumber, CreationTime, Description | ConvertTo-Csv -NoTypeInformation" },
                120);
            var result = response.As<AdminShellResultDto>();
            var rows = (result?.Output ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1)
                .Select(line => line.Trim().Trim('"').Split("\",\""))
                .ToArray();
            using var dialog = new TextListForm("Restore points", new[] { "Sequence", "Creation time", "Description" }, rows);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task CreateRestorePointAsync()
    {
        var description = PromptForm.Show(FindForm(), "Create restore point", "Description:", "Argus checkpoint");
        if (description is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminRestorePoint, new { description }, 300);
            var result = response.As<AdminShellResultDto>();
            MessageBox.Show(FindForm(), result?.Output ?? "", "Restore point", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowDiskUsageGraphAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.FileDrives, null, 30);
            var drives = response.As<DriveListDto>()?.Drives ?? Array.Empty<DriveInfoDto>();
            using var dialog = new DiskUsageForm(drives);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowVolumesAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminVolumesList, timeoutSeconds: 60);
            var list = response.As<VolumeListDto>() ?? new VolumeListDto(Array.Empty<VolumeDto>());
            using var dialog = new TextListForm(
                "Volumes",
                new[] { "Volume", "Mount points" },
                list.Volumes.Select(volume => new[]
                {
                    volume.VolumePath,
                    string.Join(" ", volume.MountPoints)
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task AssignLetterAsync()
    {
        var volume = PromptForm.Show(FindForm(), "Assign a drive letter", @"Volume path (\?\Volume{...}\):");
        if (string.IsNullOrWhiteSpace(volume))
        {
            return;
        }

        var letter = PromptForm.Show(FindForm(), "Assign a drive letter", "Letter (A-Z):", "");
        if (string.IsNullOrWhiteSpace(letter))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminVolumeAssign, new { volumePath = volume.Trim(), letter = letter.Trim() }, 30);
            MessageBox.Show(FindForm(), "Drive letter assigned.", "Volumes", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private sealed record SmartHistoryEntry(string Time, string Instance, bool PredictFailure, int Reason);

    /// <summary>One line per SMART sample, kept next to the dashboard for trend review.</summary>
    private string SmartHistoryPath => Path.Combine(
        AppContext.BaseDirectory,
        "smart-history-"
        + string.Concat((_connection.Hello?.Name ?? "agent").Select(character => char.IsLetterOrDigit(character) ? character : '-'))
        + ".jsonl");

    private async Task ShowSmartAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminSmartList, timeoutSeconds: 60);
            var list = response.As<SmartListDto>() ?? new SmartListDto(Array.Empty<SmartDto>());

            // History first: the delta compares the current sample with the last recorded one.
            var history = LoadSmartHistory();
            var previous = history
                .GroupBy(entry => entry.Instance, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
            var rows = new List<string[]>();
            foreach (var entry in list.Entries)
            {
                var delta = previous.TryGetValue(entry.Instance, out var last)
                    ? (last.PredictFailure != entry.PredictFailure || last.Reason != entry.Reason ? "changed" : "")
                    : "first sample";
                rows.Add(new[]
                {
                    DateTime.Now.ToString("g"),
                    entry.Instance,
                    entry.PredictFailure ? "YES" : "no",
                    entry.Reason.ToString(),
                    delta
                });
            }

            foreach (var entry in history.AsEnumerable().Reverse().Take(200))
            {
                rows.Add(new[] { entry.Time, entry.Instance, entry.PredictFailure ? "YES" : "no", entry.Reason.ToString(), "" });
            }

            SaveSmartHistory(history, list.Entries);
            using var dialog = new TextListForm(
                "SMART status and history",
                new[] { "When", "Disk", "Predict failure", "Reason", "Delta" },
                rows.ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private List<SmartHistoryEntry> LoadSmartHistory()
    {
        var entries = new List<SmartHistoryEntry>();
        try
        {
            if (!File.Exists(SmartHistoryPath))
            {
                return entries;
            }

            foreach (var line in File.ReadLines(SmartHistoryPath))
            {
                try
                {
                    if (System.Text.Json.JsonSerializer.Deserialize<SmartHistoryEntry>(line) is { } entry)
                    {
                        entries.Add(entry);
                    }
                }
                catch
                {
                    // Skip a malformed line.
                }
            }
        }
        catch
        {
            // History is best effort.
        }

        return entries;
    }

    private void SaveSmartHistory(List<SmartHistoryEntry> history, SmartDto[] current)
    {
        try
        {
            var now = DateTime.Now.ToString("g");
            var lines = history
                .Concat(current.Select(entry => new SmartHistoryEntry(now, entry.Instance, entry.PredictFailure, entry.Reason)))
                .TakeLast(2000)
                .Select(entry => System.Text.Json.JsonSerializer.Serialize(entry));
            File.WriteAllLines(SmartHistoryPath, lines);
        }
        catch
        {
            // History is best effort.
        }
    }

    private async Task ShowPartitionsAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminPartitionsList, timeoutSeconds: 60);
            var list = response.As<PartitionListDto>() ?? new PartitionListDto(Array.Empty<PartitionDto>());
            using var dialog = new TextListForm(
                "Partitions",
                new[] { "Device", "Disk", "Index", "Size", "Type" },
                list.Partitions.Select(partition => new[]
                {
                    partition.DeviceId,
                    partition.DiskIndex.ToString(),
                    partition.Index.ToString(),
                    FormatSize(partition.SizeBytes),
                    partition.Type
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RunDiskSpeedAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminDiskSpeed, null, 180);
            var result = response.As<DiskSpeedDto>();
            MessageBox.Show(
                FindForm(),
                $"Write : {result?.WriteMbps} MB/s{Environment.NewLine}Read  : {result?.ReadMbps} MB/s{Environment.NewLine}Size  : {FormatSize(result?.Bytes ?? 0)}",
                "Disk speed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task LoadAdminDevicesAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminDevicesList, timeoutSeconds: 60);
            _deviceEntries = response.As<PnPDeviceListDto>()?.Devices ?? Array.Empty<PnPDeviceDto>();
            RefreshDevices();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void RefreshDevices()
    {
        var filter = _adminDeviceFilter.Text.Trim();
        _adminDevices.BeginUpdate();
        try
        {
            _adminDevices.Items.Clear();
            foreach (var device in _deviceEntries)
            {
                if (filter.Length > 0
                    && !device.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !device.Manufacturer.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !device.Class.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var item = new ListViewItem(device.Name);
                item.SubItems.Add(device.Manufacturer);
                item.SubItems.Add(device.Status);
                item.SubItems.Add(device.Class);
                item.SubItems.Add(device.DeviceId);
                _adminDevices.Items.Add(item);
            }
        }
        finally
        {
            _adminDevices.EndUpdate();
        }
    }

    private TabPage CreateWslSubTab()
    {
        var tab = new TabPage("WSL");
        _adminWslOutput.Multiline = true;
        _adminWslOutput.ReadOnly = true;
        _adminWslOutput.ScrollBars = ScrollBars.Both;
        _adminWslOutput.WordWrap = false;
        _adminWslOutput.Dock = DockStyle.Fill;
        _adminWslOutput.Font = new Font("Consolas", 9f);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        bar.Controls.Add(AdminButton("List distros", () => _ = LoadWslAsync()));
        bar.Controls.Add(AdminButton("Shutdown WSL", () => _ = ShutdownWslAsync(), true));

        tab.Controls.Add(_adminWslOutput);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task LoadWslAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminWslList, timeoutSeconds: 60);
            var result = response.As<AdminShellResultDto>();
            _adminWslOutput.Text = (result?.Output ?? "") + Environment.NewLine + Environment.NewLine + $"[exit code {result?.ExitCode}]";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShutdownWslAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminWslShutdown, timeoutSeconds: 60);
            var result = response.As<AdminShellResultDto>();
            _adminWslOutput.Text = "wsl --shutdown" + Environment.NewLine + (result?.Output ?? "") + Environment.NewLine + $"[exit code {result?.ExitCode}]";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateUpdatesSubTab()
    {
        var tab = new TabPage("Updates");
        _adminUpdates.View = View.Details;
        _adminUpdates.FullRowSelect = true;
        _adminUpdates.GridLines = true;
        _adminUpdates.Dock = DockStyle.Fill;
        _adminUpdates.Columns.Add("Title", 480);
        _adminUpdates.Columns.Add("Size", 90);
        _adminUpdates.Columns.Add("Downloaded", 80);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Search updates", () => _ = LoadWindowsUpdatesAsync()));
        bar.Controls.Add(AdminButton("Installed updates", () => _ = LoadUpdateHistoryAsync()));
        bar.Controls.Add(AdminButton("sfc /scannow", () => _ = RunMaintenanceAsync("sfc /scannow", 3600), true));
        bar.Controls.Add(AdminButton("DISM scan", () => _ = RunMaintenanceAsync("DISM /Online /Cleanup-Image /ScanHealth", 3600), true));
        bar.Controls.Add(new Label
        {
            Text = "The search may take a minute.",
            AutoSize = true,
            Padding = new Padding(8, 7, 0, 0),
            Tag = "muted"
        });

        tab.Controls.Add(_adminUpdates);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task LoadWindowsUpdatesAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminUpdatesList, timeoutSeconds: 300);
            var list = response.As<UpdateListDto>() ?? new UpdateListDto(Array.Empty<UpdateDto>());
            _adminUpdates.BeginUpdate();
            _adminUpdates.Items.Clear();
            foreach (var update in list.Updates)
            {
                var item = new ListViewItem(update.Title);
                item.SubItems.Add(FormatSize(update.SizeBytes));
                item.SubItems.Add(update.Downloaded ? "yes" : "no");
                _adminUpdates.Items.Add(item);
            }

            _adminUpdates.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateJobsSubTab()
    {
        var tab = new TabPage("Jobs");
        _adminJobs.View = View.Details;
        _adminJobs.FullRowSelect = true;
        _adminJobs.GridLines = true;
        _adminJobs.Dock = DockStyle.Fill;
        _adminJobs.Columns.Add("Id", 45);
        _adminJobs.Columns.Add("PID", 70);
        _adminJobs.Columns.Add("Running", 60);
        _adminJobs.Columns.Add("Command", 480);

        _adminJobOutput.Multiline = true;
        _adminJobOutput.ReadOnly = true;
        _adminJobOutput.ScrollBars = ScrollBars.Both;
        _adminJobOutput.WordWrap = false;
        _adminJobOutput.Dock = DockStyle.Bottom;
        _adminJobOutput.Height = 150;
        _adminJobOutput.Font = new Font("Consolas", 9f);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Start…", () => _ = StartJobAsync()));
        bar.Controls.Add(AdminButton("Output", () => _ = ShowJobOutputAsync()));
        bar.Controls.Add(AdminButton("Stop", () => _ = StopJobAsync()));
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadJobsAsync()));

        tab.Controls.Add(_adminJobs);
        tab.Controls.Add(_adminJobOutput);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task LoadJobsAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminJobList);
            var list = response.As<JobListDto>() ?? new JobListDto(Array.Empty<JobInfoDto>());
            _adminJobs.BeginUpdate();
            _adminJobs.Items.Clear();
            foreach (var job in list.Jobs)
            {
                var item = new ListViewItem(job.Id.ToString());
                item.SubItems.Add(job.Pid.ToString());
                item.SubItems.Add(job.Running ? "yes" : "no");
                item.SubItems.Add(job.Command);
                item.Tag = job;
                _adminJobs.Items.Add(item);
            }

            _adminJobs.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private JobInfoDto? SelectedJob() =>
        _adminJobs.SelectedItems.Count > 0 ? _adminJobs.SelectedItems[0].Tag as JobInfoDto : null;

    private async Task StartJobAsync()
    {
        var values = Prompt("Start a background job", ("Command", ""), ("Shell (cmd, powershell)", "cmd"));
        if (values is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminJobStart, new { command = values[0], shellType = values[1] }, 30);
            await LoadJobsAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowJobOutputAsync()
    {
        var job = SelectedJob();
        if (job is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminJobOutput, new { id = job.Id }, 30);
            var output = response.As<JobOutputDto>();
            _adminJobOutput.Text = (output?.Output ?? "") + Environment.NewLine + $"[running: {output?.Running}]";
            await LoadJobsAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task StopJobAsync()
    {
        var job = SelectedJob();
        if (job is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminJobStop, new { id = job.Id }, 30);
            await LoadJobsAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateTimelineSubTab()
    {
        var tab = new TabPage("Timeline");
        _adminTimeline.View = View.Details;
        _adminTimeline.FullRowSelect = true;
        _adminTimeline.GridLines = true;
        _adminTimeline.Dock = DockStyle.Fill;
        _adminTimeline.Columns.Add("Time", 140);
        _adminTimeline.Columns.Add("Action", 160);
        _adminTimeline.Columns.Add("Details", 420);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadTimelineAsync()));
        _adminTimelineFilter.Width = 220;
        _adminTimelineFilter.PlaceholderText = "Filter action or details…";
        _adminTimelineFilter.TextChanged += (_, _) => ApplyTimelineFilter();
        bar.Controls.Add(_adminTimelineFilter);

        tab.Controls.Add(_adminTimeline);
        tab.Controls.Add(bar);
        return tab;
    }

    /// <summary>Events about this machine, read from the hash-chained audit log.</summary>
    private async Task LoadTimelineAsync()
    {
        await Task.Yield();
        try
        {
            var name = _connection.Hello?.Name ?? "";
            _timelineEntries.Clear();
            if (name.Length > 0 && File.Exists(AuditLog.FilePath))
            {
                foreach (var line in File.ReadLines(AuditLog.FilePath).Reverse())
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 3 || !parts[2].Contains(name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    DateTimeOffset.TryParse(parts[0], out var time);
                    _timelineEntries.Add(new[] { time.LocalDateTime.ToString("G"), parts[1], parts[2] });
                    if (_timelineEntries.Count >= 500)
                    {
                        break;
                    }
                }
            }

            ApplyTimelineFilter();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ApplyTimelineFilter()
    {
        var filter = _adminTimelineFilter.Text.Trim();
        _adminTimeline.BeginUpdate();
        try
        {
            _adminTimeline.Items.Clear();
            foreach (var entry in _timelineEntries)
            {
                if (filter.Length > 0
                    && !entry.Any(value => value.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var item = new ListViewItem(entry[0]);
                item.SubItems.Add(entry[1]);
                item.SubItems.Add(entry[2]);
                _adminTimeline.Items.Add(item);
            }
        }
        finally
        {
            _adminTimeline.EndUpdate();
        }
    }

    private async Task LoadUpdateHistoryAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminUpdatesHistory, timeoutSeconds: 120);
            var list = response.As<HotFixListDto>() ?? new HotFixListDto(Array.Empty<HotFixDto>());
            using var dialog = new TextListForm(
                "Installed updates",
                new[] { "Hotfix", "Description", "Installed on" },
                list.Updates.Select(update => new[] { update.Id, update.Description, update.InstalledOn }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RunMaintenanceAsync(string command, int timeoutSeconds)
    {
        try
        {
            var response = await RequestAsync(Commands.AdminShell, new { command }, timeoutSeconds);
            var result = response.As<AdminShellResultDto>();
            using var dialog = new TextListForm(
                command,
                new[] { "Output" },
                new[] { new[] { (result?.Output ?? "") + Environment.NewLine + $"[exit code {result?.ExitCode}]" } });
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private TabPage CreateFeaturesSubTab()
    {
        var tab = new TabPage("Features");
        _adminFeatures.View = View.Details;
        _adminFeatures.FullRowSelect = true;
        _adminFeatures.GridLines = true;
        _adminFeatures.Dock = DockStyle.Fill;
        _adminFeatures.Columns.Add("Feature", 420);
        _adminFeatures.Columns.Add("State", 140);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        bar.Controls.Add(AdminButton("List features", () => _ = LoadFeaturesAsync()));
        bar.Controls.Add(AdminButton("Enable", () => _ = SetFeatureAsync(true), true));
        bar.Controls.Add(AdminButton("Disable", () => _ = SetFeatureAsync(false), true));

        tab.Controls.Add(_adminFeatures);
        tab.Controls.Add(bar);
        return tab;
    }

    private async Task LoadFeaturesAsync()
    {
        try
        {
            var response = await RequestAsync(
                Commands.AdminShell,
                new { command = "Get-WindowsOptionalFeature -Online | Select-Object FeatureName, State | ConvertTo-Csv -NoTypeInformation" },
                300);
            var result = response.As<AdminShellResultDto>();
            _adminFeatures.BeginUpdate();
            _adminFeatures.Items.Clear();
            foreach (var line in (result?.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                var parts = line.Trim().Trim('"').Split("\",\"");
                if (parts.Length < 2)
                {
                    continue;
                }

                var item = new ListViewItem(parts[0].Trim('"'));
                item.SubItems.Add(parts[1].Trim('"'));
                _adminFeatures.Items.Add(item);
            }

            _adminFeatures.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SetFeatureAsync(bool enable)
    {
        if (_adminFeatures.SelectedItems.Count == 0)
        {
            return;
        }

        var name = _adminFeatures.SelectedItems[0].Text;
        var verb = enable ? "Enable" : "Disable";
        if (MessageBox.Show(
                FindForm(),
                $"{verb} the Windows feature '{name}'? It can take several minutes.",
                "Windows feature",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(
                Commands.AdminShell,
                new { command = $"{verb}-WindowsOptionalFeature -Online -FeatureName '{name}' -NoRestart" },
                1800);
            var result = response.As<AdminShellResultDto>();
            MessageBox.Show(FindForm(), result?.Output ?? "", "Windows feature", MessageBoxButtons.OK, MessageBoxIcon.Information);
            await LoadFeaturesAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private static FlowLayoutPanel AdminButtonBar() => new()
    {
        Dock = DockStyle.Right,
        Width = 116,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false
    };

    private Button AdminButton(string text, Action action, bool requiresElevation = false)
    {
        var button = new Button { Text = text, Width = 108, Enabled = !requiresElevation || AdminElevated };
        button.Click += (_, _) => action();
        return button;
    }

    // ---------------------------------------------------------------- users

    private async Task LoadAdminUsersAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminUsersList);
            var list = response.As<LocalUserListDto>() ?? new LocalUserListDto(Array.Empty<LocalUserDto>());
            _adminUsers.BeginUpdate();
            _adminUsers.Items.Clear();
            foreach (var user in list.Users)
            {
                var item = new ListViewItem(user.Name);
                item.SubItems.Add(user.IsAdmin ? "yes" : "");
                item.SubItems.Add(user.Enabled ? "yes" : "no");
                item.SubItems.Add(user.FullName);
                item.SubItems.Add(user.Description);
                item.Tag = user;
                _adminUsers.Items.Add(item);
            }

            _adminUsers.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private LocalUserDto? SelectedAdminUser() =>
        _adminUsers.SelectedItems.Count > 0 ? _adminUsers.SelectedItems[0].Tag as LocalUserDto : null;

    private async Task CreateAdminUserAsync()
    {
        var values = Prompt("Create local user", ("Name", ""), ("Password", ""));
        if (values is null)
        {
            return;
        }

        await RunAdminActionAsync(Commands.AdminUserCreate, new { name = values[0], password = values[1] }, LoadAdminUsersAsync);
    }

    private async Task DeleteAdminUserAsync()
    {
        var user = SelectedAdminUser();
        if (user is null || MessageBox.Show(FindForm(), $"Delete local user {user.Name}?", "Delete user", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        await RunAdminActionAsync(Commands.AdminUserDelete, new { name = user.Name }, LoadAdminUsersAsync);
    }

    private async Task ToggleAdminUserActiveAsync()
    {
        var user = SelectedAdminUser();
        if (user is not null)
        {
            await RunAdminActionAsync(Commands.AdminUserActive, new { name = user.Name, active = !user.Enabled }, LoadAdminUsersAsync);
        }
    }

    private async Task ChangeAdminUserPasswordAsync()
    {
        var user = SelectedAdminUser();
        if (user is null)
        {
            return;
        }

        var values = Prompt($"Password for {user.Name}", ("Password", ""));
        if (values is not null)
        {
            await RunAdminActionAsync(Commands.AdminUserPassword, new { name = user.Name, password = values[0] }, LoadAdminUsersAsync);
        }
    }

    private async Task RenameAdminUserAsync()
    {
        var user = SelectedAdminUser();
        if (user is null)
        {
            return;
        }

        var newName = PromptForm.Show(FindForm(), "Rename user", "New name:", user.Name);
        if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == user.Name)
        {
            return;
        }

        await RunAdminActionAsync(Commands.AdminUserRename, new { name = user.Name, newName = newName.Trim() }, LoadAdminUsersAsync);
    }

    private async Task ToggleAdminUserAdminAsync()
    {
        var user = SelectedAdminUser();
        if (user is not null)
        {
            await RunAdminActionAsync(Commands.AdminUserAdmin, new { name = user.Name, isAdmin = !user.IsAdmin }, LoadAdminUsersAsync);
        }
    }

    // ---------------------------------------------------------------- tasks

    private async Task LoadAdminTasksAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminTasksList);
            var list = response.As<ScheduledTaskListDto>() ?? new ScheduledTaskListDto(Array.Empty<ScheduledTaskDto>());
            _adminTasks.BeginUpdate();
            _adminTasks.Items.Clear();
            foreach (var task in list.Tasks)
            {
                if (_hideSystemTasks.Checked && task.Name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var item = new ListViewItem(task.Name);
                item.SubItems.Add(task.Status);
                item.SubItems.Add(task.Action);
                item.SubItems.Add(task.RunAs);
                item.SubItems.Add(task.Scope);
                item.Tag = task;
                _adminTasks.Items.Add(item);
            }

            _adminTasks.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task CreateAdminTaskAsync()
    {
        var values = Prompt(
            "Create scheduled task",
            ("Name", ""),
            ("Command", ""),
            ("Schedule (ONCE, DAILY, WEEKLY, ONLOGON, ONSTART)", "ONLOGON"),
            ("Time (HH:mm) or 'DAY HH:mm' for WEEKLY", "09:00"),
            ("Run as SYSTEM (yes/no)", "no"));
        if (values is not null)
        {
            await RunAdminActionAsync(
                Commands.AdminTaskCreate,
                new
                {
                    name = values[0],
                    command = values[1],
                    schedule = values[2],
                    time = values[3],
                    runAsSystem = values[4].Trim().Equals("yes", StringComparison.OrdinalIgnoreCase)
                },
                LoadAdminTasksAsync);
        }
    }

    private async Task ShowTaskHistoryAsync()
    {
        if (_adminTasks.SelectedItems.Count == 0 || _adminTasks.SelectedItems[0].Tag is not ScheduledTaskDto task)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(
                Commands.AdminShell,
                new { command = $"schtasks /query /tn \"{task.Name}\" /v /fo LIST" },
                60);
            var result = response.As<AdminShellResultDto>();
            using var dialog = new TextListForm(task.Name, new[] { "Output" }, new[] { new[] { result?.Output ?? "" } });
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ChangeTaskAsync(bool enabled)    {
        if (_adminTasks.SelectedItems.Count == 0 || _adminTasks.SelectedItems[0].Tag is not ScheduledTaskDto task)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminTaskChange, new { name = task.Name, enabled }, 30);
            await LoadAdminTasksAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task DeleteAdminTaskAsync()    {
        if (_adminTasks.SelectedItems.Count == 0 || _adminTasks.SelectedItems[0].Tag is not ScheduledTaskDto task)
        {
            return;
        }

        if (MessageBox.Show(FindForm(), $"Delete scheduled task {task.Name}?", "Delete task", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        await RunAdminActionAsync(Commands.AdminTaskDelete, new { name = task.Name }, LoadAdminTasksAsync);
    }

    // ---------------------------------------------------------------- events

    /// <summary>Counts the displayed events by level and by source (a quick triage view).</summary>
    private void ShowEventsSummary()
    {
        var entries = _adminEvents.Items.Cast<ListViewItem>().ToArray();
        if (entries.Length == 0)
        {
            return;
        }

        var byLevel = entries
            .GroupBy(item => item.SubItems[1].Text.Length == 0 ? "?" : item.SubItems[1].Text)
            .OrderByDescending(group => group.Count())
            .Select(group => new[] { "Level: " + group.Key, group.Count().ToString(), "" });
        var bySource = entries
            .GroupBy(item => item.SubItems[2].Text.Length == 0 ? "?" : item.SubItems[2].Text)
            .OrderByDescending(group => group.Count())
            .Take(20)
            .Select(group => new[] { "Source: " + group.Key, group.Count().ToString(), "" });
        using var dialog = new TextListForm(
            $"Event summary - {entries.Length} entrie(s)",
            new[] { "Group", "Count", "" },
            byLevel
                .Concat(new[] { new[] { "--- top sources ---", "", "" } })
                .Concat(bySource)
                .ToArray());
        dialog.ShowDialog(FindForm());
    }

    private async Task LoadAdminEventsAsync()
    {
        try
        {
            var response = await RequestAsync(
                Commands.AdminEventsList,
                new { log = _adminEventLog.SelectedItem?.ToString() ?? "System", count = (int)_adminEventCount.Value, recentErrors = _adminRecentErrors.Checked },
                60);
            var log = response.As<EventLogDto>() ?? new EventLogDto("", Array.Empty<EventLogEntryDto>());
            _adminEvents.BeginUpdate();
            _adminEvents.Items.Clear();
            foreach (var entry in log.Entries)
            {
                var item = new ListViewItem(entry.Time);
                item.SubItems.Add(entry.Level);
                item.SubItems.Add(entry.Source);
                item.SubItems.Add(entry.Message.Replace("\r", " ").Replace("\n", " "));
                _adminEvents.Items.Add(item);
            }

            _adminEvents.EndUpdate();        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    // ---------------------------------------------------------------- diagnostics

    private TabPage CreateDiagnosticsSubTab()
    {
        var tab = new TabPage("Diagnostics");
        var inner = new TabControl { Dock = DockStyle.Fill };
        inner.TabPages.Add(CreateDiagnosticPage(
            "Battery",
            new[] { ("Field", 220), ("Value", 560) },
            LoadBatteryAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Pending reboot",
            new[] { ("Check", 320), ("Pending", 440) },
            LoadPendingRebootAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Crashes",
            new[] { ("Time", 150), ("Event", 70), ("Source", 200), ("Details", 520) },
            LoadCrashesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Fonts",
            new[] { ("Font", 330), ("File", 500) },
            LoadFontsAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Associations",
            new[] { ("Extension", 110), ("ProgId", 260), ("Open command", 640) },
            LoadAssociationsAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Certificates",
            new[] { ("Store", 120), ("Subject", 380), ("Expires", 90), ("Key", 50), ("Thumbprint", 260) },
            LoadCertificatesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "SMB",
            new[] { ("Type", 90), ("Name", 260), ("Detail", 620) },
            LoadSmbAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "NFS shares",
            new[] { ("Name", 260), ("Path", 420), ("Permission", 120) },
            LoadNfsSharesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Antivirus",
            new[] { ("Product", 260), ("State", 260), ("Executable", 400) },
            LoadAntivirusAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Memory",
            new[] { ("Slot", 160), ("Capacity", 110), ("Speed", 90), ("Manufacturer", 160), ("Part number", 220) },
            LoadMemoryAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Process I/O",
            new[] { ("Pid", 70), ("Process", 220), ("Read", 110), ("Write", 110), ("Read ops", 110), ("Write ops", 110) },
            LoadProcessIoAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "End of life",
            new[] { ("Component", 150), ("Version", 480), ("Status", 300) },
            LoadEolAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Storage",
            new[] { ("Type", 80), ("Name", 320), ("Detail", 600) },
            LoadStorageAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Cleanup",
            new[] { ("Path", 480), ("Size", 130), ("Exists", 80) },
            LoadCleanupAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Summary",
            new[] { ("Field", 220), ("Value", 620) },
            LoadSummaryAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Environment",
            new[] { ("Variable", 220), ("Machine", 300), ("User", 300), ("State", 120) },
            LoadEnvironmentDiffAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "USB devices",
            new[] { ("Device", 340), ("Status", 100), ("Device id", 480) },
            LoadUsbDevicesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Power",
            new[] { ("Profile", 460), ("Active", 90) },
            LoadPowerProfilesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Secure Boot / TPM",
            new[] { ("Field", 220), ("Value", 620) },
            LoadSecureBootAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "BitLocker",
            new[] { ("Drive", 80), ("Status", 230), ("Protection", 110), ("Method", 200) },
            LoadBitLockerAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Hardware errors",
            new[] { ("Time", 150), ("Event", 70), ("Source", 200), ("Details", 520) },
            LoadHardwareErrorsAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Third-party services",
            new[] { ("Service", 200), ("Display name", 250), ("State", 90), ("Account", 150), ("Path", 400) },
            LoadThirdPartyServicesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Activation",
            new[] { ("Product", 520), ("Status", 150), ("Key", 90), ("Grace", 100) },
            LoadActivationAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Recent software",
            new[] { ("Name", 320), ("Version", 110), ("Publisher", 220), ("Install date", 120) },
            LoadRecentSoftwareAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Driver signatures",
            new[] { ("Driver", 320), ("Signature", 180), ("Path", 420) },
            LoadDriverSignaturesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Session resources",
            new[] { ("Session", 80), ("Memory", 140), ("CPU time", 140) },
            LoadSessionResourcesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "WSL / NFS shares",
            new[] { ("Type", 80), ("Name", 260), ("Path", 560) },
            LoadWslNfsSharesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "Driver updates",
            new[] { ("Title", 420), ("Manufacturer", 200), ("Date", 140) },
            LoadDriverUpdatesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "SMART attributes",
            new[] { ("Disk", 360), ("Id", 60), ("Attribute", 200), ("Value", 70), ("Raw", 120) },
            LoadSmartAttributesAsync));
        inner.TabPages.Add(CreateDiagnosticPage(
            "NTFS quotas",
            new[] { ("Quota output (fsutil)", 900) },
            LoadNtfsQuotasAsync));
        tab.Controls.Add(inner);
        return tab;
    }

    /// <summary>One read-only diagnostics page: a grid, a Refresh button and a lazy first load.</summary>
    private TabPage CreateDiagnosticPage(string title, (string Header, int Width)[] columns, Func<ListView, Task> loader)
    {
        var page = new TabPage(title);
        var list = new ListView { View = View.Details, FullRowSelect = true, GridLines = true, Dock = DockStyle.Fill };
        foreach (var (header, width) in columns)
        {
            list.Columns.Add(header, width);
        }

        EnableListViewSorting(list);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
        var refresh = new Button { Text = "Refresh", Width = 90 };
        var export = new Button { Text = "Export…", Width = 80 };
        var copy = new Button { Text = "Copy", Width = 60 };
        var filter = new TextBox { Width = 140, PlaceholderText = "Filter…", Margin = new Padding(8, 4, 0, 0) };
        var progress = new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 120, Height = 20, Visible = false, Margin = new Padding(8, 5, 0, 0) };
        export.Click += (_, _) => ExportListView(list);
        copy.Click += (_, _) => CopyListView(list);
        bar.Controls.Add(refresh);
        bar.Controls.Add(export);
        bar.Controls.Add(copy);
        bar.Controls.Add(filter);
        bar.Controls.Add(progress);
        page.Controls.Add(list);
        page.Controls.Add(bar);

        // The grid has no per-row visibility: keep the full set and re-add the matches.
        var snapshot = Array.Empty<ListViewItem>();
        void ApplyFilter()
        {
            var text = filter.Text.Trim();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var item in snapshot)
                {
                    if (text.Length == 0
                        || item.SubItems.Cast<ListViewItem.ListViewSubItem>()
                            .Any(subItem => subItem.Text.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    {
                        list.Items.Add(item);
                    }
                }
            }
            finally
            {
                list.EndUpdate();
            }
        }

        filter.TextChanged += (_, _) => ApplyFilter();

        var loading = false;
        var loaded = false;
        async Task LoadAsync()
        {
            if (loading)
            {
                return;
            }

            loading = true;
            refresh.Enabled = false;
            export.Enabled = false;
            copy.Enabled = false;
            progress.Visible = true;
            try
            {
                await loader(list);
                snapshot = list.Items.Cast<ListViewItem>().ToArray();
                ApplyFilter();
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
            finally
            {
                loading = false;
                refresh.Enabled = true;
                export.Enabled = true;
                copy.Enabled = true;
                progress.Visible = false;
            }
        }

        refresh.Click += async (_, _) => await LoadAsync();
        page.Enter += async (_, _) =>
        {
            if (loaded)
            {
                return;
            }

            loaded = true;
            await LoadAsync();
        };
        return page;
    }

    /// <summary>Click a column header to sort the rows (numeric values sort as numbers).</summary>
    private static void EnableListViewSorting(ListView list)
    {
        var sortedColumn = -1;
        var ascending = true;
        list.ColumnClick += (_, eventArgs) =>
        {
            if (eventArgs.Column == sortedColumn)
            {
                ascending = !ascending;
            }
            else
            {
                sortedColumn = eventArgs.Column;
                ascending = true;
            }

            var items = list.Items.Cast<ListViewItem>().ToList();
            items.Sort((left, right) =>
            {
                var leftText = left.SubItems.Count > sortedColumn ? left.SubItems[sortedColumn].Text : "";
                var rightText = right.SubItems.Count > sortedColumn ? right.SubItems[sortedColumn].Text : "";
                var result = long.TryParse(leftText, out var leftNumber) && long.TryParse(rightText, out var rightNumber)
                    ? leftNumber.CompareTo(rightNumber)
                    : string.Compare(leftText, rightText, StringComparison.OrdinalIgnoreCase);
                return ascending ? result : -result;
            });
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(items.ToArray());
            list.EndUpdate();
        };
    }

    /// <summary>Saves the grid as CSV or JSON (chosen by the file extension).</summary>
    private static void ExportListView(ListView list)
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV|*.csv|JSON|*.json",
            FileName = "export.csv"
        };
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        var headers = list.Columns.Cast<ColumnHeader>().Select(column => column.Text).ToArray();
        string Row(ListViewItem item, int index) => index < item.SubItems.Count ? item.SubItems[index].Text : "";
        try
        {
            if (Path.GetExtension(dialog.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                var rows = list.Items.Cast<ListViewItem>()
                    .Select(item => headers.Select((header, index) => (header, value: Row(item, index)))
                        .ToDictionary(pair => pair.header, pair => pair.value))
                    .ToArray();
                File.WriteAllText(dialog.FileName, System.Text.Json.JsonSerializer.Serialize(
                    rows,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                var builder = new StringBuilder();
                builder.AppendLine(string.Join(",", headers.Select(EscapeCsv)));
                foreach (ListViewItem item in list.Items)
                {
                    builder.AppendLine(string.Join(",", headers.Select((_, index) => EscapeCsv(Row(item, index)))));
                }

                File.WriteAllText(dialog.FileName, builder.ToString());
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string EscapeCsv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? '"' + value.Replace("\"", "\"\"") + '"'
            : value;

    /// <summary>Copies the grid as tab-separated text.</summary>
    private static void CopyListView(ListView list)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Join("\t", list.Columns.Cast<ColumnHeader>().Select(column => column.Text)));
        foreach (ListViewItem item in list.Items)
        {
            builder.AppendLine(string.Join("\t", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(sub => sub.Text)));
        }

        try
        {
            ClipboardHelper.SetText(builder.ToString());
        }
        catch
        {
            // Another application holds the clipboard.
        }
    }

    private async Task LoadBatteryAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminBattery);
        var battery = response.As<BatteryListDto>() ?? throw new InvalidDataException("Invalid battery info");
        list.BeginUpdate();
        list.Items.Clear();

        void AddRow(string name, string value, bool bold = false)
        {
            var item = new ListViewItem(name)
            {
                Font = new Font(list.Font, bold ? FontStyle.Bold : FontStyle.Regular)
            };
            item.SubItems.Add(value);
            list.Items.Add(item);
        }

        AddRow(
            "AC line",
            battery.AcOnline is null ? "unknown" : battery.AcOnline == true ? "online (AC power)" : "offline (on battery)",
            true);
        if (battery.PowerSupplyState.Length > 0)
        {
            AddRow("Power supply (firmware)", battery.PowerSupplyState);
        }

        foreach (var ups in battery.UpsDevices ?? Array.Empty<string>())
        {
            AddRow("UPS", ups);
        }

        AddRow("CMOS battery", battery.CmosBattery);

        foreach (var device in battery.Devices)
        {
            AddRow($"Device: {device.Name}", device.Status, true);
            foreach (var (name, value) in new[]
                     {
                         ("Kind", device.Kind.Length > 0 ? device.Kind : "battery"),
                         ("Device id", device.DeviceId.Length > 0 ? device.DeviceId : "n/a"),
                         ("Charge", $"{device.ChargePercent} %"),
                         ("Estimated time", device.EstimatedMinutes > 0 ? $"{device.EstimatedMinutes} min" : "n/a"),
                         ("Chemistry", device.Chemistry.Length > 0 ? device.Chemistry : "n/a"),
                         ("Design voltage", device.DesignVoltageMv > 0 ? $"{device.DesignVoltageMv} mV" : "n/a")
                     })
            {
                AddRow("  " + name, value);
            }
        }

        list.EndUpdate();
    }

    private async Task LoadPendingRebootAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminPendingReboot);
        var reboot = response.As<PendingRebootDto>() ?? throw new InvalidDataException("Invalid reboot info");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var check in reboot.Checks)
        {
            var item = new ListViewItem(check.Name);
            item.SubItems.Add(check.Pending ? "yes" : "no");
            item.ForeColor = check.Pending ? Color.Firebrick : Theme.TextColor;
            list.Items.Add(item);
        }

        var summary = new ListViewItem("Reboot required");
        summary.SubItems.Add(reboot.RebootRequired ? "YES" : "no");
        summary.Font = new Font(list.Font, FontStyle.Bold);
        list.Items.Add(summary);
        list.EndUpdate();
    }

    /// <summary>Common bug check codes with their usual cause.</summary>
    private static readonly Dictionary<uint, string> BugCheckReasons = new()
    {
        [0x0000000A] = "IRQL_NOT_LESS_OR_EQUAL: a driver touched invalid memory at a high IRQL",
        [0x0000001E] = "KMODE_EXCEPTION_NOT_HANDLED: a kernel driver raised an unhandled exception",
        [0x0000003B] = "SYSTEM_SERVICE_EXCEPTION: a driver crashed during a system call",
        [0x00000050] = "PAGE_FAULT_IN_NONPAGED_AREA: a driver referenced an invalid address",
        [0x0000007E] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED: a driver or system thread crashed",
        [0x0000007F] = "UNEXPECTED_KERNEL_MODE_TRAP: hardware fault (often RAM or CPU)",
        [0x0000009F] = "DRIVER_POWER_STATE_FAILURE: a driver mishandled a sleep/power transition",
        [0x000000C5] = "DRIVER_CORRUPTED_EXPOOL: a driver corrupted the kernel pool",
        [0x000000D1] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL: a driver used an invalid address at high IRQL",
        [0x000000EA] = "THREAD_STUCK_IN_DEVICE_DRIVER: a device driver hangs",
        [0x000000EF] = "CRITICAL_PROCESS_DIED: a critical system process terminated",
        [0x000000F4] = "CRITICAL_OBJECT_TERMINATION: a critical process or thread died",
        [0x000000FC] = "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY: a driver ran non-executable memory",
        [0x00000101] = "CLOCK_WATCHDOG_TIMEOUT: a CPU did not respond (driver or hardware)",
        [0x00000109] = "CRITICAL_STRUCTURE_CORRUPTION: kernel code was modified (bad driver or malware)",
        [0x00000124] = "WHEA_UNCORRECTABLE_ERROR: hardware error (CPU, RAM, PCIe)",
        [0x00000133] = "DPC_WATCHDOG_VIOLATION: a driver ran too long at high IRQL",
        [0x00000139] = "KERNEL_SECURITY_CHECK_FAILURE: a driver corrupted kernel structures"
    };

    private async Task LoadCrashesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminCrashes);
        var crashes = response.As<CrashListDto>() ?? throw new InvalidDataException("Invalid crash list");
        list.BeginUpdate();
        list.Items.Clear();
        var dumps = new ListViewItem("Minidumps on disk");
        dumps.SubItems.Add("");
        dumps.SubItems.Add(@"C:\Windows\Minidump");
        dumps.SubItems.Add(crashes.Minidumps.ToString());
        list.Items.Add(dumps);
        foreach (var crash in crashes.Crashes)
        {
            var details = crash.Details;
            if (crash.EventId is 1001 or 41)
            {
                // Explain the bug check code (0x0000007E -> SYSTEM_THREAD_EXCEPTION_NOT_HANDLED...).
                var match = System.Text.RegularExpressions.Regex.Match(details, @"0x([0-9A-Fa-f]{8})");
                if (match.Success
                    && BugCheckReasons.TryGetValue(Convert.ToUInt32(match.Groups[1].Value, 16), out var reason))
                {
                    details += " → " + reason;
                }
            }

            var item = new ListViewItem(crash.Time);
            item.SubItems.Add(crash.EventId.ToString());
            item.SubItems.Add(crash.Source);
            item.SubItems.Add(details);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadFontsAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminFonts);
        var fonts = response.As<FontListDto>() ?? throw new InvalidDataException("Invalid font list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var font in fonts.Fonts)
        {
            var item = new ListViewItem(font.Name);
            item.SubItems.Add(font.File);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadAssociationsAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminAssociations);
        var associations = response.As<AssociationListDto>() ?? throw new InvalidDataException("Invalid association list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var association in associations.Associations)
        {
            var item = new ListViewItem(association.Extension);
            item.SubItems.Add(association.ProgId);
            item.SubItems.Add(association.Command);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadCertificatesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminCertificates);
        var certificates = response.As<CertificateListDto>() ?? throw new InvalidDataException("Invalid certificate list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var certificate in certificates.Certificates)
        {
            var item = new ListViewItem(certificate.Store);
            item.SubItems.Add(certificate.Subject);
            item.SubItems.Add(certificate.Expires);
            item.SubItems.Add(certificate.HasPrivateKey ? "yes" : "");
            item.SubItems.Add(certificate.Thumbprint);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadSmbAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminSmb);
        var smb = response.As<SmbInfoDto>() ?? throw new InvalidDataException("Invalid SMB info");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var share in smb.Shares)
        {
            var item = new ListViewItem("Share");
            item.SubItems.Add(share.Name);
            item.SubItems.Add(share.Path + (share.Description.Length > 0 ? $" ({share.Description})" : ""));
            list.Items.Add(item);
        }

        foreach (var session in smb.Sessions)
        {
            var item = new ListViewItem("Session");
            item.SubItems.Add(session.User);
            item.SubItems.Add($"{session.Computer} - {session.OpenFiles} open file(s)");
            list.Items.Add(item);
        }

        foreach (var file in smb.OpenFiles)
        {
            var item = new ListViewItem("Open file");
            item.SubItems.Add("");
            item.SubItems.Add(file);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    /// <summary>NFS exports of the target (the WSL side is already covered by the WSL view).</summary>
    private async Task LoadNfsSharesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminNfsShares);
        var nfs = response.As<NfsShareListDto>() ?? throw new InvalidDataException("Invalid NFS share list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var share in nfs.Shares)
        {
            var item = new ListViewItem(share.Name);
            item.SubItems.Add(share.Path);
            item.SubItems.Add(share.Permission);
            list.Items.Add(item);
        }

        if (nfs.Note.Length > 0)
        {
            var item = new ListViewItem("note");
            item.SubItems.Add(nfs.Note);
            item.SubItems.Add("");
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadAntivirusAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminAntivirus);
        var antivirus = response.As<AntivirusListDto>() ?? throw new InvalidDataException("Invalid antivirus list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var product in antivirus.Products)
        {
            var item = new ListViewItem(product.Name);
            item.SubItems.Add(product.State);
            item.SubItems.Add(product.Executable);
            list.Items.Add(item);
        }

        if (antivirus.Products.Length == 0)
        {
            list.Items.Add(new ListViewItem("No antivirus product reported") { ForeColor = Theme.TextColor });
        }

        list.EndUpdate();
    }

    private async Task LoadMemoryAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminMemoryModules);
        var memory = response.As<MemoryModuleListDto>() ?? throw new InvalidDataException("Invalid memory info");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var module in memory.Modules)
        {
            var item = new ListViewItem(module.Slot);
            item.SubItems.Add(FormatSize(module.CapacityBytes));
            item.SubItems.Add(module.SpeedMHz > 0 ? $"{module.SpeedMHz} MHz" : "");
            item.SubItems.Add(module.Manufacturer);
            item.SubItems.Add(module.PartNumber);
            list.Items.Add(item);
        }

        var total = new ListViewItem("Total");
        total.SubItems.Add(FormatSize(memory.TotalBytes));
        total.Font = new Font(list.Font, FontStyle.Bold);
        list.Items.Add(total);
        list.EndUpdate();
    }

    private async Task LoadProcessIoAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminProcessIo);
        var io = response.As<ProcessIoListDto>() ?? throw new InvalidDataException("Invalid process I/O list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var process in io.Processes)
        {
            var item = new ListViewItem(process.Pid.ToString());
            item.SubItems.Add(process.Name);
            item.SubItems.Add(FormatSize(process.ReadBytes));
            item.SubItems.Add(FormatSize(process.WriteBytes));
            item.SubItems.Add(process.ReadOperations.ToString());
            item.SubItems.Add(process.WriteOperations.ToString());
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadEolAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminEol);
        var report = response.As<EolReportDto>() ?? throw new InvalidDataException("Invalid EOL report");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var entry in report.Items)
        {
            var item = new ListViewItem(entry.Component);
            item.SubItems.Add(entry.Version);
            item.SubItems.Add(entry.Status);
            if (entry.Status.Contains("END OF SUPPORT", StringComparison.OrdinalIgnoreCase))
            {
                item.ForeColor = Color.Firebrick;
            }

            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadStorageAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminStorageSpaces);
        var storage = response.As<StorageInfoDto>() ?? throw new InvalidDataException("Invalid storage info");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var pool in storage.Pools)
        {
            var item = new ListViewItem("Pool");
            item.SubItems.Add(pool.Name);
            item.SubItems.Add($"health={pool.Health}, size={FormatSize(pool.SizeBytes)}, allocated={FormatSize(pool.AllocatedBytes)}");
            list.Items.Add(item);
        }

        foreach (var disk in storage.Disks)
        {
            var item = new ListViewItem("Disk");
            item.SubItems.Add(disk.Name);
            item.SubItems.Add($"{disk.Media}, {disk.BusType}, health={disk.Health}, size={FormatSize(disk.SizeBytes)}");
            list.Items.Add(item);
        }

        if (storage.Note.Length > 0)
        {
            var item = new ListViewItem("Note") { ForeColor = Color.DarkOrange };
            item.SubItems.Add("");
            item.SubItems.Add(storage.Note);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadCleanupAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminCleanupEstimate, timeoutSeconds: 120);
        var estimate = response.As<CleanupEstimateDto>() ?? throw new InvalidDataException("Invalid cleanup estimate");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var target in estimate.Targets)
        {
            var item = new ListViewItem(target.Path);
            item.SubItems.Add(FormatSize(target.SizeBytes));
            item.SubItems.Add(target.Exists ? "yes" : "no");
            list.Items.Add(item);
        }

        var total = new ListViewItem("Total");
        total.SubItems.Add(FormatSize(estimate.TotalBytes));
        total.Font = new Font(list.Font, FontStyle.Bold);
        var largest = estimate.Targets
            .Where(target => target.Exists)
            .OrderByDescending(target => target.SizeBytes)
            .FirstOrDefault();
        if (largest is not null)
        {
            var suggestion = new ListViewItem("Suggested: " + largest.Path) { ForeColor = Color.DarkOrange };
            suggestion.SubItems.Add(FormatSize(largest.SizeBytes));
            suggestion.SubItems.Add("yes");
            list.Items.Add(suggestion);
        }

        list.Items.Add(total);
        list.EndUpdate();
    }

    private async Task LoadSummaryAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminSummary);
        var summary = response.As<AgentSummaryDto>() ?? throw new InvalidDataException("Invalid agent summary");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var (name, value) in new[]
                 {
                     ("Operating system", summary.Os),
                     ("Machine", summary.Machine),
                     ("User", summary.User),
                     ("Processors", summary.Processors.ToString()),
                     ("RAM", FormatSize(summary.RamBytes)),
                     ("Installed software", summary.SoftwareCount.ToString()),
                     ("Uptime", summary.Uptime),
                     ("Agent version", summary.AgentVersion)
                 })
        {
            var item = new ListViewItem(name);
            item.SubItems.Add(value);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadNtfsQuotasAsync(ListView list)
    {
        var command = "Get-Volume | Where-Object { $_.DriveLetter } | ForEach-Object { $d = \"$($_.DriveLetter):\"; \"== $d ==\"; fsutil quota query $d 2>&1 }";
        var response = await RequestAsync(Commands.AdminShell, new { command }, 120);
        var result = response.As<AdminShellResultDto>();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var line in (result?.Output ?? "").Split('\n'))
        {
            var trimmed = line.TrimEnd();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var item = new ListViewItem(trimmed);
            item.SubItems.Add("");
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadSmartAttributesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminSmartAttributes, timeoutSeconds: 60);
        var smart = response.As<SmartAttributeListDto>() ?? throw new InvalidDataException("Invalid SMART attribute list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var attribute in smart.Attributes)
        {
            var item = new ListViewItem(attribute.Instance);
            item.SubItems.Add($"0x{attribute.Id:X2}");
            item.SubItems.Add(attribute.Name);
            item.SubItems.Add(attribute.Value.ToString());
            item.SubItems.Add(attribute.Raw.ToString());
            list.Items.Add(item);
        }

        if (list.Items.Count == 0)
        {
            list.Items.Add(new ListViewItem("No SMART attribute exposed on this machine"));
        }

        list.EndUpdate();
    }

    /// <summary>NFS shares and WSL distributions with their \\wsl$ path (read-only).</summary>
    private async Task LoadWslNfsSharesAsync(ListView list)
    {
        var script = "$rows = @(); "
                     + "Get-NfsShare -ErrorAction SilentlyContinue | ForEach-Object { $rows += [pscustomobject]@{ Type = 'NFS'; Name = $_.Name; Path = $_.Path } }; "
                     + "(wsl.exe --list --quiet 2>$null) | ForEach-Object { $d = $_.Trim(); if ($d) { $rows += [pscustomobject]@{ Type = 'WSL'; Name = $d; Path = '\\\\wsl$\\' + $d } } }; "
                     + "$rows | ConvertTo-Csv -NoTypeInformation";
        var response = await RequestAsync(Commands.AdminShell, new { command = script }, 120);
        var result = response.As<AdminShellResultDto>();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var line in (result?.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = line.Trim().Trim('"').Split("\",\"");
            var item = new ListViewItem(parts.ElementAtOrDefault(0)?.Trim('"') ?? "");
            item.SubItems.Add(parts.ElementAtOrDefault(1)?.Trim('"') ?? "");
            item.SubItems.Add(parts.ElementAtOrDefault(2)?.Trim('"') ?? "");
            list.Items.Add(item);
        }

        if (list.Items.Count == 0)
        {
            list.Items.Add(new ListViewItem("No NFS share or WSL distribution found"));
        }

        list.EndUpdate();
    }

    private async Task LoadEnvironmentDiffAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminEnvironmentDiff);
        var diff = response.As<EnvironmentDiffDto>() ?? throw new InvalidDataException("Invalid environment diff");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var entry in diff.Entries)
        {
            var item = new ListViewItem(entry.Name);
            item.SubItems.Add(entry.Machine);
            item.SubItems.Add(entry.User);
            item.SubItems.Add(entry.State);
            if (entry.State == "user overrides")
            {
                item.ForeColor = Color.DarkOrange;
            }

            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadUsbDevicesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminUsbDevices);
        var usb = response.As<UsbDeviceListDto>() ?? throw new InvalidDataException("Invalid USB device list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var device in usb.Devices)
        {
            var item = new ListViewItem(device.Name);
            item.SubItems.Add(device.Status);
            item.SubItems.Add(device.DeviceId);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadPowerProfilesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminPowerProfiles);
        var power = response.As<PowerProfileListDto>() ?? throw new InvalidDataException("Invalid power profile list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var profile in power.Profiles)
        {
            var item = new ListViewItem(profile.Name);
            item.SubItems.Add(profile.Active ? "yes" : "");
            if (profile.Active)
            {
                item.Font = new Font(list.Font, FontStyle.Bold);
            }

            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadSecureBootAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminSecureBoot);
        var secureBoot = response.As<SecureBootDto>() ?? throw new InvalidDataException("Invalid Secure Boot info");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var (name, value) in new[]
                 {
                     ("Secure Boot", secureBoot.SecureBoot is { } enabled ? (enabled ? "enabled" : "disabled") : "unknown (legacy BIOS?)"),
                     ("TPM version", secureBoot.TpmVersion.Length > 0 ? secureBoot.TpmVersion : "n/a"),
                     ("TPM manufacturer", secureBoot.TpmManufacturer.Length > 0 ? secureBoot.TpmManufacturer : "n/a"),
                     ("TPM state", secureBoot.TpmState)
                 })
        {
            var item = new ListViewItem(name);
            item.SubItems.Add(value);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadBitLockerAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminBitLocker);
        var bitLocker = response.As<BitLockerListDto>() ?? throw new InvalidDataException("Invalid BitLocker list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var volume in bitLocker.Volumes)
        {
            var item = new ListViewItem(volume.Drive);
            item.SubItems.Add(volume.Status);
            item.SubItems.Add(volume.Protection);
            item.SubItems.Add(volume.Method);
            list.Items.Add(item);
        }

        if (bitLocker.Note.Length > 0)
        {
            var item = new ListViewItem("Note") { ForeColor = Color.DarkOrange };
            item.SubItems.Add(bitLocker.Note);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadHardwareErrorsAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminHardwareErrors, timeoutSeconds: 60);
        var hardware = response.As<HardwareErrorListDto>() ?? throw new InvalidDataException("Invalid hardware error list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var error in hardware.Errors)
        {
            var item = new ListViewItem(error.Time);
            item.SubItems.Add(error.EventId.ToString());
            item.SubItems.Add(error.Source);
            item.SubItems.Add(error.Details);
            list.Items.Add(item);
        }

        if (hardware.Errors.Length == 0)
        {
            list.Items.Add(new ListViewItem("No hardware error recorded"));
        }

        list.EndUpdate();
    }

    private async Task LoadThirdPartyServicesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminThirdPartyServices, timeoutSeconds: 60);
        var services = response.As<ThirdPartyServiceListDto>() ?? throw new InvalidDataException("Invalid service list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var service in services.Services)
        {
            var item = new ListViewItem(service.Name);
            item.SubItems.Add(service.DisplayName);
            item.SubItems.Add(service.State);
            item.SubItems.Add(service.Account);
            item.SubItems.Add(service.Path);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadActivationAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminActivation);
        var activation = response.As<ActivationStatusDto>() ?? throw new InvalidDataException("Invalid activation status");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var product in activation.Products)
        {
            var item = new ListViewItem(product.Product);
            item.SubItems.Add(product.Status);
            item.SubItems.Add(product.PartialKey);
            item.SubItems.Add(product.GracePeriod);
            if (!product.Status.Equals("licensed", StringComparison.OrdinalIgnoreCase))
            {
                item.ForeColor = Color.DarkOrange;
            }

            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadRecentSoftwareAsync(ListView list)
    {
        var response = await RequestAsync(Commands.SoftwareList, timeoutSeconds: 60);
        var software = response.As<SoftwareListDto>() ?? throw new InvalidDataException("Invalid software list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var entry in software.Entries
                     .OrderByDescending(entry => entry.InstallDate, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                     .Take(300))
        {
            var item = new ListViewItem(entry.Name);
            item.SubItems.Add(entry.Version);
            item.SubItems.Add(entry.Publisher);
            item.SubItems.Add(entry.InstallDate);
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    /// <summary>Driver files whose Authenticode signature is not valid (runs in the agent's PowerShell).</summary>
    private async Task LoadDriverSignaturesAsync(ListView list)
    {
        var response = await RequestAsync(
            Commands.AdminShell,
            new
            {
                command = "Get-ChildItem \"$env:SystemRoot\\System32\\drivers\\*.sys\" | ForEach-Object { $s = Get-AuthenticodeSignature $_.FullName; if ($s.Status -ne 'Valid') { [pscustomobject]@{ Name = $_.Name; Status = $s.Status; Path = $_.FullName } } } | ConvertTo-Csv -NoTypeInformation"
            },
            timeoutSeconds: 300);
        var result = response.As<AdminShellResultDto>();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var line in (result?.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = line.Trim().Trim('"').Split("\",\"");
            var item = new ListViewItem(parts.ElementAtOrDefault(0)?.Trim('"') ?? "");
            item.SubItems.Add(parts.ElementAtOrDefault(1)?.Trim('"') ?? "");
            item.SubItems.Add(parts.ElementAtOrDefault(2)?.Trim('"') ?? "");
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    private async Task LoadSessionResourcesAsync(ListView list)
    {
        var response = await RequestAsync(Commands.AdminSessionResources, timeoutSeconds: 60);
        var resources = response.As<SessionResourceListDto>() ?? throw new InvalidDataException("Invalid session resource list");
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var session in resources.Sessions)
        {
            var item = new ListViewItem(session.SessionId.ToString());
            item.SubItems.Add(FormatSize(session.MemoryBytes));
            item.SubItems.Add($"{session.CpuSeconds:0} s");
            list.Items.Add(item);
        }

        list.EndUpdate();
    }

    /// <summary>Driver updates offered by Windows Update (read-only query, nothing is installed).</summary>
    private async Task LoadDriverUpdatesAsync(ListView list)
    {
        var script = "$s = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher(); "
                     + "$r = $s.Search(\"IsInstalled=0 and Type='Driver'\"); "
                     + "$r.Updates | ForEach-Object { [pscustomobject]@{ Title = $_.Title; Manufacturer = $_.DriverModel.Manufacturer; Date = $_.LastDeploymentChangeTime } } "
                     + "| ConvertTo-Csv -NoTypeInformation";
        var response = await RequestAsync(Commands.AdminShell, new { command = script }, 600);
        var result = response.As<AdminShellResultDto>();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var line in (result?.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = line.Trim().Trim('"').Split("\",\"");
            var item = new ListViewItem(parts.ElementAtOrDefault(0)?.Trim('"') ?? "");
            item.SubItems.Add(parts.ElementAtOrDefault(1)?.Trim('"') ?? "");
            item.SubItems.Add(parts.ElementAtOrDefault(2)?.Trim('"') ?? "");
            list.Items.Add(item);
        }

        if (list.Items.Count == 0)
        {
            list.Items.Add(new ListViewItem("No driver update offered by Windows Update"));
        }

        list.EndUpdate();
    }

    private async Task RunAdminActionAsync(string command, object payload, Func<Task> refresh)
    {
        try
        {
            await RequestAsync(command, payload, 60);
            AuditLog.Write("admin." + command, _connection.Hello?.Name ?? "");
            await refresh();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Small modal prompt with one text box per field; null when cancelled.</summary>
    private string[]? Prompt(string title, params (string Label, string Value)[] fields)
    {
        using var dialog = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(430, 46 + fields.Length * 34),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };

        var boxes = new TextBox[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            dialog.Controls.Add(new Label { Text = fields[i].Label, Location = new Point(12, 15 + i * 34), AutoSize = true });
            boxes[i] = new TextBox { Text = fields[i].Value, Location = new Point(130, 12 + i * 34), Width = 286 };
            if (fields[i].Label.Contains("password", StringComparison.OrdinalIgnoreCase))
            {
                boxes[i].UseSystemPasswordChar = true;
            }
            dialog.Controls.Add(boxes[i]);
        }

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(236, dialog.ClientSize.Height - 34), Size = new Size(85, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(331, dialog.ClientSize.Height - 34), Size = new Size(85, 26) };
        dialog.Controls.Add(ok);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        Theme.Apply(dialog);

        return dialog.ShowDialog(FindForm()) == DialogResult.OK
            ? boxes.Select(box => box.Text).ToArray()
            : null;
    }
}
