using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

/// <summary>
/// Shutdown, restart, log off and lock through the Windows APIs, enabling
/// SeShutdownPrivilege explicitly. A standard user usually holds that privilege on a
/// workstation (it is only assigned to administrators on servers), so the agent does
/// not need to run elevated to power the machine off; when the privilege is missing
/// the caller gets a clear error instead of a silent no-op.
/// </summary>
internal static class NativePower
{
    public const uint EwxLogoff = 0x00000000;
    public const uint EwxForceIfHung = 0x00000010;

    // SHTDN_REASON_FLAG_PLANNED | SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_MINOR_MAINTENANCE
    private const uint PlannedMaintenance = 0x80000005;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x0002;
    private const string ShutdownPrivilege = "SeShutdownPrivilege";
    private const int ErrorNotAllAssigned = 1300;
    private const int ErrorNoShutdownInProgress = 1116;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        bool disableAllPrivileges,
        ref TokenPrivileges newState,
        int bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool InitiateSystemShutdownEx(
        string? machineName,
        string? message,
        uint timeout,
        bool forceAppsClosed,
        bool rebootAfterShutdown,
        uint reason);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool AbortSystemShutdown(string? machineName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    /// <summary>Puts SeShutdownPrivilege in the process token; false when the account does not hold it.</summary>
    public static bool EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            if (!LookupPrivilegeValue(null, ShutdownPrivilege, out var luid))
            {
                return false;
            }

            var privileges = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };
            if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
            {
                return false;
            }

            // The call succeeds even when the privilege is not in the token:
            // ERROR_NOT_ALL_ASSIGNED is the documented way to detect it.
            return Marshal.GetLastWin32Error() != ErrorNotAllAssigned;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static void RequireShutdownPrivilege()
    {
        if (!EnableShutdownPrivilege())
        {
            throw new UnauthorizedAccessException(
                "The agent's account lacks the 'Shut down the system' privilege. "
                + "Run the agent as an administrator or grant the right (workstations give it to Users by default).");
        }
    }

    /// <summary>Shuts down (or restarts) the machine after <paramref name="timeoutSeconds"/>, showing the Windows countdown.</summary>
    public static void Shutdown(bool reboot, uint timeoutSeconds)
    {
        RequireShutdownPrivilege();
        if (!InitiateSystemShutdownEx(
                null,
                "Argus: the administrator is shutting down this computer.",
                timeoutSeconds,
                true,
                reboot,
                PlannedMaintenance))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>Aborts a pending shutdown. Returns false when none is in progress.</summary>
    public static bool AbortShutdown()
    {
        RequireShutdownPrivilege();
        if (AbortSystemShutdown(null))
        {
            return true;
        }

        var error = Marshal.GetLastWin32Error();
        if (error == ErrorNoShutdownInProgress)
        {
            return true;
        }

        return false;
    }

    public static void LogOff()
    {
        if (!ExitWindowsEx(EwxLogoff | EwxForceIfHung, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
