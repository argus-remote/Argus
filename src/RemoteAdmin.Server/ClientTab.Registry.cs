using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Registry browser/editor: navigate keys, filter, and create, edit or delete values.
public sealed partial class ClientTab
{
    private readonly ComboBox _registryHive = new();
    private readonly TextBox _registryPath = new();
    private readonly TextBox _registryFilter = new();
    private readonly ListBox _registrySubKeys = new();
    private readonly DataGridView _registryValues = new();
    private string[] _registrySubKeyCache = Array.Empty<string>();
    private RegistryValueDto[] _registryValueCache = Array.Empty<RegistryValueDto>();

    private TabPage CreateRegistryTab()
    {
        var page = new TabPage("Registry");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

        _registryHive.DropDownStyle = ComboBoxStyle.DropDownList;
        _registryHive.Width = 160;
        _registryHive.Margin = new Padding(0, 0, 6, 0);
        _registryHive.Items.AddRange(new object[]
        {
            "HKEY_CURRENT_USER",
            "HKEY_LOCAL_MACHINE",
            "HKEY_CLASSES_ROOT",
            "HKEY_USERS",
            "HKEY_CURRENT_CONFIG"
        });
        _registryHive.SelectedIndex = 0;

        _registryPath.Width = 360;
        _registryPath.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _ = LoadRegistryAsync();
            }
        };

        var go = new Button { Text = "Go", Width = 55 };
        go.Click += (_, _) => _ = LoadRegistryAsync();

        var up = new Button { Text = "Up", Width = 55 };
        up.Click += (_, _) =>
        {
            var path = _registryPath.Text.Trim();
            var index = path.LastIndexOf('\\');
            _registryPath.Text = index > 0 ? path[..index] : "";
            _ = LoadRegistryAsync();
        };

        _registryFilter.Width = 160;
        _registryFilter.PlaceholderText = "Filter…";
        _registryFilter.TextChanged += (_, _) => ApplyRegistryFilter();

        var search = new Button { Text = "Search…", Width = 75 };
        search.Click += (_, _) => _ = SearchRegistryAsync();

        toolbar.Controls.AddRange(new Control[] { _registryHive, _registryPath, go, up, _registryFilter, search });

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, WrapContents = false };
        var newKey = new Button { Text = "New key", Width = 80 };
        newKey.Click += NewRegistryKey;
        var deleteKey = new Button { Text = "Delete key", Width = 85 };
        deleteKey.Click += DeleteRegistryKey;
        var newValue = new Button { Text = "New value", Width = 85 };
        newValue.Click += NewRegistryValue;
        var editValue = new Button { Text = "Edit value", Width = 85 };
        editValue.Click += EditRegistryValue;
        var deleteValue = new Button { Text = "Delete value", Width = 90 };
        deleteValue.Click += DeleteRegistryValue;
        actions.Controls.AddRange(new Control[] { newKey, deleteKey, newValue, editValue, deleteValue });

        _registrySubKeys.Dock = DockStyle.Fill;
        _registrySubKeys.DoubleClick += (_, _) =>
        {
            if (_registrySubKeys.SelectedItem is not string name)
            {
                return;
            }

            var path = _registryPath.Text.Trim();
            _registryPath.Text = path.Length == 0 ? name : path + "\\" + name;
            _ = LoadRegistryAsync();
        };

        _registryValues.Dock = DockStyle.Fill;
        _registryValues.ReadOnly = true;
        _registryValues.AllowUserToAddRows = false;
        _registryValues.AllowUserToDeleteRows = false;
        _registryValues.RowHeadersVisible = false;
        _registryValues.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _registryValues.MultiSelect = false;
        _registryValues.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _registryValues.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 30 });
        _registryValues.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Type", FillWeight = 20 });
        _registryValues.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Data", FillWeight = 50 });
        _registryValues.CellDoubleClick += (_, _) => EditRegistryValue(null, EventArgs.Empty);

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        split.Controls.Add(_registrySubKeys, 0, 0);
        split.Controls.Add(_registryValues, 1, 0);

        page.Controls.Add(split);
        page.Controls.Add(toolbar);
        page.Controls.Add(actions);

        page.Enter += (_, _) =>
        {
            if (_registrySubKeys.Items.Count == 0 && _registryValues.Rows.Count == 0 && !_connection.IsClosed)
            {
                _ = LoadRegistryAsync();
            }
        };

        return page;
    }

    private string SelectedHive => (string)_registryHive.SelectedItem!;

    private string CurrentRegistryPath => _registryPath.Text.Trim();

    private async Task LoadRegistryAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.RegistryQuery, new { hive = SelectedHive, path = CurrentRegistryPath });
            var key = response.As<RegistryKeyDto>() ?? throw new InvalidDataException("Invalid registry response");
            _registrySubKeyCache = key.SubKeys;
            _registryValueCache = key.Values;
            ApplyRegistryFilter();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SearchRegistryAsync()
    {
        var pattern = PromptForm.Show(FindForm(), "Search registry", "Text to search (value names and data):");
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return;
        }

        try
        {
            var response = await RequestAsync(
                Commands.RegistrySearch,
                new
                {
                    hive = _registryHive.SelectedItem?.ToString() ?? "HKEY_CURRENT_USER",
                    path = _registryPath.Text.Trim(),
                    pattern,
                    maxResults = 300
                },
                300);
            var result = response.As<RegistrySearchResultDto>() ?? throw new InvalidDataException("Invalid search response");
            using var dialog = new TextListForm(
                $"Registry search '{pattern}' - {result.Matches.Length} match(es){(result.Truncated ? " (truncated)" : "")}",
                new[] { "Path", "Name", "Data" },
                result.Matches.Select(match => new[] { match.Path, match.Name, match.Data }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ApplyRegistryFilter()
    {
        var text = _registryFilter.Text.Trim();

        _registrySubKeys.BeginUpdate();
        _registrySubKeys.Items.Clear();
        foreach (var name in _registrySubKeyCache)
        {
            if (text.Length == 0 || name.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                _registrySubKeys.Items.Add(name);
            }
        }

        _registrySubKeys.EndUpdate();

        _registryValues.Rows.Clear();
        foreach (var value in _registryValueCache)
        {
            var display = value.Name.Length == 0 ? "(Default)" : value.Name;
            if (text.Length > 0
                && !display.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !value.Data.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var index = _registryValues.Rows.Add(display, value.Type, value.Data);
            _registryValues.Rows[index].Tag = value;
        }
    }

    private async void NewRegistryKey(object? sender, EventArgs e)
    {
        var name = PromptForm.Show(FindForm(), "New registry key", "Key name:");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var path = CurrentRegistryPath.Length == 0
            ? name.Trim()
            : CurrentRegistryPath + "\\" + name.Trim();

        try
        {
            await RequestAsync(Commands.RegistryCreateKey, new { hive = SelectedHive, path });
            await LoadRegistryAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void DeleteRegistryKey(object? sender, EventArgs e)
    {
        var path = CurrentRegistryPath;
        if (path.Length == 0)
        {
            MessageBox.Show(FindForm(), "Select a key below a hive root first.", "RemoteAdmin", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(FindForm(), $"Delete registry key '{path}' and all of its subkeys?", "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.RegistryDeleteKey, new { hive = SelectedHive, path });
            var index = path.LastIndexOf('\\');
            _registryPath.Text = index > 0 ? path[..index] : "";
            await LoadRegistryAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void NewRegistryValue(object? sender, EventArgs e)
    {
        using var dialog = new RegistryValueDialog("", "REG_SZ", "", false);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || string.IsNullOrEmpty(dialog.ValueName))
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.RegistryWrite, new
            {
                hive = SelectedHive,
                path = CurrentRegistryPath,
                name = dialog.ValueName,
                type = dialog.ValueType,
                data = dialog.ValueData
            });
            await LoadRegistryAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void EditRegistryValue(object? sender, EventArgs e)
    {
        if (_registryValues.SelectedRows.Count == 0 || _registryValues.SelectedRows[0].Tag is not RegistryValueDto value)
        {
            return;
        }

        using var dialog = new RegistryValueDialog(value.Name, value.Type, value.Data, true);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.RegistryWrite, new
            {
                hive = SelectedHive,
                path = CurrentRegistryPath,
                name = value.Name,
                type = value.Type,
                data = dialog.ValueData
            });
            await LoadRegistryAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void DeleteRegistryValue(object? sender, EventArgs e)
    {
        if (_registryValues.SelectedRows.Count == 0 || _registryValues.SelectedRows[0].Tag is not RegistryValueDto value)
        {
            return;
        }

        var display = value.Name.Length == 0 ? "(Default)" : value.Name;
        if (MessageBox.Show(FindForm(), $"Delete registry value '{display}'?", "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.RegistryDeleteValue, new { hive = SelectedHive, path = CurrentRegistryPath, name = value.Name });
            await LoadRegistryAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }
}
