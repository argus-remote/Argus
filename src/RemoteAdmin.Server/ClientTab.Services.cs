using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Windows service management: list, start, stop, restart and change startup type.
public sealed partial class ClientTab
{
    private readonly DataGridView _serviceGrid = new();
    private readonly TextBox _serviceFilter = new();
    private readonly ComboBox _serviceStartup = new();
    private bool _servicesBusy;

    private TabPage CreateServicesTab()
    {
        var page = new TabPage("Services");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

        var refresh = new Button { Text = "Refresh", Width = 80 };
        refresh.Click += (_, _) => _ = LoadServicesAsync();

        var start = new Button { Text = "Start", Width = 60 };
        start.Click += (_, _) => _ = ControlServiceAsync("start");

        var stop = new Button { Text = "Stop", Width = 60 };
        stop.Click += (_, _) => _ = ControlServiceAsync("stop");

        var restart = new Button { Text = "Restart", Width = 70 };
        restart.Click += (_, _) => _ = ControlServiceAsync("restart");

        var details = new Button { Text = "Details…", Width = 75 };
        details.Click += ShowServiceDetails;

        _serviceFilter.Width = 150;
        _serviceFilter.PlaceholderText = "Filter…";
        _serviceFilter.TextChanged += (_, _) => ApplyServiceFilter();

        _serviceStartup.DropDownStyle = ComboBoxStyle.DropDownList;
        _serviceStartup.Items.AddRange(new object[] { "Automatic", "Manual", "Disabled" });
        _serviceStartup.SelectedIndex = 0;
        _serviceStartup.Width = 100;

        var applyStartup = new Button { Text = "Set startup", Width = 90 };
        applyStartup.Click += (_, _) => _ = ControlServiceAsync("config");

        var createService = new Button { Text = "Create…", Width = 75 };
        createService.Click += (_, _) => _ = CreateServiceAsync();

        var deleteService = new Button { Text = "Delete", Width = 65 };
        deleteService.Click += (_, _) => _ = DeleteServiceAsync();

        var scheduleRestart = new Button { Text = "Restart at…", Width = 90 };
        scheduleRestart.Click += (_, _) => _ = ScheduleRestartAsync();

        toolbar.Controls.AddRange(new Control[] { refresh, start, stop, restart, details, createService, deleteService, scheduleRestart, _serviceFilter, _serviceStartup, applyStartup });

        _serviceGrid.Dock = DockStyle.Fill;
        _serviceGrid.ReadOnly = true;
        _serviceGrid.AllowUserToAddRows = false;
        _serviceGrid.AllowUserToDeleteRows = false;
        _serviceGrid.AllowUserToResizeRows = false;
        _serviceGrid.RowHeadersVisible = false;
        _serviceGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _serviceGrid.MultiSelect = false;
        _serviceGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _serviceGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 18 });
        _serviceGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Display name", FillWeight = 32 });
        _serviceGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", FillWeight = 12 });
        _serviceGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Startup", FillWeight = 12 });
        _serviceGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "PID", FillWeight = 8 });

        _serviceGrid.SelectionChanged += (_, _) => SyncServiceStartup();

        page.Controls.Add(_serviceGrid);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_serviceGrid.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = LoadServicesAsync();
            }
        };
        return page;
    }

    private async Task LoadServicesAsync()
    {
        if (_servicesBusy || _connection.IsClosed)
        {
            return;
        }

        _servicesBusy = true;
        try
        {
            var response = await RequestAsync(Commands.ServicesList, timeoutSeconds: 180);
            var list = response.As<ServiceListDto>() ?? throw new InvalidDataException("Invalid service list");
            _serviceGrid.Rows.Clear();
            foreach (var service in list.Services)
            {
                var index = _serviceGrid.Rows.Add(
                    service.Name,
                    service.DisplayName,
                    service.Status,
                    service.StartupType,
                    service.ProcessId == 0 ? "" : service.ProcessId.ToString());
                _serviceGrid.Rows[index].Tag = service;
            }

            ApplyServiceFilter();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
        finally
        {
            _servicesBusy = false;
        }
    }

    private async Task CreateServiceAsync()
    {
        var values = Prompt(
            "Create service",
            ("Name", ""),
            ("Display name", ""),
            ("Binary path", ""),
            ("Startup (Automatic, Manual, Disabled)", "Manual"));
        if (values is null)
        {
            return;
        }

        try
        {
            await RequestAsync(
                Commands.ServicesCreate,
                new { name = values[0], displayName = values[1], binaryPath = values[2], startupType = values[3] },
                60);
            await LoadServicesAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task DeleteServiceAsync()
    {
        if (_serviceGrid.SelectedRows.Count == 0 || _serviceGrid.SelectedRows[0].Tag is not ServiceEntryDto service)
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Delete service {service.Name}? This removes its registration.",
                "Delete service",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ServicesDelete, new { name = service.Name }, 60);
            await LoadServicesAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ScheduleRestartAsync()
    {
        if (_serviceGrid.SelectedRows.Count == 0 || _serviceGrid.SelectedRows[0].Tag is not ServiceEntryDto service)
        {
            return;
        }

        var values = Prompt("Schedule a service restart", ("Time (HH:mm)", "03:00"));
        if (values is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminServiceSchedule, new { name = service.Name, time = values[0] }, 60);
            MessageBox.Show(
                FindForm(),
                $"Task 'Argus-Restart-{service.Name}' created for {values[0]}.",
                "Scheduled",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ApplyServiceFilter()
    {
        var text = _serviceFilter.Text.Trim();
        foreach (DataGridViewRow row in _serviceGrid.Rows)
        {
            if (row.Tag is not ServiceEntryDto service)
            {
                continue;
            }

            row.Visible = text.Length == 0
                || service.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || service.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private ServiceEntryDto? SelectedService() =>
        _serviceGrid.SelectedRows.Count > 0 ? _serviceGrid.SelectedRows[0].Tag as ServiceEntryDto : null;

    private void SyncServiceStartup()
    {
        var service = SelectedService();
        if (service is not null && _serviceStartup.Items.Contains(service.StartupType))
        {
            _serviceStartup.SelectedItem = service.StartupType;
        }
    }

    private async Task ControlServiceAsync(string action)
    {        var service = SelectedService();
        if (service is null)
        {
            return;
        }

        var startupType = action == "config" ? _serviceStartup.SelectedItem?.ToString() : null;
        if (action is "stop" or "restart" &&
            MessageBox.Show(
                FindForm(),
                $"{char.ToUpperInvariant(action[0]) + action[1..]} service '{service.DisplayName}'?",
                "Confirm",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ServicesControl, new { name = service.Name, action, startupType }, 120);
            await LoadServicesAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ShowServiceDetails(object? sender, EventArgs e)
    {
        var service = SelectedService();
        if (service is null)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.ServicesDetails, new { name = service.Name }, 60);
            var details = response.As<ServiceDetailsDto>() ?? throw new InvalidDataException("Invalid service details");
            using var dialog = new TextListForm(
                $"Service - {details.DisplayName}",
                new[] { "Property", "Value" },
                new[]
                {
                    new[] { "Name", details.Name },
                    new[] { "Display name", details.DisplayName },
                    new[] { "Binary path", details.BinaryPath },
                    new[] { "Account", details.Account },
                    new[] { "Description", details.Description }
                });
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }
}
