namespace RemoteAdmin.Server;

/// <summary>Applies a consistent dark or light look to a WinForms control tree.</summary>
internal static class Theme
{
    public static bool IsDark { get; private set; } = true;

    public static Color Back => IsDark ? Color.FromArgb(30, 30, 34) : SystemColors.Control;
    public static Color Surface => IsDark ? Color.FromArgb(42, 42, 48) : SystemColors.Window;
    public static Color SurfaceAlt => IsDark ? Color.FromArgb(54, 54, 62) : SystemColors.ControlLight;
    public static Color TextColor => IsDark ? Color.FromArgb(232, 232, 238) : SystemColors.ControlText;
    public static Color MutedText => IsDark ? Color.FromArgb(158, 158, 170) : SystemColors.GrayText;

    private static Color? _accent;

    public static Color Accent => _accent ?? (IsDark ? Color.FromArgb(0, 160, 210) : Color.FromArgb(0, 102, 153));

    public static void SetAccent(Color? accent) => _accent = accent;
    public static Color Border => IsDark ? Color.FromArgb(72, 72, 82) : SystemColors.ControlDark;
    public static Color InputBack => IsDark ? Color.FromArgb(24, 24, 28) : SystemColors.Window;

    public static void SetDark(bool dark) => IsDark = dark;

    /// <summary>Reads the Windows "apps" theme (dark when AppsUseLightTheme is 0).</summary>
    public static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme") ?? 0) == 0;
        }
        catch
        {
            return true;
        }
    }

    public static void Toggle() => IsDark = !IsDark;

    public static void Apply(Control root)
    {
        foreach (Control child in root.Controls)
        {
            Apply(child);
        }

        Style(root);
    }

    private static void Style(Control control)
    {
        switch (control)
        {
            case DataGridView grid:
                StyleGrid(grid);
                break;

            case TabControl tabs:
                StyleTabs(tabs);
                break;

            case ContextMenuStrip menu:
                StyleMenu(menu);
                break;

            case StatusStrip status:
                status.BackColor = Surface;
                status.ForeColor = TextColor;
                foreach (ToolStripItem item in status.Items)
                {
                    item.ForeColor = TextColor;
                }

                break;

            case ListView list:
                list.BackColor = Surface;
                list.ForeColor = TextColor;
                break;

            case ListBox list:
                list.BackColor = Surface;
                list.ForeColor = TextColor;
                break;

            case RichTextBox rich:
                rich.BackColor = InputBack;
                rich.ForeColor = TextColor;
                break;

            case TextBox text:
                text.BackColor = InputBack;
                text.ForeColor = TextColor;
                text.BorderStyle = BorderStyle.FixedSingle;
                break;

            case ComboBox combo:
                combo.BackColor = InputBack;
                combo.ForeColor = TextColor;
                combo.FlatStyle = IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                break;

            case NumericUpDown numeric:
                numeric.BackColor = InputBack;
                numeric.ForeColor = TextColor;
                break;

            case Button button:
                button.FlatStyle = IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                button.BackColor = SurfaceAlt;
                button.ForeColor = TextColor;
                button.UseVisualStyleBackColor = !IsDark;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = IsDark ? Color.FromArgb(72, 72, 84) : SystemColors.ControlLight;
                break;

            case CheckBox or RadioButton:
                control.BackColor = Color.Transparent;
                control.ForeColor = TextColor;
                break;

            case Label label:
                label.BackColor = Color.Transparent;
                label.ForeColor = label.Tag as string == "muted" ? MutedText : TextColor;
                break;

            case GroupBox group:
                group.BackColor = Back;
                group.ForeColor = TextColor;
                break;

            case SplitContainer split:
                split.BackColor = Border;
                split.Panel1.BackColor = Back;
                split.Panel2.BackColor = Back;
                split.ForeColor = TextColor;
                break;

            case TabPage page:
                page.BackColor = Back;
                page.ForeColor = TextColor;
                break;

            case PictureBox:
                // Video surface stays black.
                break;

            case Form or UserControl or Panel or FlowLayoutPanel or TableLayoutPanel:
                control.BackColor = Back;
                control.ForeColor = TextColor;
                break;
        }
    }

    private static void StyleGrid(DataGridView grid)
    {
        grid.EnableHeadersVisualStyles = false;
        grid.BackgroundColor = Surface;
        grid.GridColor = Border;
        grid.BorderStyle = BorderStyle.None;

        grid.ColumnHeadersDefaultCellStyle.BackColor = SurfaceAlt;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = TextColor;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = SurfaceAlt;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = TextColor;

        grid.RowHeadersDefaultCellStyle.BackColor = SurfaceAlt;
        grid.RowHeadersDefaultCellStyle.ForeColor = TextColor;

        grid.DefaultCellStyle.BackColor = Surface;
        grid.DefaultCellStyle.ForeColor = TextColor;
        grid.DefaultCellStyle.SelectionBackColor = IsDark ? Color.FromArgb(0, 110, 145) : SystemColors.Highlight;
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
    }

    private static void StyleTabs(TabControl tabs)
    {
        tabs.BackColor = Surface;
        tabs.ForeColor = TextColor;

        if (!IsDark)
        {
            tabs.DrawMode = TabDrawMode.Normal;
            tabs.DrawItem -= DrawDarkTab;
            return;
        }

        tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
        tabs.DrawItem -= DrawDarkTab;
        tabs.DrawItem += DrawDarkTab;
    }

    private static void DrawDarkTab(object? sender, DrawItemEventArgs e)
    {
        if (sender is not TabControl tabs || e.Index < 0 || e.Index >= tabs.TabPages.Count)
        {
            return;
        }

        var rectangle = tabs.GetTabRect(e.Index);
        using (var background = new SolidBrush(e.Index == tabs.SelectedIndex
                   ? Color.FromArgb(62, 62, 72)
                   : Color.FromArgb(40, 40, 46)))
        {
            e.Graphics.FillRectangle(background, rectangle);
        }

        TextRenderer.DrawText(
            e.Graphics,
            tabs.TabPages[e.Index].Text,
            tabs.Font,
            rectangle,
            TextColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static void StyleMenu(ContextMenuStrip menu)
    {
        menu.BackColor = Surface;
        menu.ForeColor = TextColor;
        menu.RenderMode = ToolStripRenderMode.Professional;
        menu.Renderer = IsDark
            ? new ToolStripProfessionalRenderer(new DarkColorTable())
            : new ToolStripProfessionalRenderer();
        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = TextColor;
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Accent;
        public override Color MenuItemSelected => SurfaceAlt;
        public override Color MenuItemSelectedGradientBegin => SurfaceAlt;
        public override Color MenuItemSelectedGradientEnd => SurfaceAlt;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
    }
}
