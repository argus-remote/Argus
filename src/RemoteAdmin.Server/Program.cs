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
        UiSettings.TabAlignment = (TabAlignment)Math.Clamp(config.TabPosition, 0, 3);
        UiSettings.Compact = config.CompactUi;
        AuditLog.SyslogServer = config.SyslogServer;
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
        var temporaryUsed = false;
        if (!string.IsNullOrEmpty(config.DashboardPasswordHash))
        {
            var password = PromptForm.Show(null, "RemoteAdmin Server", "Dashboard password (or temporary code) :", password: true);
            if (password is null)
            {
                return;
            }

            temporaryUsed = TryUseTemporaryCode(config, password);
            if (!temporaryUsed && ServerConfig.HashPassword(password) != config.DashboardPasswordHash)
            {
                MessageBox.Show("Wrong password.", "RemoteAdmin Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        if (!string.IsNullOrEmpty(config.DashboardTotpSecret) && !temporaryUsed)
        {
            if (ReadTotpLockout() is { } remaining)
            {
                MessageBox.Show(
                    $"Too many wrong 2FA codes. Retry in {Math.Ceiling(remaining.TotalMinutes)} min.",
                    "RemoteAdmin Server",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            var code = PromptForm.Show(null, "RemoteAdmin Server", "Authenticator code, backup code or temporary code :", password: true);
            if (code is null)
            {
                return;
            }

            if (!TryUseTemporaryCode(config, code))
            {
                if (!Totp.Validate(config.DashboardTotpSecret, code))
                {
                    // Single-use backup code, consumed when used.
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)));
                    var index = config.TotpBackupCodeHashes.FindIndex(candidate => string.Equals(candidate, hash, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        RegisterTotpFailure();
                        MessageBox.Show("Wrong code.", "RemoteAdmin Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    config.TotpBackupCodeHashes.RemoveAt(index);
                    config.Save();
                    MessageBox.Show(
                        $"Backup code used - {config.TotpBackupCodeHashes.Count} left.",
                        "RemoteAdmin Server",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                ClearTotpFailures();
            }
        }

        Application.Run(new MainForm());
    }

    /// <summary>Consumes the single-use temporary access code when it matches.</summary>
    private static bool TryUseTemporaryCode(ServerConfig config, string code)
    {
        if (string.IsNullOrEmpty(config.TemporaryAccessCodeHash)
            || !string.Equals(ServerConfig.HashPassword(code.Trim()), config.TemporaryAccessCodeHash, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        config.TemporaryAccessCodeHash = null;
        config.Save();
        MessageBox.Show(
            "Temporary access code used - it is now invalid.",
            "RemoteAdmin Server",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
        return true;
    }

    private static string TotpFailuresPath => Path.Combine(AppContext.BaseDirectory, "totp-failures.txt");

    /// <summary>Returns the remaining lockout time after 5 wrong codes within 15 minutes.</summary>
    private static TimeSpan? ReadTotpLockout()
    {
        try
        {
            if (!File.Exists(TotpFailuresPath))
            {
                return null;
            }

            var parts = File.ReadAllText(TotpFailuresPath).Split('|');
            if (parts.Length != 2
                || !int.TryParse(parts[0], out var count)
                || !long.TryParse(parts[1], out var timestamp))
            {
                return null;
            }

            var elapsed = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestamp;
            if (count >= 5 && elapsed < 900)
            {
                return TimeSpan.FromSeconds(900 - elapsed);
            }
        }
        catch
        {
            // Lockout state is best effort.
        }

        return null;
    }

    private static void RegisterTotpFailure()
    {
        try
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var count = 0;
            if (File.Exists(TotpFailuresPath))
            {
                var parts = File.ReadAllText(TotpFailuresPath).Split('|');
                if (parts.Length == 2
                    && long.TryParse(parts[1], out var previous)
                    && timestamp - previous < 900
                    && int.TryParse(parts[0], out var previousCount))
                {
                    count = previousCount;
                }
            }

            File.WriteAllText(TotpFailuresPath, $"{count + 1}|{timestamp}");
        }
        catch
        {
            // Lockout state is best effort.
        }
    }

    private static void ClearTotpFailures()
    {
        try
        {
            File.Delete(TotpFailuresPath);
        }
        catch
        {
            // Nothing to clean.
        }
    }
}
