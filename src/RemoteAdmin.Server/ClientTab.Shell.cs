namespace RemoteAdmin.Server;

// Shell tab: several concurrent interactive shells, one sub-tab each.
public sealed partial class ClientTab
{
    private readonly TabControl _shellTabs = new() { Dock = DockStyle.Fill };
    private readonly List<ShellView> _shellViews = new();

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

        toolbar.Controls.Add(add);
        toolbar.Controls.Add(close);
        toolbar.Controls.Add(searchAll);

        page.Controls.Add(_shellTabs);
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
            }
        });
        shellTabMenu.Items.Add("Close", null, (_, _) => CloseShellView(_shellTabs.SelectedTab));
        _shellTabs.ContextMenuStrip = shellTabMenu;

        AddShellView();
        return page;
    }

    private void AddShellView()
    {
        var view = new ShellView(_connection) { Dock = DockStyle.Fill };
        var page = new TabPage($"Shell {_shellTabs.TabCount + 1}");
        page.Controls.Add(view);
        _shellTabs.TabPages.Add(page);
        _shellTabs.SelectedTab = page;
        _shellViews.Add(view);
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

    private void CleanupShell()    {
        foreach (var view in _shellViews.ToArray())
        {
            view.Dispose();
        }

        _shellViews.Clear();
    }
}
