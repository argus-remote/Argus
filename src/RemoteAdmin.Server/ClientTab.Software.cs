using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Installed software inventory with a filter and uninstall-command details.
public sealed partial class ClientTab
{
    private readonly DataGridView _softwareGrid = new();
    private readonly TextBox _softwareFilter = new();
    private readonly TextBox _softwareDetails = new();
    private readonly Dictionary<string, string> _softwareBaseline = new(StringComparer.OrdinalIgnoreCase);

    private sealed record SoftwareBaseline(string SavedAt, Dictionary<string, string> Entries);

    /// <summary>Baseline (name -> version) of the software inventory, one file per machine.</summary>
    private string SoftwareBaselinePath => Path.Combine(
        AppContext.BaseDirectory,
        "software-baseline-"
        + string.Concat((_connection.Hello?.Name ?? "agent").Select(character => char.IsLetterOrDigit(character) ? character : '-'))
        + ".json");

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

        var baseline = new Button { Text = "Set baseline", Width = 100 };
        baseline.Click += (_, _) => SaveSoftwareBaseline();

        toolbar.Controls.AddRange(new Control[] { refresh, _softwareFilter, uninstall, baseline });

        _softwareGrid.Dock = DockStyle.Fill;
        _softwareGrid.ReadOnly = true;
        _softwareGrid.AllowUserToAddRows = false;
        _softwareGrid.AllowUserToDeleteRows = false;
        _softwareGrid.AllowUserToResizeRows = false;
        _softwareGrid.RowHeadersVisible = false;
        _softwareGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _softwareGrid.MultiSelect = true;
        _softwareGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 38 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Version", FillWeight = 12 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Publisher", FillWeight = 28 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Installed", FillWeight = 12 });
        _softwareGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Δ", FillWeight = 8 });
        _softwareGrid.SelectionChanged += (_, _) => UpdateSoftwareDetails();

        _softwareDetails.Dock = DockStyle.Bottom;
        _softwareDetails.Height = 46;
        _softwareDetails.Multiline = true;
        _softwareDetails.ReadOnly = true;
        _softwareDetails.ScrollBars = ScrollBars.Vertical;
        _softwareDetails.Font = new Font("Consolas", 9f);
        LoadSoftwareBaseline();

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
            var newCount = 0;
            var upgradedCount = 0;
            foreach (var entry in list.Entries)
            {
                var delta = "";
                if (_softwareBaseline.Count > 0)
                {
                    if (!_softwareBaseline.TryGetValue(entry.Name, out var knownVersion))
                    {
                        delta = "new";
                        newCount++;
                    }
                    else if (!string.Equals(knownVersion, entry.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        delta = "upgraded";
                        upgradedCount++;
                    }
                }

                var index = _softwareGrid.Rows.Add(entry.Name, entry.Version, entry.Publisher, entry.InstallDate, delta);
                _softwareGrid.Rows[index].Tag = entry;
                if (delta == "new")
                {
                    _softwareGrid.Rows[index].DefaultCellStyle.ForeColor = Color.ForestGreen;
                }
                else if (delta == "upgraded")
                {
                    _softwareGrid.Rows[index].DefaultCellStyle.ForeColor = Color.DarkOrange;
                }
            }

            ApplySoftwareFilter();
            _softwareDetails.Text = $"{list.Entries.Length} installed program(s)"
                                    + (_softwareBaseline.Count > 0
                                        ? $" - since baseline: {newCount} new, {upgradedCount} upgraded"
                                        : " - no baseline yet (Set baseline tracks changes)");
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
        var entries = _softwareGrid.SelectedRows.Cast<DataGridViewRow>()
            .Select(row => row.Tag as SoftwareEntryDto)
            .Where(entry => entry is not null && entry.UninstallString.Length > 0)
            .Select(entry => entry!)
            .ToArray();
        if (entries.Length == 0)
        {
            if (_softwareGrid.SelectedRows.Count == 0)
            {
                return;
            }

            MessageBox.Show(FindForm(), "The selected entries have no uninstall command.", "Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var question = entries.Length == 1
            ? $"Uninstall {entries[0].Name}?\n\nThe uninstaller runs on the target machine:\n{entries[0].UninstallString}"
            : $"Uninstall {entries.Length} programs?\n\n{string.Join("\n", entries.Select(entry => "  " + entry.Name))}\n\nThe uninstallers run one by one on the target machine.";
        if (MessageBox.Show(
                FindForm(),
                question,
                "Uninstall software",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        var errors = new List<string>();
        foreach (var entry in entries)
        {
            try
            {
                await RequestAsync(Commands.AdminSoftwareUninstall, new { command = entry.UninstallString }, 60);
            }
            catch (Exception exception)
            {
                errors.Add($"{entry.Name}: {exception.Message}");
            }
        }

        _softwareDetails.Text = $"{entries.Length - errors.Count} uninstall(s) started.";
        if (errors.Count > 0)
        {
            ShowError(new InvalidOperationException(string.Join(Environment.NewLine, errors)));
        }

        await LoadSoftwareAsync();
    }

    private void LoadSoftwareBaseline()
    {
        _softwareBaseline.Clear();
        try
        {
            if (!File.Exists(SoftwareBaselinePath))
            {
                return;
            }

            var baseline = System.Text.Json.JsonSerializer.Deserialize<SoftwareBaseline>(File.ReadAllText(SoftwareBaselinePath));
            if (baseline is null)
            {
                return;
            }

            foreach (var (name, version) in baseline.Entries)
            {
                _softwareBaseline[name] = version;
            }
        }
        catch
        {
            // A malformed baseline is ignored.
        }
    }

    /// <summary>Stores the current inventory as the reference for the delta column.</summary>
    private void SaveSoftwareBaseline()
    {
        try
        {
            var entries = _softwareGrid.Rows.Cast<DataGridViewRow>()
                .Select(row => row.Tag as SoftwareEntryDto)
                .Where(entry => entry is not null)
                .GroupBy(entry => entry!.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First()!.Version, StringComparer.OrdinalIgnoreCase);
            File.WriteAllText(
                SoftwareBaselinePath,
                System.Text.Json.JsonSerializer.Serialize(new SoftwareBaseline(DateTime.Now.ToString("u"), entries)));
            _softwareBaseline.Clear();
            foreach (var (name, version) in entries)
            {
                _softwareBaseline[name] = version;
            }

            _softwareDetails.Text = $"Baseline saved ({entries.Count} program(s)).";
            _ = LoadSoftwareAsync();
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
