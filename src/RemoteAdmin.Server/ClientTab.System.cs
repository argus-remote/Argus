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
                ClipboardHelper.SetText(_systemInfo.Text);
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

        var disconnectSession = new Button { Text = "Disconnect…", Width = 100 };
        disconnectSession.Click += (_, _) => _ = DisconnectSessionAsync();

        var license = new Button { Text = "License", Width = 70 };
        license.Click += (_, _) => _ = ShowLicenseAsync();

        var productKey = new Button { Text = "Key", Width = 45 };
        productKey.Click += (_, _) => _ = RevealProductKeyAsync();

        var keySet = new Button { Text = "Set key…", Width = 80 };
        keySet.Click += (_, _) => _ = SetProductKeyAsync();

        var keyClear = new Button { Text = "Remove key…", Width = 100 };
        keyClear.Click += (_, _) => _ = ClearProductKeyAsync();

        var keySave = new Button { Text = "Save key…", Width = 85 };
        keySave.Click += (_, _) => _ = SaveProductKeyAsync();

        var pdfReport = new Button { Text = "PDF report…", Width = 95 };
        pdfReport.Click += (_, _) => _ = ExportPdfReportAsync();

        var passwordPolicy = new Button { Text = "Password policy…", Width = 120 };
        passwordPolicy.Click += (_, _) => _ = ShowPasswordPolicyAsync();

        var slowness = new Button { Text = "Why slow?", Width = 80 };
        slowness.Click += (_, _) => _ = ShowSlownessReportAsync();

        var privileges = new Button { Text = "Privileges…", Width = 90 };
        privileges.Click += (_, _) => _ = ShowPrivilegeDiagnosisAsync();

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

        var sleepAction = new Button { Text = "Sleep", Width = 60 };
        sleepAction.Click += (_, _) => _ = PowerAsync("sleep", "Put the remote computer to sleep?");

        var hibernateAction = new Button { Text = "Hibernate", Width = 80 };
        hibernateAction.Click += (_, _) => _ = PowerAsync("hibernate", "Hibernate the remote computer?");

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
            refresh, message, clipboard, environment, sessions, copyInfo, hosts, logoffSession, disconnectSession, license, productKey, keySet, keyClear, keySave, pdfReport, passwordPolicy, slowness, privileges, editEnv, deleteEnv,
            _powerDelay, lockMachine, sleepAction, hibernateAction, logoff, restart, shutdown, shutdownAt, cancel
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

    private async Task ShowSlownessReportAsync()
    {
        try
        {
            var processesResponse = await RequestAsync(Commands.ProcessList, timeoutSeconds: 60);
            var processes = processesResponse.As<ProcessListDto>()?.Processes ?? Array.Empty<ProcessEntryDto>();
            var hardwareResponse = await RequestAsync(Commands.SystemHardware, timeoutSeconds: 60);
            var hardware = hardwareResponse.As<HardwareInfoDto>();
            var drivesResponse = await RequestAsync(Commands.FileDrives);
            var drives = drivesResponse.As<DriveListDto>()?.Drives ?? Array.Empty<DriveInfoDto>();

            var rows = new List<string[]>();
            if (hardware is not null)
            {
                var usedRam = hardware.RamTotalBytes - hardware.RamAvailableBytes;
                rows.Add(new[]
                {
                    "RAM",
                    $"{FormatSize(usedRam)} used / {FormatSize(hardware.RamTotalBytes)}",
                    hardware.RamTotalBytes > 0 ? $"{usedRam * 100.0 / hardware.RamTotalBytes:0} %" : ""
                });
                rows.Add(new[] { "CPU cores", hardware.ProcessorCount.ToString(), "" });
            }

            rows.Add(new[] { "-- Top CPU processes --", "", "" });
            foreach (var process in processes.OrderByDescending(process => process.CpuPercent).Take(10))
            {
                rows.Add(new[] { process.Name, $"{process.CpuPercent:0.0} % CPU", $"{FormatSize(process.WorkingSetBytes)} RAM" });
            }

            rows.Add(new[] { "-- Top memory processes --", "", "" });
            foreach (var process in processes.OrderByDescending(process => process.WorkingSetBytes).Take(10))
            {
                rows.Add(new[] { process.Name, FormatSize(process.WorkingSetBytes), $"{process.CpuPercent:0.0} % CPU" });
            }

            rows.Add(new[] { "-- Drives --", "", "" });
            foreach (var drive in drives)
            {
                rows.Add(new[]
                {
                    drive.Name,
                    $"{FormatSize(drive.FreeBytes)} free",
                    drive.TotalBytes > 0 ? $"{drive.FreeBytes * 100.0 / drive.TotalBytes:0} % free" : ""
                });
            }

            using var dialog = new TextListForm("Why is it slow?", new[] { "Item", "Value", "Detail" }, rows.ToArray());
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Privileges of the agent account that enable escalation (Potato, driver load…).</summary>
    private static readonly (string Name, string Risk)[] DangerousPrivileges =
    {
        ("SeDebugPrivilege", "debug/inject into any process"),
        ("SeImpersonatePrivilege", "impersonate other users (Potato attacks)"),
        ("SeAssignPrimaryTokenPrivilege", "replace a process token"),
        ("SeTcbPrivilege", "act as part of the operating system"),
        ("SeBackupPrivilege", "read any file, bypassing ACLs"),
        ("SeRestorePrivilege", "write any file, bypassing ACLs"),
        ("SeTakeOwnershipPrivilege", "take ownership of any object"),
        ("SeLoadDriverPrivilege", "load kernel drivers"),
        ("SeCreateTokenPrivilege", "create arbitrary tokens")
    };

    private async Task ShowPrivilegeDiagnosisAsync()
    {
        try
        {
            // /nh and the first CSV column keep this language-independent: privilege names stay English.
            var response = await RequestAsync(
                Commands.AdminShell,
                new { command = "whoami /priv /fo csv /nh" },
                60);
            var output = response.As<AdminShellResultDto>()?.Output ?? "";
            var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in output.Split('\n'))
            {
                var parts = line.Trim().Trim('"').Split("\",\"");
                if (parts.Length >= 2)
                {
                    states[parts[0].Trim('"').Trim()] = parts[1].Trim('"').Trim();
                }
            }

            var rows = DangerousPrivileges.Select(entry => new[]
            {
                entry.Name,
                states.TryGetValue(entry.Name, out var state) ? state : "not held",
                entry.Risk
            }).ToArray();
            using var dialog = new TextListForm(
                "Privilege diagnosis (agent account)",
                new[] { "Privilege", "State", "Risk" },
                rows);
            dialog.ShowDialog(FindForm());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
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
            if (action is "restart" or "shutdown" or "hibernate")
            {
                // Irreversible: require typing the machine name, not just a click.
                var name = _connection.Hello?.Name ?? "";
                var typed = PromptForm.Show(FindForm(), $"Confirm {action}", $"Type \"{name}\" to confirm:", "");
                if (typed is null)
                {
                    return;
                }

                if (!string.Equals(typed.Trim(), name, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(FindForm(), "The name does not match: action cancelled.", "Confirm", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            else if (MessageBox.Show(FindForm(), question + suffix, "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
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

    private async Task DisconnectSessionAsync()
    {
        var value = PromptForm.Show(FindForm(), "Disconnect a session", "Session ID (see Sessions…):");
        if (!int.TryParse(value, out var id))
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                $"Disconnect session {id}? The session keeps running and can be reconnected.",
                "Disconnect session",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.AdminSessionDisconnect, new { id }, 30);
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

    /// <summary>One-file PDF summary of an agent: identity, hardware, drives and top processes.</summary>
    private async Task ExportPdfReportAsync()
    {
        var name = _connection.Hello?.Name ?? "agent";
        using var dialog = new SaveFileDialog
        {
            FileName = $"argus-report-{name}-{DateTime.Now:yyyyMMdd-HHmm}.pdf",
            Filter = "PDF|*.pdf"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var report = new PdfReport(
                "ARGUS agent report",
                $"{name} - generated {DateTime.Now:g} by {Environment.UserName}");

            var hello = _connection.Hello;
            report.KeyValue("Machine", name);
            report.KeyValue("Operating system", hello?.Os ?? "");
            report.KeyValue("Architecture", hello?.Arch ?? "");
            report.KeyValue("User", hello?.User ?? "");
            report.KeyValue("Agent version", hello?.Version ?? "");
            report.KeyValue("Rights", hello?.Elevated == true ? "elevated" : "standard");
            report.KeyValue("Address", _connection.RemoteAddress);

            try
            {
                var hardware = (await RequestAsync(Commands.SystemHardware, timeoutSeconds: 60)).As<HardwareInfoDto>()
                               ?? throw new InvalidDataException("Invalid hardware info");
                var uptime = TimeSpan.FromSeconds(hardware.UptimeSeconds);
                report.Heading("Hardware");
                report.KeyValue("CPU", hardware.CpuName);
                report.KeyValue("Processors", hardware.ProcessorCount.ToString());
                report.KeyValue(
                    "Memory",
                    $"{FormatSize(hardware.RamTotalBytes - hardware.RamAvailableBytes)} used / {FormatSize(hardware.RamTotalBytes)} total");
                report.KeyValue("GPUs", hardware.Gpus.Length == 0 ? "n/a" : string.Join(", ", hardware.Gpus));
                report.KeyValue("Monitors", string.Join(" | ", hardware.Monitors));
                report.KeyValue("Uptime", $"{uptime.Days}d {uptime.Hours}h {uptime.Minutes}m");

                report.Heading("Drives");
                report.Table(
                    new[] { "Drive", "Label", "Free", "Total", "Used %" },
                    hardware.Drives.Select(drive => new[]
                    {
                        drive.Name,
                        drive.Label,
                        FormatSize(drive.FreeBytes),
                        FormatSize(drive.TotalBytes),
                        drive.TotalBytes > 0 ? (100 * (drive.TotalBytes - drive.FreeBytes) / drive.TotalBytes).ToString("0") : "-"
                    }),
                    new[] { 60f, 160f, 80f, 80f, 60f });
            }
            catch (Exception exception)
            {
                report.Text($"Hardware unavailable: {exception.Message}");
            }

            try
            {
                var processes = (await RequestAsync(Commands.ProcessList, timeoutSeconds: 60)).As<ProcessListDto>()
                                ?? throw new InvalidDataException("Invalid process list");
                report.Heading("Top processes by memory");
                report.Table(
                    new[] { "PID", "Name", "CPU %", "Memory", "Private" },
                    processes.Processes
                        .OrderByDescending(process => process.PrivateBytes > 0 ? process.PrivateBytes : process.WorkingSetBytes)
                        .Take(15)
                        .Select(process => new[]
                        {
                            process.Pid.ToString(),
                            process.Name,
                            process.CpuPercent.ToString("0.0"),
                            FormatSize(process.WorkingSetBytes),
                            FormatSize(process.PrivateBytes)
                        }),
                    new[] { 45f, 170f, 55f, 75f, 75f });
            }
            catch (Exception exception)
            {
                report.Text($"Process list unavailable: {exception.Message}");
            }

            report.Save(dialog.FileName);
            _systemInfo.Text += $"{Environment.NewLine}PDF report saved to {dialog.FileName}";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task SetProductKeyAsync()
    {
        var key = PromptForm.Show(FindForm(), "Set product key", "New product key (25 characters):", "");
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        if (MessageBox.Show(
                FindForm(),
                "Install this product key on the target?\n\nWindows validates the key; activation may need to run again afterwards.",
                "Set product key",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminProductKeySet, new ProductKeyRequest(key.Trim()), 120);
            ShowKeyResult("Set product key", response.As<AdminShellResultDto>());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task ClearProductKeyAsync()
    {
        if (MessageBox.Show(
                FindForm(),
                "Remove the stored product key from the target?\n\nThe machine loses activation until a new key is installed.",
                "Remove product key",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var response = await RequestAsync(Commands.AdminProductKeyClear, null, 120);
            ShowKeyResult("Remove product key", response.As<AdminShellResultDto>());
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ShowKeyResult(string title, AdminShellResultDto? result)
    {
        MessageBox.Show(
            FindForm(),
            $"{(string.IsNullOrWhiteSpace(result?.Output) ? "(no output)" : result!.Output)}{Environment.NewLine}{Environment.NewLine}Exit code: {result?.ExitCode}",
            title,
            MessageBoxButtons.OK,
            result?.ExitCode == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private async Task SaveProductKeyAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AdminProductKey, null, 15);
            var key = response.As<ProductKeyDto>()?.Key ?? "";
            if (key.Length == 0)
            {
                return;
            }

            using var dialog = new SaveFileDialog
            {
                FileName = $"product-key-{_connection.Hello?.Name ?? "agent"}.txt",
                Filter = "Text file|*.txt|All files|*.*"
            };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                File.WriteAllText(dialog.FileName, key + Environment.NewLine);
                _systemInfo.Text += $"{Environment.NewLine}product key saved to {dialog.FileName}";
            }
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
