using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

/// <summary>Finds the processes that hold a file open, through the Windows Restart Manager.</summary>
internal static class FileLockTools
{
    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    private const int CchRmMaxAppName = 255;
    private const int CchRmMaxSvcName = 63;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
        public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, string sessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint sessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint sessionHandle,
        uint fileCount,
        string[]? fileNames,
        uint applicationCount,
        RmUniqueProcess[]? applications,
        uint serviceCount,
        string[]? serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(
        uint sessionHandle,
        out uint processesNeeded,
        ref uint processCount,
        [In, Out] RmProcessInfo[]? affectedApps,
        ref uint rebootReasons);

    public static string[] WhoLocks(string path)
    {
        var sessionKey = Guid.NewGuid().ToString();
        var result = RmStartSession(out var handle, 0, sessionKey);
        if (result != 0)
        {
            throw new InvalidOperationException($"RmStartSession failed ({result})");
        }

        try
        {
            result = RmRegisterResources(handle, 1, new[] { path }, 0, null, 0, null);
            if (result != 0)
            {
                throw new InvalidOperationException($"RmRegisterResources failed ({result})");
            }

            uint needed = 0;
            uint count = 0;
            uint reasons = 0;
            result = RmGetList(handle, out needed, ref count, null, ref reasons);
            if (result == 0 && needed == 0)
            {
                return Array.Empty<string>();
            }

            if (result != ErrorMoreData)
            {
                throw new InvalidOperationException($"RmGetList failed ({result})");
            }

            count = needed;
            var infos = new RmProcessInfo[count];
            result = RmGetList(handle, out needed, ref count, infos, ref reasons);
            if (result != 0)
            {
                throw new InvalidOperationException($"RmGetList failed ({result})");
            }

            var names = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var pid = infos[i].Process.dwProcessId;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    names.Add($"{process.ProcessName} (PID {pid})");
                }
                catch
                {
                    names.Add($"{infos[i].strAppName} (PID {pid})");
                }
            }

            return names.Distinct().OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally
        {
            RmEndSession(handle);
        }
    }
}
