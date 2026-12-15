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

        var config = ServerConfig.Load();
        Localization.Language = config.Language ?? "en";
        RoleContext.ReadOnly = config.ReadOnly;
        if (!string.IsNullOrWhiteSpace(config.AccentColor))
        {
            try
            {
                Theme.SetAccent(System.Drawing.ColorTranslator.FromHtml(config.AccentColor));
            }
            catch
            {
                // Invalid color: keep the default accent.
            }
        }
        if (!string.IsNullOrEmpty(config.DashboardPasswordHash))
        {
            var password = PromptForm.Show(null, "RemoteAdmin Server", "Dashboard password :", password: true);
            if (password is null || ServerConfig.HashPassword(password) != config.DashboardPasswordHash)
            {
                MessageBox.Show("Wrong password.", "RemoteAdmin Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        if (!string.IsNullOrEmpty(config.DashboardTotpSecret))
        {
            var code = PromptForm.Show(null, "RemoteAdmin Server", "Authenticator code :", password: true);
            if (code is null || !Totp.Validate(config.DashboardTotpSecret, code))
            {
                MessageBox.Show("Wrong code.", "RemoteAdmin Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        Application.Run(new MainForm());
    }
}
