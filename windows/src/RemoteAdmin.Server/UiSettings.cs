namespace RemoteAdmin.Server;

/// <summary>UI preferences applied when controls are created (set at startup from server.json).</summary>
internal static class UiSettings
{
    public static TabAlignment TabAlignment { get; set; } = TabAlignment.Top;

    public static bool Compact { get; set; }

    /// <summary>Touch mode: bigger controls for tablets.</summary>
    public static bool Touch { get; set; }

    /// <summary>Enlarges the controls of a built tree for finger use (tablets).</summary>
    public static void ApplyTouch(Control root)
    {
        foreach (Control child in root.Controls)
        {
            ApplyTouch(child);
        }

        root.Margin = new Padding(root.Margin.Left + 2, root.Margin.Top + 2, root.Margin.Right + 2, root.Margin.Bottom + 2);
        switch (root)
        {
            case Button button:
                button.AutoSize = false;
                button.Height = Math.Max(button.Height, 34);
                button.Width = Math.Max(button.Width, 90);
                button.Padding = new Padding(6, 4, 6, 4);
                break;

            case CheckBox or RadioButton:
                root.Padding = new Padding(root.Padding.Left + 4, root.Padding.Top + 2, root.Padding.Right + 4, root.Padding.Bottom + 2);
                break;

            case TextBox or ComboBox or NumericUpDown:
                root.Height = Math.Max(root.Height, 30);
                break;

            case TabControl tabs:
                tabs.ItemSize = new Size(tabs.ItemSize.Width, Math.Max(tabs.ItemSize.Height, 26));
                break;

            case DataGridView grid:
                grid.RowTemplate.Height = Math.Max(grid.RowTemplate.Height, 30);
                break;

            case ListView list:
                list.Font = new Font(list.Font.FontFamily, list.Font.Size + 1.5f);
                break;
        }
    }

    /// <summary>Reduces paddings and margins of a built control tree (compact density).</summary>
    public static void ApplyCompact(Control root)
    {
        foreach (Control child in root.Controls)
        {
            ApplyCompact(child);
        }

        root.Margin = new Padding(root.Margin.Left / 2, root.Margin.Top / 2, root.Margin.Right / 2, root.Margin.Bottom / 2);
        if (root is Label or CheckBox or RadioButton)
        {
            root.Padding = new Padding(root.Padding.Left / 2, Math.Min(root.Padding.Top, 3), root.Padding.Right / 2, root.Padding.Bottom / 2);
            if (root.Font.Size > 8.5f)
            {
                root.Font = new Font(root.Font.FontFamily, root.Font.Size - 1f);
            }
        }
    }
}
