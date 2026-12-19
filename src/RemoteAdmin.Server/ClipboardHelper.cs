namespace RemoteAdmin.Server;

/// <summary>
/// Best-effort clipboard access: SetText throws when another application holds the
/// clipboard open, and a copy action must never take the dashboard down.
/// </summary>
internal static class ClipboardHelper
{
    public static bool SetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
