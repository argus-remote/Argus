using System.Runtime.InteropServices;

namespace RemoteAdmin.Server;

/// <summary>Creates or removes the Start menu Startup folder shortcut.</summary>
public static class ShortcutHelper
{
    public static string StartupFolder => Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    public static string StartupShortcutPath(string name) => Path.Combine(StartupFolder, name + ".lnk");

    public static void SetStartupShortcut(string name, bool enabled, string targetPath, int windowStyle = 1) =>
        SetShortcut(StartupFolder, name, enabled, targetPath, windowStyle);

    /// <summary>Creates or removes a .lnk in the given folder (also used by tests).</summary>
    public static void SetShortcut(string folder, string name, bool enabled, string targetPath, int windowStyle = 1)
    {
        var shortcutPath = Path.Combine(folder, name + ".lnk");
        if (!enabled)
        {
            if (File.Exists(shortcutPath))
            {
                File.Delete(shortcutPath);
            }

            return;
        }

        Directory.CreateDirectory(folder);
        CreateShortcut(shortcutPath, targetPath, windowStyle);
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, int windowStyle)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
                        ?? throw new InvalidOperationException("WScript.Shell is not available");

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            dynamic dynamicShell = shell!;
            shortcut = dynamicShell.CreateShortcut(shortcutPath);
            dynamic dynamicShortcut = shortcut!;
            dynamicShortcut.TargetPath = targetPath;
            dynamicShortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? "";
            dynamicShortcut.WindowStyle = windowStyle;
            dynamicShortcut.Description = Path.GetFileNameWithoutExtension(shortcutPath);
            dynamicShortcut.Save();
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
            {
                Marshal.FinalReleaseComObject(shortcut);
            }

            if (shell is not null && Marshal.IsComObject(shell))
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
