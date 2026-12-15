using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Installed software inventory with a filter and uninstall-command details.
public sealed partial class ClientTab
{
    private readonly DataGridView _softwareGrid = new();
    private readonly TextBox _softwareFilter = new();
    private readonly TextBox _softwareDetails = new();

    private TabPage CreateSoftwareTab()
    {
        var page = new TabPage("Software");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

        var refresh = new Button { Text = "Refresh", Width = 80 };
        refresh.Click += (_, _) => _ = LoadSoftwareAsync();

        _softwareFilter.Width = 220;
        _softwareFilter.PlaceholderText = "Filter installed software…";
        _softwareFilter.TextChanged += (_, _) => ApplySoftwareFilter();

        var uninstall = new Button { Text = "Uninstall…", Width = 90 };
        uninstall.Click += (_, _) => _ = UninstallSelectedSoftwareAsync();

        toolbar.Controls.AddRange(new Control[] { refresh, _softwareFilter, uninstall });

        _softwareGrid.Dock = DockStyle.Fill;
        _softwareGrid.ReadOnly = true;
        _softwareGrid.AllowUserToAddRows = false;
        _softwareGrid.AllowUserToDeleteRows = false;
        _softwareGrid.AllowUserToResizeRows = false;
        _softwareGrid.RowHeadersVisible = false;
        _softwareGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _softwareGrid.MultiSelect = false;
        _softwareGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 38 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Version", FillWeight = 12 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Publisher", FillWeight = 28 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Installed", FillWeight = 12 });
        _softwareGrid.SelectionChanged += (_, _) => UpdateSoftwareDetails();

        _softwareDetails.Dock = DockStyle.Bottom;
        _softwareDetails.Height = 46;
        _softwareDetails.Multiline = true;
        _softwareDetails.ReadOnly = true;
        _softwareDetails.ScrollBars = ScrollBars.Vertical;
        _softwareDetails.Font = new Font("Consolas", 9f);

        page.Controls.Add(_softwareGrid);
        page.Controls.Add(toolbar);
        page.Controls.Add(_softwareDetails);
        page.Enter += (_, _) =>
        {
            if (_softwareGrid.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = LoadSoftwareAsync();
            }
        };
        return page;
    }

    private async Task LoadSoftwareAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.SoftwareList, timeoutSeconds: 120);
            var list = response.As<SoftwareListDto>() ?? throw new InvalidDataException("Invalid software list");
            _softwareGrid.Rows.Clear();
            foreach (var entry in list.Entries)
            {
                var index = _softwareGrid.Rows.Add(entry.Name, entry.Version, entry.Publisher, entry.InstallDate);
                _softwareGrid.Rows[index].Tag = entry;
            }

            ApplySoftwareFilter();
            _softwareDetails.Text = $"{list.Entries.Length} installed program(s)";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ApplySoftwareFilter()
    {
        var text = _softwareFilter.Text.Trim();
        foreach (DataGridViewRow row in _softwareGrid.Rows)
        {
            if (row.Tag is not SoftwareEntryDto entry)
            {
                continue;
            }

            row.Visible = text.Length == 0
                || entry.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || entry.Publisher.Contains(text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task UninstallSelectedSoftwareAsync()
    {
        if (_softwareGrid.SelectedRows.Count == 0 || _softwareGrid.SelectedRows[0].Tag is not SoftwareEntryDto entry)
        {
            return;
        }

        if (entry.UninstallString.Length == 0)
        {
            MessageBox.Show(FindForm(), "This entry has no uninstall command.", "Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Uninstall {entry.Name}?\n\nThe uninstaller runs on the target machine:\n{entry.UninstallString}",
                "Uninstall software",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminSoftwareUninstall, new { command = entry.UninstallString }, 60);
            _softwareDetails.Text = $"Uninstall started for {entry.Name}.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void UpdateSoftwareDetails()
    {
        if (_softwareGrid.SelectedRows.Count == 0 || _softwareGrid.SelectedRows[0].Tag is not SoftwareEntryDto entry)
        {
            return;
        }

        _softwareDetails.Text =
            $"Uninstall command: {(entry.UninstallString.Length == 0 ? "(none)" : entry.UninstallString)}";
    }
}
