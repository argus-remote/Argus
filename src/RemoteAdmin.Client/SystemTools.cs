using System.ComponentModel;
using System.Runtime.InteropServices;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Environment variables and interactive Windows sessions.</summary>
internal static class SystemTools
{
    private const int WtsUserName = 5;
    private const int WtsCurrentServerHandle = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct WtsSessionInfo
    {
        public int SessionId;
        public IntPtr WinStationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

    public static EnvironmentDto Environment()
    {
        var variables = new List<EnvironmentVariableDto>();
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            variables.Add(new EnvironmentVariableDto(entry.Key?.ToString() ?? "", entry.Value?.ToString() ?? ""));
        }

        return new EnvironmentDto(variables.OrderBy(variable => variable.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static SessionListDto Sessions()
    {
        var sessions = new List<SessionInfoDto>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var pointer, out var count))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var size = Marshal.SizeOf<WtsSessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WtsSessionInfo>(IntPtr.Add(pointer, i * size));
                var station = Marshal.PtrToStringUni(info.WinStationName) ?? "";
                sessions.Add(new SessionInfoDto(info.SessionId, UserName(info.SessionId), StateText(info.State), station));
            }
        }
        finally
        {
            WTSFreeMemory(pointer);
        }

        return new SessionListDto(sessions.ToArray());
    }

    private static string UserName(int sessionId)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, WtsUserName, out var buffer, out _))
        {
            return "";
        }

        try
        {
            return Marshal.PtrToStringUni(buffer) ?? "";
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private static string StateText(int state) => state switch
    {
        0 => "Active",
        1 => "Connected",
        2 => "Connect query",
        3 => "Shadow",
        4 => "Disconnected",
        5 => "Idle",
        6 => "Listen",
        7 => "Reset",
        8 => "Down",
        9 => "Init",
        _ => "Unknown"
    };
}
