namespace RemoteAdmin.Server;

// Shell tab: several concurrent interactive shells, one sub-tab each.
public sealed partial class ClientTab
{
    private readonly TabControl _shellTabs = new() { Dock = DockStyle.Fill };
    private readonly List<ShellView> _shellViews = new();
    private readonly SplitContainer _shellSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
    private ShellView? _splitShellView;

    private TabPage CreateShellTab()
    {
        var page = new TabPage("Shell");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };

        var add = new Button { Text = "New shell", Width = 90 };
        add.Click += (_, _) => AddShellView();

        var close = new Button { Text = "Close shell", Width = 90 };
        close.Click += (_, _) => CloseShellView(_shellTabs.SelectedTab);

        var searchAll = new Button { Text = "Search all…", Width = 90 };
        searchAll.Click += (_, _) => SearchAllShells();

        var history = new Button { Text = "History…", Width = 80 };
        history.Click += (_, _) => SearchGlobalHistory();

        var split = new Button { Text = "Split", Width = 60 };
        split.Click += (_, _) => ToggleSplitView();

        toolbar.Controls.Add(add);
        toolbar.Controls.Add(close);
        toolbar.Controls.Add(searchAll);
        toolbar.Controls.Add(history);
        toolbar.Controls.Add(split);

        _shellSplit.Panel2Collapsed = true;
        _shellSplit.Panel1.Controls.Add(_shellTabs);
        page.Controls.Add(_shellSplit);
        page.Controls.Add(toolbar);

        var shellTabMenu = new ContextMenuStrip();
        shellTabMenu.Items.Add("Rename…", null, (_, _) =>
        {
            if (_shellTabs.SelectedTab is not { } selected)
            {
                return;
            }

            var name = PromptForm.Show(FindForm(), "Rename shell tab", "Name:", selected.Text);
            if (!string.IsNullOrWhiteSpace(name))
            {
                selected.Text = name.Trim();
                SaveShellTabs();
            }
        });
        shellTabMenu.Items.Add("Close", null, (_, _) => CloseShellView(_shellTabs.SelectedTab));
        _shellTabs.ContextMenuStrip = shellTabMenu;

        var saved = LoadShellTabs();
        if (saved.Count == 0)
        {
            AddShellView();
        }
        else
        {
            foreach (var name in saved)
            {
                AddShellView(name);
            }
        }

        return page;
    }

    private string ShellTabsPath => Path.Combine(
        AppContext.BaseDirectory,
        "shell-tabs",
        (_connection.Hello?.Name ?? "unknown").Replace('\\', '_').Replace('/', '_') + ".json");

    private List<string> LoadShellTabs()
    {
        try
        {
            return File.Exists(ShellTabsPath)
                ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ShellTabsPath)) ?? new List<string>()
                : new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private void SaveShellTabs()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ShellTabsPath)!);
            File.WriteAllText(ShellTabsPath, System.Text.Json.JsonSerializer.Serialize(
                _shellTabs.TabPages.Cast<TabPage>().Select(page => page.Text).ToList(),
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Best effort.
        }
    }

    private void AddShellView(string? name = null)
    {
        var view = new ShellView(_connection) { Dock = DockStyle.Fill };
        var page = new TabPage(name ?? $"Shell {_shellTabs.TabCount + 1}");
        page.Controls.Add(view);
        _shellTabs.TabPages.Add(page);
        _shellTabs.SelectedTab = page;
        _shellViews.Add(view);
        SaveShellTabs();
    }

    private void CloseShellView(TabPage? page)
    {
        if (page is null)
        {
            return;
        }

        if (page.Controls.OfType<ShellView>().FirstOrDefault() is { } view)
        {
            _shellViews.Remove(view);
        }

        _shellTabs.TabPages.Remove(page);
        page.Dispose();
        SaveShellTabs();
    }

    /// <summary>Searches every shell output of this client for a text.</summary>
    private void SearchAllShells()
    {
        var query = PromptForm.Show(FindForm(), "Search all shells", "Text:");
        if (string.IsNullOrEmpty(query))
        {
            return;
        }

        var rows = new List<string[]>();
        foreach (var view in _shellViews)
        {
            var name = (view.Parent as TabPage)?.Text ?? "shell";
            var lines = view.OutputText.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                rows.Add(new[] { name, (i + 1).ToString(), lines[i].Trim() });
                if (rows.Count >= 500)
                {
                    break;
                }
            }

            if (rows.Count >= 500)
            {
                break;
            }
        }

        using var dialog = new TextListForm($"Search '{query}' in all shells", new[] { "Shell", "Line", "Text" }, rows.ToArray());
        dialog.ShowDialog(FindForm());
    }

    /// <summary>Searches the saved command history of every client (history folder).</summary>
    private void SearchGlobalHistory()
    {
        var query = PromptForm.Show(FindForm(), "Search command history", "Text (empty = everything):", "");
        if (query is null)
        {
            return;
        }

        var rows = new List<string[]>();
        var folder = Path.Combine(AppContext.BaseDirectory, "history");
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.GetFiles(folder, "*.txt").OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
            {
                var client = Path.GetFileNameWithoutExtension(file);
                try
                {
                    foreach (var line in File.ReadLines(file).Reverse())
                    {
                        if (line.Length == 0
                            || (query.Length > 0 && !line.Contains(query, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

                        rows.Add(new[] { client, line });
                        if (rows.Count >= 1000)
                        {
                            break;
                        }
                    }
                }
                catch
                {
                    // A history file may be locked.
                }

                if (rows.Count >= 1000)
                {
                    break;
                }
            }
        }

        using var dialog = new TextListForm($"History: '{query}'", new[] { "Client", "Command" }, rows.ToArray());
        dialog.ShowDialog(FindForm());
    }

    /// <summary>Shows a second shell side by side with the tabbed ones.</summary>
    private void ToggleSplitView()
    {
        if (_shellSplit.Panel2Collapsed)
        {
            if (_splitShellView is null)
            {
                _splitShellView = new ShellView(_connection) { Dock = DockStyle.Fill };
                _shellSplit.Panel2.Controls.Add(_splitShellView);
            }

            _shellSplit.Panel2Collapsed = false;
            _shellSplit.SplitterDistance = Math.Max(120, _shellSplit.Width / 2);
        }
        else
        {
            _shellSplit.Panel2Collapsed = true;
        }
    }

    private void CleanupShell()    {
        foreach (var view in _shellViews.ToArray())
        {
            view.Dispose();
        }

        _shellViews.Clear();
        _splitShellView?.Dispose();
        _splitShellView = null;
    }
}
