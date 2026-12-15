using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Lists and controls Windows services through the Service Control Manager.</summary>
internal static class ServiceManager
{
    private const int ScEnumProcessInfo = 0;
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerEnumerateService = 0x0004;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint ServiceWin32 = 0x00000030;
    private const uint ServiceStateAll = 0x00000003;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceNoChange = 0xFFFFFFFF;
    private const uint ServiceConfigDescription = 1;
    private const int ErrorMoreData = 234;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorServiceNotActive = 1062;
    private const uint StateStopped = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr ServiceName;
        public IntPtr DisplayName;
        public ServiceStatusProcess Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryServiceConfigData
    {
        public uint ServiceType;
        public uint StartType;
        public uint ErrorControl;
        public IntPtr BinaryPathName;
        public IntPtr LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies;
        public IntPtr ServiceStartName;
        public IntPtr DisplayName;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool EnumServicesStatusEx(
        IntPtr scManager,
        int infoLevel,
        uint serviceType,
        uint serviceState,
        IntPtr services,
        uint bufferSize,
        out uint bytesNeeded,
        out uint servicesReturned,
        IntPtr resumeHandle,
        string? groupName);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr scManager, string serviceName, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr service, ref ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool StartService(IntPtr service, int argumentCount, IntPtr arguments);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, ref ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryServiceConfig(IntPtr service, IntPtr config, uint bufferSize, out uint bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryServiceConfig2(IntPtr service, uint infoLevel, IntPtr buffer, uint bufferSize, out uint bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ChangeServiceConfig(
        IntPtr service,
        uint serviceType,
        uint startType,
        uint errorControl,
        string? binaryPathName,
        string? loadOrderGroup,
        IntPtr tagId,
        string? dependencies,
        string? serviceStartName,
        string? password,
        string? displayName);

    public static ServiceEntryDto[] List()
    {
        var result = new List<ServiceEntryDto>();
        var scManager = OpenSCManager(null, null, ScManagerConnect | ScManagerEnumerateService);
        if (scManager == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var bufferSize = 64 * 1024u;
            while (true)
            {
                var buffer = Marshal.AllocHGlobal((int)bufferSize);
                try
                {
                    if (EnumServicesStatusEx(scManager, ScEnumProcessInfo, ServiceWin32, ServiceStateAll, buffer, bufferSize, out var needed, out var returned, IntPtr.Zero, null))
                    {
                        var entrySize = Marshal.SizeOf<EnumServiceStatusProcess>();
                        for (var i = 0; i < returned; i++)
                        {
                            var entry = Marshal.PtrToStructure<EnumServiceStatusProcess>(IntPtr.Add(buffer, (int)(i * entrySize)));
                            var name = Marshal.PtrToStringUni(entry.ServiceName) ?? "";
                            var displayName = Marshal.PtrToStringUni(entry.DisplayName) ?? name;
                            result.Add(new ServiceEntryDto(
                                name,
                                displayName,
                                StatusText(entry.Status.CurrentState),
                                StartupTypeText(scManager, name),
                                (int)entry.Status.ProcessId));
                        }

                        break;
                    }

                    var error = Marshal.GetLastWin32Error();
                    if (error != ErrorMoreData)
                    {
                        throw new Win32Exception(error);
                    }

                    bufferSize = Math.Max(needed, bufferSize * 2);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            CloseServiceHandle(scManager);
        }

        return result.OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static void Control(string name, string action, string? startupType)
    {
        var scManager = OpenSCManager(null, null, ScManagerConnect);
        if (scManager == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var access = ServiceQueryStatus;
            access |= action switch
            {
                "start" => ServiceStart,
                "stop" => ServiceStop,
                "restart" => ServiceStart | ServiceStop,
                "config" => 0u,
                _ => throw new ArgumentException($"Unknown service action '{action}'")
            };
            if (startupType is not null)
            {
                access |= ServiceChangeConfig;
            }

            var service = OpenService(scManager, name, access);
            if (service == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                if (startupType is not null)
                {
                    var startValue = startupType switch
                    {
                        "Automatic" => 2u,
                        "Manual" => 3u,
                        "Disabled" => 4u,
                        _ => throw new ArgumentException($"Unknown startup type '{startupType}'")
                    };

                    if (!ChangeServiceConfig(service, ServiceNoChange, startValue, ServiceNoChange, null, null, IntPtr.Zero, null, null, null, null))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                }

                switch (action)
                {
                    case "start":
                        StartServiceChecked(service);
                        break;
                    case "stop":
                        StopServiceChecked(service);
                        break;
                    case "restart":
                        StopServiceChecked(service);
                        StartServiceChecked(service);
                        break;
                    case "config":
                        break;
                }
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scManager);
        }
    }

    public static ServiceDetailsDto Details(string name)
    {
        var scManager = OpenSCManager(null, null, ScManagerConnect);
        if (scManager == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var service = OpenService(scManager, name, ServiceQueryConfig);
            if (service == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                QueryServiceConfig(service, IntPtr.Zero, 0, out var needed);
                var buffer = Marshal.AllocHGlobal((int)needed);
                string displayName;
                string binaryPath;
                string account;
                try
                {
                    if (!QueryServiceConfig(service, buffer, needed, out _))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }

                    var config = Marshal.PtrToStructure<QueryServiceConfigData>(buffer);
                    displayName = Marshal.PtrToStringUni(config.DisplayName) ?? name;
                    binaryPath = Marshal.PtrToStringUni(config.BinaryPathName) ?? "";
                    account = Marshal.PtrToStringUni(config.ServiceStartName) ?? "";
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                var description = "";
                QueryServiceConfig2(service, ServiceConfigDescription, IntPtr.Zero, 0, out var descriptionNeeded);
                if (descriptionNeeded > 0)
                {
                    var descriptionBuffer = Marshal.AllocHGlobal((int)descriptionNeeded);
                    try
                    {
                        if (QueryServiceConfig2(service, ServiceConfigDescription, descriptionBuffer, descriptionNeeded, out _))
                        {
                            description = Marshal.PtrToStringUni(descriptionBuffer) ?? "";
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(descriptionBuffer);
                    }
                }

                return new ServiceDetailsDto(name, displayName, binaryPath, account, description);
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scManager);
        }
    }

    public static void Create(string name, string displayName, string binaryPath, string startupType)
    {
        var start = startupType switch
        {
            "Automatic" => "auto",
            "Disabled" => "disabled",
            _ => "demand"
        };
        RunSc($"create \"{name}\" binPath= \"{binaryPath}\" start= {start} DisplayName= \"{displayName}\"");
    }

    public static void Delete(string name) => RunSc($"delete \"{name}\"");

    private static void RunSc(string arguments)
    {
        var startInfo = new ProcessStartInfo("sc.exe", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start sc.exe");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit(30000);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(output.Trim());
        }
    }

    private static void StartServiceChecked(IntPtr service)
    {
        if (StartService(service, 0, IntPtr.Zero))
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        if (error != ErrorServiceAlreadyRunning)
        {
            throw new Win32Exception(error);
        }
    }

    private static void StopServiceChecked(IntPtr service)
    {
        var status = new ServiceStatus();
        if (!ControlService(service, ServiceControlStop, ref status))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorServiceNotActive)
            {
                throw new Win32Exception(error);
            }
        }

        WaitForStopped(service);
    }

    private static void WaitForStopped(IntPtr service)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var status = new ServiceStatus();
            if (!QueryServiceStatus(service, ref status) || status.CurrentState == StateStopped)
            {
                return;
            }

            Thread.Sleep(250);
        }
    }

    private static string StartupTypeText(IntPtr scManager, string serviceName)
    {
        var service = OpenService(scManager, serviceName, ServiceQueryConfig);
        if (service == IntPtr.Zero)
        {
            return "Unknown";
        }

        try
        {
            QueryServiceConfig(service, IntPtr.Zero, 0, out var needed);
            if (needed == 0)
            {
                return "Unknown";
            }

            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!QueryServiceConfig(service, buffer, needed, out _))
                {
                    return "Unknown";
                }

                var config = Marshal.PtrToStructure<QueryServiceConfigData>(buffer);
                return config.StartType switch
                {
                    0 => "Boot",
                    1 => "System",
                    2 => "Automatic",
                    3 => "Manual",
                    4 => "Disabled",
                    _ => "Unknown"
                };
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseServiceHandle(service);
        }
    }

    private static string StatusText(uint state) => state switch
    {
        1 => "Stopped",
        2 => "Start pending",
        3 => "Stop pending",
        4 => "Running",
        5 => "Continue pending",
        6 => "Paused",
        7 => "Pause pending",
        _ => "Unknown"
    };
}
