using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Dashboard role. In read-only mode every state-changing command is blocked before it
/// reaches the agent, so an operator can observe without being able to modify anything.
/// </summary>
public static class RoleContext
{
    private static readonly HashSet<string> WriteCommands = new(StringComparer.Ordinal)
    {
        Commands.Power,
        Commands.MessageShow,
        Commands.ClipboardSet,
        Commands.InputMouse,
        Commands.InputKey,
        Commands.InputText,
        Commands.InputTouch,
        Commands.FileDelete,
        Commands.FileUpload,
        Commands.FileMkdir,
        Commands.FileRename,
        Commands.FileCopy,
        Commands.FileWriteText,
        Commands.FileExtract,
        Commands.FileAclTakeOwnership,
        Commands.ProcessKill,
        Commands.ProcessPriority,
        Commands.ProcessSuspend,
        Commands.ProcessResume,
        Commands.ServicesControl,
        Commands.ServicesCreate,
        Commands.ServicesDelete,
        Commands.RegistryWrite,
        Commands.RegistryDeleteValue,
        Commands.RegistryCreateKey,
        Commands.RegistryDeleteKey,
        Commands.ShellStart,
        Commands.ShellWrite,
        Commands.ShellStop,
        Commands.MediaPlay,
        Commands.MediaStop,
        Commands.AdminUserCreate,
        Commands.AdminUserDelete,
        Commands.AdminUserActive,
        Commands.AdminUserPassword,
        Commands.AdminUserAdmin,
        Commands.AdminTaskCreate,
        Commands.AdminTaskDelete,
        Commands.AdminFirewallSet,
        Commands.AdminFirewallRuleCreate,
        Commands.AdminRdpSet,
        Commands.AdminServiceSchedule,
        Commands.AdminJobRun,
        Commands.AdminJobStart,
        Commands.AdminJobStop,
        Commands.AdminRunAs,
        Commands.AdminWslShutdown,
        Commands.AdminShell,
        Commands.AdminElevatedCommand,
        Commands.AdminSoftwareUninstall,
        Commands.AdminMsiInstall,
        Commands.AdminSessionLogoff,
        Commands.AdminSessionDisconnect,
        Commands.AdminRunAsSystem,
        Commands.SelfUninstall,
        Commands.AgentReconnect,
        Commands.SelfUpdate,
        Commands.ChatMessage,
        Commands.ChatClose,
        Commands.ScreenClock,
        Commands.ScreenClockClose
    };

    public static bool ReadOnly { get; set; }

    public static bool IsWriteCommand(string command) => WriteCommands.Contains(command);
}
