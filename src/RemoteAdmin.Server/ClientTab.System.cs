using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Hardware/system information plus messages, clipboard, environment, sessions and power actions.
public sealed partial class ClientTab
{
    private readonly TextBox _systemInfo = new();
    private readonly ComboBox _powerDelay = new();

    private TabPage CreateSystemTab()
    {
        var page = new TabPage("System");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true };

        var refresh = new Button { Text = "Refresh", Width = 80 };
        refresh.Click += (_, _) => _ = LoadSystemInfoAsync();

        var message = new Button { Text = "Message…", Width = 85 };
        message.Click += (_, _) => ShowMessageDialog();

        var clipboard = new Button { Text = "Clipboard…", Width = 90 };
        clipboard.Click += (_, _) => ShowClipboardDialog();

        var environment = new Button { Text = "Environment…", Width = 105 };
        environment.Click += (_, _) => ShowEnvironmentDialog();

        var sessions = new Button { Text = "Sessions…", Width = 90 };
        sessions.Click += (_, _) => ShowSessionsDialog();

        var copyInfo = new Button { Text = "Copy info", Width = 80 };        copyInfo.Click += (_, _) =>
        {
            if (_systemInfo.TextLength > 0)
            {
                Clipboard.SetText(_systemInfo.Text);
            }
        };

        var hosts = new Button { Text = "Hosts file", Width = 80 };
        hosts.Click += async (_, _) =>
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
            try
            {
                // Keep a copy on the target before editing.
                await RequestAsync(Commands.FileCopy, new { path, newPath = path + ".bak", overwrite = true }, 30);
                _systemInfo.Text += $"{Environment.NewLine}hosts backed up to hosts.bak";
            }
            catch (Exception exception)
            {
                _systemInfo.Text += $"{Environment.NewLine}hosts backup failed: {exception.Message}";
            }

            OpenEditor(path, false);
        };

        var logoffSession = new Button { Text = "Log off session…", Width = 110 };
        logoffSession.Click += (_, _) => _ = LogoffSessionAsync();

        var license = new Button { Text = "License", Width = 70 };
        license.Click += (_, _) => _ = ShowLicenseAsync();

        var productKey = new Button { Text = "Key", Width = 45 };
        productKey.Click += (_, _) => _ = RevealProductKeyAsync();

        var passwordPolicy = new Button { Text = "Password policy…", Width = 120 };
        passwordPolicy.Click += (_, _) => _ = ShowPasswordPolicyAsync();

        var editEnv = new Button { Text = "Edit env var…", Width = 105 };
        editEnv.Click += (_, _) => _ = EditEnvironmentVariableAsync();

        var deleteEnv = new Button { Text = "Delete env var…", Width = 115 };
        deleteEnv.Click += (_, _) => _ = DeleteEnvironmentVariableAsync();

        _powerDelay.DropDownStyle = ComboBoxStyle.DropDownList;
        _powerDelay.Items.AddRange(new object[] { "Now", "30 s", "60 s", "5 min" });
        _powerDelay.SelectedIndex = 0;
        _powerDelay.Width = 70;

        var lockMachine = new Button { Text = "Lock", Width = 60 };
        lockMachine.Click += (_, _) => _ = PowerAsync("lock", null);

        var logoff = new Button { Text = "Log off", Width = 70 };
        logoff.Click += (_, _) => _ = PowerAsync("logoff", "Log off the remote user?");

        var restart = new Button { Text = "Restart", Width = 70 };
        restart.Click += (_, _) => _ = PowerAsync("restart", "Restart the remote computer?");

        var shutdown = new Button { Text = "Shut down", Width = 75 };
        shutdown.Click += (_, _) => _ = PowerAsync("shutdown", "Shut down the remote computer?");

        var cancel = new Button { Text = "Cancel shutdown", Width = 105 };
        cancel.Click += (_, _) => _ = PowerAsync("cancel", null);

        var shutdownAt = new Button { Text = "Shutdown at…", Width = 105 };
        shutdownAt.Click += (_, _) => _ = ScheduleShutdownAsync();

        toolbar.Controls.AddRange(new Control[]
        {
            refresh, message, clipboard, environment, sessions, copyInfo, hosts, logoffSession, license, passwordPolicy, editEnv, deleteEnv,
            _powerDelay, lockMachine, logoff, restart, shutdown, shutdownAt, cancel
        });

        _systemInfo.Dock = DockStyle.Fill;
        _systemInfo.Multiline = true;
        _systemInfo.ReadOnly = true;
        _systemInfo.ScrollBars = ScrollBars.Vertical;
        _systemInfo.Font = new Font("Consolas", 10f);
        _systemInfo.BorderStyle = BorderStyle.None;

        page.Controls.Add(_systemInfo);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_systemInfo.TextLength == 0 && !_connection.IsClosed)
            {
                _ = LoadSystemInfoAsync();
            }
        };

        return page;
    }

    private async Task LoadSystemInfoAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.SystemHardware, timeoutSeconds: 60);
            var info = response.As<HardwareInfoDto>() ?? throw new InvalidDataException("Invalid hardware info");
            var uptime = TimeSpan.FromSeconds(info.UptimeSeconds);
            var lines = new List<string>
            {
                $"Machine        : {info.MachineName}",
                $"User           : {info.UserDomain}\\{info.UserName} ({(info.IsElevated ? "elevated" : "standard rights")})",
                $"Operating sys. : {info.OsDescription}",
                $"Version        : {info.OsVersion}",
                $"Architecture   : {info.Architecture}",
                $"CPU            : {info.CpuName}",
                $"Processors     : {info.ProcessorCount}",
                $"Memory         : {FormatSize(info.RamTotalBytes - info.RamAvailableBytes)} used / {FormatSize(info.RamTotalBytes)} total ({FormatSize(info.RamAvailableBytes)} free)",
                $"GPUs           : {(info.Gpus.Length == 0 ? "n/a" : string.Join(", ", info.Gpus))}",
                $"Monitors       : {string.Join(" | ", info.Monitors)}",
                $"Uptime         : {uptime.Days}d {uptime.Hours}h {uptime.Minutes}m",
                $"Address        : {_connection.RemoteAddress}",
                "",
                "Drives:"
            };

            foreach (var drive in info.Drives)
            {
                lines.Add($"  {drive.Name,-5} {drive.Label,-20} {FormatSize(drive.FreeBytes),10} free of {FormatSize(drive.TotalBytes)}");
            }

            _systemInfo.Text = string.Join(Environment.NewLine, lines);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task PowerAsync(string action, string? question)
    {
        var delaySeconds = action is "restart" or "shutdown" ? SelectedDelaySeconds() : 0;
        if (question is not null)
        {
            var suffix = delaySeconds > 0 ? $" in {delaySeconds} s" : "";
            if (MessageBox.Show(FindForm(), question + suffix, "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
        }

        try
        {
            await RequestAsync(Commands.Power, new { action, delaySeconds }, 10);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private int SelectedDelaySeconds() => _powerDelay.SelectedIndex switch
    {
        1 => 30,
        2 => 60,
        3 => 300,
        _ => 0
    };

    private async void ShowMessageDialog()
    {
        using var dialog = new MessageForm();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.MessageShow, new { title = dialog.MessageTitle, text = dialog.MessageText }, 10);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ShowClipboardDialog()
    {
        try
        {
            var response = await RequestAsync(Commands.ClipboardGet, timeoutSeconds: 15);
            var clipboard = response.As<ClipboardDto>() ?? new ClipboardDto("");
            using var dialog = new ClipboardForm(_connection, clipboard.Text);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ShowEnvironmentDialog()
    {
        try
        {
            var response = await RequestAsync(Commands.SystemEnvironment, timeoutSeconds: 30);
            var environment = response.As<EnvironmentDto>() ?? throw new InvalidDataException("Invalid environment response");
            using var dialog = new TextListForm(
                "Environment variables",
                new[] { "Name", "Value" },
                environment.Variables.Select(variable => new[] { variable.Name, variable.Value }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private static string LicenseStatusText(int status) => status switch
    {
        0 => "not activated",
        1 => "activated",
        2 => "out-of-box grace period",
        3 => "out-of-tolerance grace period",
        4 => "non-genuine grace period",
        5 => "notification mode",
        6 => "extended grace period",
        _ => $"unknown ({status})"
    };

    private async Task ScheduleShutdownAsync()
    {
        var value = PromptForm.Show(FindForm(), "Shut down at", "Time (HH:mm):", DateTime.Now.AddMinutes(5).ToString("HH:mm"));
        if (!TimeOnly.TryParse(value, out var time))
        {
            return;
        }

        var now = DateTime.Now;
        var target = now.Date.Add(time.ToTimeSpan());
        if (target <= now)
        {
            target = target.AddDays(1);
        }

        var seconds = (int)(target - now).TotalSeconds;
        if (MessageBox.Show(
                FindForm(),
                $"Shut down the target at {target:HH:mm} (in {seconds / 60} min)?",
                "Shut down",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.Power, new { action = "shutdown", delaySeconds = seconds }, 15);
            _systemInfo.Text += $"{Environment.NewLine}Shutdown scheduled at {target:HH:mm}.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task EditEnvironmentVariableAsync()
    {
        var scope = PromptForm.Show(FindForm(), "Edit environment variable", "Scope (Machine or User):", "User");
        if (scope is null)
        {
            return;
        }

        var name = PromptForm.Show(FindForm(), "Edit environment variable", "Variable name:");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var value = PromptForm.Show(FindForm(), "Edit environment variable", $"Value of {name}:");
        if (value is null)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminEnvSet, new { scope, name, value }, 30);
            _systemInfo.Text += $"{Environment.NewLine}Environment variable set: {scope}\\{name}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task DeleteEnvironmentVariableAsync()
    {
        var scope = PromptForm.Show(FindForm(), "Delete environment variable", "Scope (Machine or User):", "User");
        if (scope is null)
        {
            return;
        }

        var name = PromptForm.Show(FindForm(), "Delete environment variable", "Variable name:");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (MessageBox.Show(FindForm(), $"Delete {scope}\\{name}?", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminEnvDelete, new { scope, name }, 30);
            _systemInfo.Text += $"{Environment.NewLine}Environment variable deleted: {scope}\\{name}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task LogoffSessionAsync()
    {
        var value = PromptForm.Show(FindForm(), "Log off a session", "Session ID (see Sessions…):");
        if (!int.TryParse(value, out var id))
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Log off session {id}? Unsaved work in that session will be lost.",
                "Log off session",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminSessionLogoff, new { id }, 30);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowPasswordPolicyAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminShell, new { command = "net accounts" }, 60);
            var result = response.As<AdminShellResultDto>();
            using var dialog = new TextListForm(
                "Password policy (net accounts)",
                new[] { "Output" },
                new[] { new[] { result?.Output ?? "" } });
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RevealProductKeyAsync()
    {
        if (MessageBox.Show(
                FindForm(),
                "Show the Windows product key of the target?",
                "Product key",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminProductKey, null, 15);
            var key = response.As<ProductKeyDto>();
            MessageBox.Show(FindForm(), key?.Key ?? "", "Product key", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ShowLicenseAsync()    {
        try
        {
            var response = await RequestAsync(Commands.AdminLicense, null, 15);
            var license = response.As<LicenseInfoDto>();
            MessageBox.Show(
                FindForm(),
                $"Product : {license?.ProductName}{Environment.NewLine}" +
                $"Edition : {license?.Edition}{Environment.NewLine}" +
                $"Version : {license?.DisplayVersion} (build {license?.Build}){Environment.NewLine}" +
                $"Owner   : {license?.Owner}{Environment.NewLine}" +
                $"Activation : {LicenseStatusText(license?.LicenseStatus ?? 0)}{Environment.NewLine}" +
                $"Product key (partial) : *****-*****-*****-*****-{license?.PartialKey}{Environment.NewLine}" +
                $"Pending reboot : {(license?.RebootPending == true ? "yes" : "no")}",
                "Windows license",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void ShowSessionsDialog()
    {
        try
        {
            var response = await RequestAsync(Commands.SystemSessions, timeoutSeconds: 30);
            var sessions = response.As<SessionListDto>() ?? throw new InvalidDataException("Invalid sessions response");
            using var dialog = new TextListForm(
                "User sessions",
                new[] { "ID", "User", "State", "Station" },
                sessions.Sessions.Select(session => new[]
                {
                    session.Id.ToString(),
                    session.User,
                    session.State,
                    session.Station
                }).ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }
}
