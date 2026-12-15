using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Admin tools (elevated agents): local users, scheduled tasks and event log.
public sealed partial class ClientTab
{
    private readonly Label _adminBanner = new();
    private readonly ListView _adminUsers = new();
    private readonly ListView _adminTasks = new();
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
    private readonly ListView _adminUpdates = new();
    private readonly ListView _adminTimeline = new();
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
            ? "Agent elevated: user management, scheduled tasks, security log and admin shell are available."
            : "Agent NOT elevated: admin actions are disabled - restart the client as administrator.";
        _adminBanner.ForeColor = AdminElevated ? Color.DarkGreen : Color.DarkOrange;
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
        subTabs.TabPages.Add(CreateJobsSubTab());
        subTabs.TabPages.Add(CreateTimelineSubTab());
        subTabs.TabPages.Add(CreateAdminShellSubTab());
        page.Controls.Add(subTabs);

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
        bar.Controls.Add(_adminRun);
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
        _adminTasks.Columns.Add("Next run", 150);

        var buttons = AdminButtonBar();
        buttons.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminTasksAsync()));
        buttons.Controls.Add(AdminButton("Create…", () => _ = CreateAdminTaskAsync(), true));
        buttons.Controls.Add(AdminButton("Delete", () => _ = DeleteAdminTaskAsync(), true));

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
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminEventsAsync()));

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
                _adminGroups.Items.Add(item);
            }

            _adminGroups.EndUpdate();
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

    private void RefreshFirewallRules()
    {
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

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
        bar.Controls.Add(AdminButton("Refresh", () => _ = LoadAdminPrintersAsync()));

        tab.Controls.Add(_adminPrinters);
        tab.Controls.Add(bar);
        return tab;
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
                item.SubItems.Add(printer.ShareName);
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
        bar.Controls.Add(AdminButton("Pagefile…", () => _ = ShowPageFileAsync()));
        bar.Controls.Add(AdminButton("Set pagefile…", () => _ = SetPageFileAsync(), true));
        bar.Controls.Add(AdminButton("Restore point…", () => _ = CreateRestorePointAsync(), true));

        tab.Controls.Add(_adminDisks);
        tab.Controls.Add(bar);
        return tab;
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
            _adminTimeline.BeginUpdate();
            _adminTimeline.Items.Clear();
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
                    var item = new ListViewItem(time.LocalDateTime.ToString("G"));
                    item.SubItems.Add(parts[1]);
                    item.SubItems.Add(parts[2]);
                    _adminTimeline.Items.Add(item);
                    if (_adminTimeline.Items.Count >= 500)
                    {
                        break;
                    }
                }
            }

            _adminTimeline.EndUpdate();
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
                var item = new ListViewItem(task.Name);
                item.SubItems.Add(task.Status);
                item.SubItems.Add(task.Action);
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
            ("Schedule (ONCE, DAILY, ONLOGON, ONSTART)", "ONLOGON"),
            ("Time (HH:mm, ONCE/DAILY)", "09:00"));
        if (values is not null)
        {
            await RunAdminActionAsync(
                Commands.AdminTaskCreate,
                new { name = values[0], command = values[1], schedule = values[2], time = values[3] },
                LoadAdminTasksAsync);
        }
    }

    private async Task DeleteAdminTaskAsync()
    {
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

    private async Task LoadAdminEventsAsync()
    {
        try
        {
            var response = await RequestAsync(
                Commands.AdminEventsList,
                new { log = _adminEventLog.SelectedItem?.ToString() ?? "System", count = (int)_adminEventCount.Value },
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

            _adminEvents.EndUpdate();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    // ---------------------------------------------------------------- helpers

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
