namespace RemoteAdmin.Server;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetDefaultFont(new Font("Segoe UI", 9.5f));
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
