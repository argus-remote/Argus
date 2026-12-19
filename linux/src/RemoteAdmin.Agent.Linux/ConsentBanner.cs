namespace RemoteAdmin.Client;

/// <summary>
/// Visible notice shown on the administered machine while its screen is being
/// streamed (the Linux counterpart of the Windows consent banner): a zenity
/// dialog when available, a permanent desktop notification otherwise.
/// </summary>
internal sealed class ConsentBanner : IDisposable
{
    private readonly System.Diagnostics.Process? _process;

    public ConsentBanner(string message)
    {
        if (!Platform.HasDisplay)
        {
            return;
        }

        try
        {
            if (Platform.HasTool("zenity"))
            {
                _process = Platform.StartStreaming("zenity", new[] { "--info", "--title=Argus", "--text=" + message, "--no-wrap" });
            }
            else if (Platform.HasTool("notify-send"))
            {
                Platform.Exec("notify-send", new[] { "-u", "normal", "-t", "0", "Argus", message }, timeoutMs: 5000);
            }
        }
        catch
        {
            // The banner is best effort: never block the session.
        }
    }

    public void Dispose()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(true);
            }
        }
        catch
        {
            // Already exited.
        }

        _process?.Dispose();
    }
}
