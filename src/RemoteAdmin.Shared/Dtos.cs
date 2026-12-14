namespace RemoteAdmin.Shared;

// Payload shapes shared by the server and the client agent. They are serialized
// as camelCase JSON (see ProtocolJson) so both ends always agree on the wire format.

public sealed record ClientHello(
    string Name,
    string User,
    string Os,
    string Arch,
    string Version,
    string? Psk,
    bool Elevated = false);

public sealed record SystemInfoDto(
    string MachineName,
    string UserName,
    string Os,
    string Arch,
    int ProcessorCount,
    int ScreenWidth,
    int ScreenHeight,
    double UptimeSeconds,
    string ClientVersion);

public sealed record MonitorDto(int Index, string DeviceName, int X, int Y, int Width, int Height, bool Primary);

public sealed record MonitorListDto(MonitorDto[] Monitors);

public sealed record HardwareInfoDto(
    string MachineName,
    string UserName,
    string UserDomain,
    string OsDescription,
    string OsVersion,
    string Architecture,
    string CpuName,
    int ProcessorCount,
    long RamTotalBytes,
    long RamAvailableBytes,
    string[] Gpus,
    DriveInfoDto[] Drives,
    double UptimeSeconds,
    bool IsElevated,
    string[] Monitors);

public sealed record DriveInfoDto(string Name, string Label, long TotalBytes, long FreeBytes);

public sealed record EnvironmentVariableDto(string Name, string Value);

public sealed record EnvironmentDto(EnvironmentVariableDto[] Variables);

public sealed record SessionInfoDto(int Id, string User, string State, string Station);

public sealed record SessionListDto(SessionInfoDto[] Sessions);

public sealed record DriveListDto(DriveInfoDto[] Drives);

public sealed record FileEntryDto(string Name, bool IsDirectory, long Size, DateTimeOffset Modified);

public sealed record FileListDto(string Path, FileEntryDto[] Entries);

public sealed record SearchEntryDto(string FullPath, bool IsDirectory, long Size, DateTimeOffset Modified);

public sealed record FileSearchDto(string Path, string Pattern, SearchEntryDto[] Entries);

public sealed record FileStreamDto(string Name, long Size);

public sealed record FolderSizeDto(string Name, long Size);

public sealed record FolderSizesDto(string Path, FolderSizeDto[] Folders);

public sealed record FilePropertiesDto(
    string Name,
    string FullPath,
    bool IsDirectory,
    long Size,
    DateTimeOffset Created,
    DateTimeOffset Modified,
    DateTimeOffset Accessed,
    string Attributes);

public sealed record TextFileDto(string Path, long Size, bool Truncated, bool IsBinary, string Text);

public sealed record HashResultDto(string Algorithm, string Hash, long Size);

public sealed record ProcessEntryDto(
    int Pid,
    string Name,
    double CpuPercent,
    long WorkingSetBytes,
    string Title,
    DateTimeOffset? StartTime,
    string Path,
    string Company,
    string Description);

public sealed record ProcessListDto(ProcessEntryDto[] Processes);

public sealed record ServiceEntryDto(string Name, string DisplayName, string Status, string StartupType, int ProcessId);

public sealed record ServiceListDto(ServiceEntryDto[] Services);

public sealed record ServiceDetailsDto(string Name, string DisplayName, string BinaryPath, string Account, string Description);

public sealed record StartupEntryDto(string Location, string Name, string Command);

public sealed record StartupListDto(StartupEntryDto[] Entries);

public sealed record SoftwareEntryDto(string Name, string Version, string Publisher, string InstallDate, string UninstallString);

public sealed record SoftwareListDto(SoftwareEntryDto[] Entries);

public sealed record NetworkConnectionDto(string Protocol, string Local, string Remote, string State, int Pid, string Process);

public sealed record NetworkConnectionListDto(NetworkConnectionDto[] Connections);

public sealed record PingResultDto(string Output);

public sealed record PortTestDto(string Host, int Port, bool Reachable, double ElapsedMs, string Error);

public sealed record ResolveResultDto(string Host, string[] Addresses);

public sealed record ClipboardDto(string Text);

public sealed record ShellStartDto(int ShellId, string ShellType);

public sealed record ShellOutputDto(int ShellId, string Text, bool IsError);

public sealed record ShellExitDto(int ShellId);

public sealed record ScreenInfoDto(int Width, int Height, int MonitorIndex);

/// <summary>Which audio sources the agent should capture.</summary>
public sealed record AudioStartRequest(bool System, bool Microphone);

/// <summary>PCM format of the audio streams; the server configures playback from it.</summary>
public sealed record AudioFormatDto(int SampleRate, int BitsPerSample, int Channels, bool System, bool Microphone);

/// <summary>Media file to play on the target machine.</summary>
public sealed record MediaPlayRequest(string Path);

/// <summary>What the agent actually started: audio playback in-process or the default video player.</summary>
public sealed record MediaInfoDto(string Path, string Kind);

public sealed record RegistryValueDto(string Name, string Type, string Data);

public sealed record RegistryKeyDto(string Path, string[] SubKeys, RegistryValueDto[] Values);

public sealed record ErrorDto(string Error);

// ---------------------------------------------------------------- administration

public sealed record LocalUserDto(string Name, string FullName, bool Enabled, bool IsAdmin, string Description);

public sealed record LocalUserListDto(LocalUserDto[] Users);

public sealed record UserNameRequest(string Name);

public sealed record UserCreateRequest(string Name, string Password);

public sealed record UserPasswordRequest(string Name, string Password);

public sealed record UserActiveRequest(string Name, bool Active);

public sealed record UserAdminRequest(string Name, bool IsAdmin);

public sealed record ScheduledTaskDto(string Name, string Status, string RunAs, string Action);

public sealed record ScheduledTaskListDto(ScheduledTaskDto[] Tasks);

public sealed record ScheduledTaskCreateRequest(string Name, string Command, string Schedule, string Time);

public sealed record EventLogRequest(string Log, int Count);

public sealed record EventLogEntryDto(string Time, string Level, string Source, string Message);

public sealed record EventLogDto(string Log, EventLogEntryDto[] Entries);

public sealed record AdminShellRequest(string Command);

public sealed record AdminShellResultDto(string Output, int ExitCode);
