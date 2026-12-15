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

        toolbar.Controls.Add(add);
        toolbar.Controls.Add(close);

        page.Controls.Add(_shellTabs);
        page.Controls.Add(toolbar);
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

    private void CleanupShell()
    {
        foreach (var view in _shellViews.ToArray())
        {
            view.Dispose();
        }

        _shellViews.Clear();
    }
}
