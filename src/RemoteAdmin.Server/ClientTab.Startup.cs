using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Programs that start with Windows (Run keys and startup folders).
public sealed partial class ClientTab
{
    private readonly DataGridView _startupGrid = new();

    private TabPage CreateStartupTab()
    {
        var page = new TabPage("Startup");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

        var refresh = new Button { Text = "Refresh", Width = 80 };
        refresh.Click += (_, _) => _ = LoadStartupAsync();

        var delete = new Button { Text = "Delete entry", Width = 90 };
        delete.Click += DeleteStartupEntry;

        toolbar.Controls.AddRange(new Control[] { refresh, delete });

        _startupGrid.Dock = DockStyle.Fill;
        _startupGrid.ReadOnly = true;
        _startupGrid.AllowUserToAddRows = false;
        _startupGrid.AllowUserToDeleteRows = false;
        _startupGrid.AllowUserToResizeRows = false;
        _startupGrid.RowHeadersVisible = false;
        _startupGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _startupGrid.MultiSelect = false;
        _startupGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _startupGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Location", FillWeight = 22 });
        _startupGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 20 });
        _startupGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Command", FillWeight = 58 });

        page.Controls.Add(_startupGrid);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_startupGrid.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = LoadStartupAsync();
            }
        };
        return page;
    }

    private async Task LoadStartupAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.StartupList);
            var list = response.As<StartupListDto>() ?? throw new InvalidDataException("Invalid startup list");
            _startupGrid.Rows.Clear();
            foreach (var entry in list.Entries)
            {
                var index = _startupGrid.Rows.Add(
                    entry.Location,
                    entry.Name.Length == 0 ? "(Default)" : entry.Name,
                    entry.Command);
                _startupGrid.Rows[index].Tag = entry;
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void DeleteStartupEntry(object? sender, EventArgs e)
    {
        if (_startupGrid.SelectedRows.Count == 0 || _startupGrid.SelectedRows[0].Tag is not StartupEntryDto entry)
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Remove startup entry '{entry.Name}'?\n\n{entry.Command}",
                "Confirm",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.StartupDelete, new { location = entry.Location, name = entry.Name, command = entry.Command });
            await LoadStartupAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }
}
