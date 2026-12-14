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
