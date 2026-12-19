namespace RemoteAdmin.Client;

/// <summary>Clipboard access through xclip (X11) or wl-clipboard (Wayland).</summary>
internal static class ClipboardTools
{
    public static string GetText()
    {
        try
        {
            if (Platform.IsMac && Platform.HasTool("pbpaste"))
            {
                var (exitCode, output) = Platform.Exec("pbpaste", Array.Empty<string>(), timeoutMs: 5000);
                return exitCode == 0 ? output : "";
            }

            if (Platform.IsWayland && Platform.HasTool("wl-paste"))
            {
                var (exitCode, output) = Platform.Exec("wl-paste", new[] { "--no-newline" }, timeoutMs: 5000);
                return exitCode == 0 ? output : "";
            }

            if (Platform.HasTool("xclip"))
            {
                var (exitCode, output) = Platform.Exec("xclip", new[] { "-selection", "clipboard", "-o" }, timeoutMs: 5000);
                return exitCode == 0 ? output : "";
            }

            if (Platform.HasTool("xsel"))
            {
                var (exitCode, output) = Platform.Exec("xsel", new[] { "--clipboard", "--output" }, timeoutMs: 5000);
                return exitCode == 0 ? output : "";
            }
        }
        catch
        {
            // No clipboard available (headless session).
        }

        return "";
    }

    public static void SetText(string text)
    {
        if (Platform.IsMac && Platform.HasTool("pbcopy"))
        {
            Platform.Exec("pbcopy", Array.Empty<string>(), stdin: text, timeoutMs: 5000);
            return;
        }

        if (Platform.IsWayland && Platform.HasTool("wl-copy"))
        {
            Platform.Exec("wl-copy", Array.Empty<string>(), stdin: text, timeoutMs: 5000);
            return;
        }

        if (Platform.HasTool("xclip"))
        {
            Platform.Exec("xclip", new[] { "-selection", "clipboard" }, stdin: text, timeoutMs: 5000);
            return;
        }

        if (Platform.HasTool("xsel"))
        {
            Platform.Exec("xsel", new[] { "--clipboard", "--input" }, stdin: text, timeoutMs: 5000);
            return;
        }

        throw new NotSupportedException("No clipboard tool found (install xclip or wl-clipboard).");
    }
}
