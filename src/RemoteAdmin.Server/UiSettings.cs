namespace RemoteAdmin.Server;

/// <summary>UI preferences applied when controls are created (set at startup from server.json).</summary>
internal static class UiSettings
{
    public static TabAlignment TabAlignment { get; set; } = TabAlignment.Top;

    public static bool Compact { get; set; }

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
