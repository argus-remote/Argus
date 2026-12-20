using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteAdmin.Server;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    /// <summary>True in --headless mode: no main window, the browser dashboard is the UI.</summary>
    private static bool _headless;

    [STAThread]
    private static void Main(string[] args)
    {
        _headless = args.Any(argument => string.Equals(argument, "--headless", StringComparison.OrdinalIgnoreCase));
        if (_headless)
        {
            try
            {
                AttachConsole(-1); // reuse the console of the launching shell when there is one
            }
            catch
            {
                // No parent console: the app still runs, just without console output.
            }
        }

        var config = ServerConfig.Load();

        // RunAsAdmin option: restart through UAC so remote administrative actions have full rights.
        // "--no-elevate" keeps the current process as-is (useful for scheduled or headless runs).
        if (config.RunAsAdmin
            && !IsElevated()
            && !args.Any(argument => string.Equals(argument, "--no-elevate", StringComparison.OrdinalIgnoreCase))
            && TryRelaunchAsAdmin(args))
        {
            return;
        }

        Application.SetDefaultFont(new Font("Segoe UI", (float)Math.Clamp(9.5 * config.UiScale, 7, 20)));
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // A UI exception must not take the whole dashboard down: report it and keep running.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) =>
            MessageBox.Show(
                eventArgs.Exception.Message,
                "RemoteAdmin Server",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);

        Localization.Language = config.Language ?? "en";
        RoleContext.ReadOnly = config.ReadOnly;
        UiSettings.TabAlignment = (TabAlignment)Math.Clamp(config.TabPosition, 0, 3);
        UiSettings.Compact = config.CompactUi;
        UiSettings.Touch = config.TouchMode;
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
            var password = _headless
                ? PromptConsole("Dashboard password (or temporary code):", secret: true)
                : PromptForm.Show(null, "RemoteAdmin Server", "Dashboard password (or temporary code) :", password: true);
            if (password is null)
            {
                return;
            }

            temporaryUsed = TryUseTemporaryCode(config, password);
            if (!temporaryUsed && !ServerConfig.HashMatches(ServerConfig.HashPassword(password), config.DashboardPasswordHash))
            {
                if (_headless)
                {
                    Console.WriteLine("Wrong password.");
                }
                else
                {
                    MessageBox.Show("Wrong password.", "RemoteAdmin Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }

                return;
            }
        }

        if (!string.IsNullOrEmpty(config.DashboardTotpSecret) && !temporaryUsed)
        {
            if (ReadTotpLockout() is { } remaining)
            {
                Report(
                    $"Too many wrong 2FA codes. Retry in {Math.Ceiling(remaining.TotalMinutes)} min.",
                    MessageBoxIcon.Warning);
                return;
            }

            var code = _headless
                ? PromptConsole("Authenticator code, backup code or temporary code:", secret: true)
                : PromptForm.Show(null, "RemoteAdmin Server", "Authenticator code, backup code or temporary code :", password: true);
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
                        Report("Wrong code.", MessageBoxIcon.Error);
                        return;
                    }

                    config.TotpBackupCodeHashes.RemoveAt(index);
                    config.Save();
                    Report($"Backup code used - {config.TotpBackupCodeHashes.Count} left.");
                }

                ClearTotpFailures();
            }
        }

        if (_headless)
        {
            var form = new MainForm();
            form.StartHeadless();
            Console.WriteLine("Argus headless server started - the browser dashboard is the UI. Ctrl+C stops it.");
            Application.Run(new ApplicationContext(form));
            return;
        }

        Application.Run(new MainForm());
    }

    /// <summary>True when the current process already runs with administrator rights.</summary>
    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// Restarts the server elevated through UAC (RunAsAdmin option), forwarding the command line.
    /// Returns false when elevation was refused or is unavailable, so the caller keeps running.
    /// </summary>
    private static bool TryRelaunchAsAdmin(string[] args)
    {
        try
        {
            var executable = Environment.ProcessPath ?? Application.ExecutablePath;
            var arguments = new List<string>();

            // Hosted by dotnet.exe: the entry assembly has to be passed explicitly.
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)
                && Assembly.GetEntryAssembly()?.Location is { Length: > 0 } entryAssembly)
            {
                arguments.Add(QuoteArgument(entryAssembly));
            }

            arguments.AddRange(args.Select(QuoteArgument));
            Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = string.Join(' ', arguments),
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            // UAC refused (1223) or not available: keep running without elevation.
            return false;
        }
    }

    private static string QuoteArgument(string argument) =>
        argument.Length > 0 && (argument.Contains(' ') || argument.Contains('"'))
            ? '"' + argument.Replace("\"", "\\\"") + '"'
            : argument;

    /// <summary>Shows a message as a dialog, or on the console in headless mode.</summary>
    private static void Report(string message, MessageBoxIcon icon = MessageBoxIcon.Information)
    {
        if (_headless)
        {
            Console.WriteLine(message);
        }
        else
        {
            MessageBox.Show(message, "RemoteAdmin Server", MessageBoxButtons.OK, icon);
        }
    }

    /// <summary>Console prompt used in headless mode ('*' echo for secrets on a real console).</summary>
    private static string? PromptConsole(string label, bool secret)
    {
        Console.Write(label + " ");
        if (!secret || Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        var builder = new StringBuilder();
        ConsoleKeyInfo key;
        while ((key = Console.ReadKey(true)).Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                    Console.Write("\b \b");
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                builder.Append(key.KeyChar);
                Console.Write('*');
            }
        }

        Console.WriteLine();
        return builder.ToString();
    }

    /// <summary>Consumes the single-use temporary access code when it matches.</summary>
    private static bool TryUseTemporaryCode(ServerConfig config, string code)
    {
        if (string.IsNullOrEmpty(config.TemporaryAccessCodeHash)
            || !ServerConfig.HashMatches(ServerConfig.HashPassword(code.Trim()), config.TemporaryAccessCodeHash))
        {
            return false;
        }

        config.TemporaryAccessCodeHash = null;
        config.Save();
        Report("Temporary access code used - it is now invalid.");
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
