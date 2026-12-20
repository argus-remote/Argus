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
    bool Elevated = false,
    string Nonce = "",
    bool Verified = false,
    string CertificateFingerprint = "");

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

public sealed record MonitorListDto(MonitorDto[] Monitors, int ActiveIndex = 0);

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

public sealed record FileEntryDto(string Name, bool IsDirectory, long Size, DateTimeOffset Modified, string Attributes = "");

public sealed record FileListDto(string Path, FileEntryDto[] Entries);

public sealed record SearchEntryDto(string FullPath, bool IsDirectory, long Size, DateTimeOffset Modified);

public sealed record FileSearchDto(string Path, string Pattern, SearchEntryDto[] Entries);

public sealed record FileStreamDto(string Name, long Size);

public sealed record FolderSizeDto(string Name, long Size);

public sealed record FolderSizesDto(string Path, FolderSizeDto[] Folders);

/// <summary>Delete request: to the recycle bin unless <paramref name="Permanent"/> is set.</summary>
public sealed record DeleteRequest(string Path, bool Permanent = false);

public sealed record ExtractRequest(string Path, string Destination);

public sealed record AttributesRequest(string Path, string Attributes);

public sealed record TouchRequest(string Path, DateTimeOffset? Modified);

public sealed record ConcatRequest(string[] Paths, string Output);

public sealed record SplitRequest(string Path, int PartSizeMb);

public sealed record ReplaceRequest(string[] Paths, string Search, string Replacement);

public sealed record ReplaceResultDto(int FilesChanged, int Occurrences);

public sealed record ManifestResultDto(string Manifest, int Files);

public sealed record ManifestVerifyDto(int Ok, string[] Missing, string[] Mismatched);

public sealed record ZipEntryDto(string Name, long Size, long CompressedSize, string Modified);

public sealed record ZipEntryListDto(string Path, ZipEntryDto[] Entries);

public sealed record DuplicateGroupDto(string Hash, long Size, string[] Paths);

public sealed record DuplicateListDto(DuplicateGroupDto[] Groups, long WastedBytes);

public sealed record MetadataFieldDto(string Name, string Value);

public sealed record FileMetadataDto(string Path, MetadataFieldDto[] Fields);

public sealed record ImageConvertRequest(string[] Paths, string Format, int Quality = 85);

public sealed record ImageConvertResultDto(int Converted, string[] Outputs, string[] Errors);

public sealed record BinaryCompareDto(bool Equal, long FirstDifference, long Length, string LeftHex, string RightHex);

public sealed record FileLockListDto(string Path, string[] Processes);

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
    int ParentPid,
    string Name,
    double CpuPercent,
    long WorkingSetBytes,
    string Title,
    DateTimeOffset? StartTime,
    string Path,
    string Company,
    string Description,
    long PrivateBytes = 0,
    long PagedBytes = 0,
    int Handles = 0,
    int Threads = 0,
    long VirtualBytes = 0);

public sealed record ProcessListDto(ProcessEntryDto[] Processes);

public sealed record ProcessModuleDto(string Name, string FileName, long Size, string Version);

public sealed record ProcessModuleListDto(ProcessModuleDto[] Modules);

public sealed record MemoryRegionDto(string BaseAddress, long Size, string State, string Type, string Protect);

public sealed record MemoryMapDto(MemoryRegionDto[] Regions);

public sealed record ThreadDto(int Id, string State, string WaitReason, string Priority, long CpuMs);

public sealed record ThreadListDto(ThreadDto[] Threads);

public sealed record SignatureDto(bool Signed, string Signer);

public sealed record OwnerDto(string User, string Domain);

public sealed record WindowEntryDto(long Handle, int Pid, string Title, string ClassName, bool Visible);

public sealed record WindowListDto(WindowEntryDto[] Windows);

public sealed record WindowActivateRequest(long Handle);

public sealed record AffinityRequest(int Pid, long Mask);

public sealed record AffinityDto(long Mask);

public sealed record ServiceEntryDto(string Name, string DisplayName, string Status, string StartupType, int ProcessId);

public sealed record ServiceListDto(ServiceEntryDto[] Services);

public sealed record ServiceDetailsDto(string Name, string DisplayName, string BinaryPath, string Account, string Description);

public sealed record ServiceCreateRequest(string Name, string DisplayName, string BinaryPath, string StartupType);

public sealed record StartupEntryDto(string Location, string Name, string Command);

public sealed record StartupListDto(StartupEntryDto[] Entries);

public sealed record SoftwareEntryDto(string Name, string Version, string Publisher, string InstallDate, string UninstallString);

public sealed record SoftwareListDto(SoftwareEntryDto[] Entries);

public sealed record NetworkConnectionDto(string Protocol, string Local, string Remote, string State, int Pid, string Process);

public sealed record NetworkConnectionListDto(NetworkConnectionDto[] Connections);

public sealed record PingResultDto(string Output);

public sealed record PortTestDto(string Host, int Port, bool Reachable, double ElapsedMs, string Error);

public sealed record ResolveResultDto(string Host, string[] Addresses);

public sealed record ClipboardDto(string Text, string Image = "");

/// <summary>One line of the operator &lt;-&gt; target chat: who wrote it, the text and a timestamp.</summary>
public sealed record ChatLineDto(string From, string Text, string Time);

public sealed record ShellStartDto(int ShellId, string ShellType);

public sealed record ShellOutputDto(int ShellId, string Text, bool IsError);

public sealed record ShellExitDto(int ShellId, int ExitCode = 0);

/// <summary>
/// Answer to screen.start: <paramref name="Width"/>/<paramref name="Height"/> are the monitor's
/// native size, <paramref name="Codec"/> is what is actually streamed ("h264" or "jpeg") and
/// <paramref name="KeyframeIntervalMs"/> is the GOP length in milliseconds (0 for JPEG).
/// </summary>
public sealed record ScreenInfoDto(int Width, int Height, int MonitorIndex, string Codec = "jpeg", int KeyframeIntervalMs = 0);

/// <summary>Which audio sources the agent should capture.</summary>
public sealed record AudioStartRequest(bool System, bool Microphone, string Codec = "opus", int SystemDevice = -1, int MicrophoneDevice = -1, int GateThreshold = 300);

public sealed record AudioDeviceDto(int Index, string Name);

public sealed record AudioDeviceListDto(AudioDeviceDto[] Render, AudioDeviceDto[] Capture);

/// <summary>PCM format of the audio streams; the server configures playback from it.</summary>
public sealed record AudioFormatDto(int SampleRate, int BitsPerSample, int Channels, bool System, bool Microphone, string Codec = "pcm", int MicChannels = 1);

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

public sealed record UserRenameRequest(string Name, string NewName);

public sealed record ScheduledTaskDto(string Name, string Status, string RunAs, string Action, string Scope = "");

public sealed record ScheduledTaskListDto(ScheduledTaskDto[] Tasks);

public sealed record ScheduledTaskCreateRequest(string Name, string Command, string Schedule, string Time, bool RunAsSystem = false);

public sealed record EventLogRequest(string Log, int Count, bool RecentErrors = false);

public sealed record EventLogEntryDto(string Time, string Level, string Source, string Message);

public sealed record EventLogDto(string Log, EventLogEntryDto[] Entries);

public sealed record AdminShellRequest(string Command);

public sealed record AdminShellResultDto(string Output, int ExitCode);

/// <summary>Answer to an elevation request: current admin state and whether a takeover was started.</summary>
public sealed record ElevateResultDto(bool Elevated, bool Started, string Message);

public sealed record LocalGroupDto(string Name, string Description, string[] Members);

public sealed record LocalGroupListDto(LocalGroupDto[] Groups);

public sealed record GroupMemberRequest(string Group, string Account, bool Add);

public sealed record DriverDto(string Name, string DisplayName, string StartMode, string ImagePath);

public sealed record DriverListDto(DriverDto[] Drivers);

public sealed record FirewallStateDto(bool Domain, bool Private, bool Public);

public sealed record FirewallSetRequest(bool Domain, bool Private, bool Public);

public sealed record FirewallRuleDto(string Name, string Direction, string Action, bool Enabled, string Application, string LocalPorts, string Protocol);

public sealed record FirewallRuleListDto(FirewallRuleDto[] Rules);

public sealed record FirewallRuleSetRequest(string Name, bool Enabled);

public sealed record FirewallRuleCreateRequest(string Name, string Direction, string Action, string Protocol, string LocalPorts, string Program);

public sealed record PrinterDefaultRequest(string Name);

public sealed record PrintJobDto(int Id, string Document, string Owner, int Pages, string Status);

public sealed record PrintJobListDto(PrintJobDto[] Jobs);

public sealed record PrintJobCancelRequest(int Id);

public sealed record DiskSpeedDto(double WriteMbps, double ReadMbps, long Bytes);

public sealed record RdpStateDto(bool Enabled);

public sealed record PnPDeviceDto(string Name, string Manufacturer, string Status, string Class, string DeviceId);

public sealed record PnPDeviceListDto(PnPDeviceDto[] Devices);

public sealed record DriverStartRequest(string Name, bool Enabled);

public sealed record SoftwareUninstallRequest(string Command);

public sealed record WindowActionRequest(int Pid, string Action);

public sealed record CleanupResultDto(long FilesDeleted, long BytesFreed);

public sealed record SessionIdRequest(int Id);

public sealed record LicenseInfoDto(string ProductName, string Edition, string DisplayVersion, string Build, string Owner, int LicenseStatus = 0, string PartialKey = "", bool RebootPending = false);

public sealed record MsiInstallRequest(string Path);

public sealed record ProductKeyDto(string Key);

public sealed record ProductKeyRequest(string Key);

public sealed record GrepMatchDto(string Path, int Line, string Text);

public sealed record GrepResultDto(GrepMatchDto[] Matches, bool Truncated);

public sealed record EnvSetRequest(string Scope, string Name, string Value);

public sealed record EnvDeleteRequest(string Scope, string Name);

public sealed record RegistrySearchRequest(string Hive, string Path, string Pattern, int MaxResults);

public sealed record RegistrySearchMatchDto(string Path, string Name, string Data);

public sealed record RegistrySearchResultDto(RegistrySearchMatchDto[] Matches, bool Truncated);

public sealed record PageFileDto(string Path, long InitialMb, long MaxMb);

public sealed record PageFileListDto(PageFileDto[] Entries);

public sealed record PageFileSetRequest(string Path, long InitialMb, long MaxMb);

public sealed record RestorePointRequest(string Description);

public sealed record StartProcessRequest(string Path, string Arguments);

public sealed record TaskChangeRequest(string Name, bool Enabled);

public sealed record HotFixDto(string Id, string Description, string InstalledOn);

public sealed record HotFixListDto(HotFixDto[] Updates);

// ---------------------------------------------------------------- diagnostics

public sealed record BatteryInfoDto(string Name, int ChargePercent, string Status, int EstimatedMinutes, string Chemistry, int DesignVoltageMv, string DeviceId = "", string Kind = "", bool? Online = null);

public sealed record BatteryListDto(
    BatteryInfoDto[] Devices,
    bool? AcOnline = null,
    string PowerSupplyState = "",
    string[]? UpsDevices = null,
    string CmosBattery = "");

public sealed record PendingCheckDto(string Name, bool Pending);

public sealed record PendingRebootDto(bool RebootRequired, PendingCheckDto[] Checks);

public sealed record CrashEntryDto(string Time, int EventId, string Source, string Details);

public sealed record CrashListDto(CrashEntryDto[] Crashes, int Minidumps);

public sealed record FontEntryDto(string Name, string File);

public sealed record FontListDto(FontEntryDto[] Fonts);

public sealed record FileAssociationDto(string Extension, string ProgId, string Command);

public sealed record AssociationListDto(FileAssociationDto[] Associations);

public sealed record CertificateEntryDto(string Store, string Subject, string Issuer, string Thumbprint, string Expires, bool HasPrivateKey);

public sealed record CertificateListDto(CertificateEntryDto[] Certificates);

public sealed record SmbShareDto(string Name, string Path, string Description);

public sealed record SmbSessionDto(string User, string Computer, int OpenFiles);

public sealed record SmbInfoDto(SmbShareDto[] Shares, SmbSessionDto[] Sessions, string[] OpenFiles);

public sealed record NfsShareDto(string Name, string Path, string Permission);

public sealed record NfsShareListDto(NfsShareDto[] Shares, string Note);

public sealed record AntivirusProductDto(string Name, string State, string Executable);

public sealed record AntivirusListDto(AntivirusProductDto[] Products);

public sealed record MemoryModuleDto(string Slot, long CapacityBytes, int SpeedMHz, string Manufacturer, string PartNumber);

public sealed record MemoryModuleListDto(MemoryModuleDto[] Modules, long TotalBytes);

public sealed record ProcessIoDto(int Pid, string Name, long ReadBytes, long WriteBytes, long ReadOperations, long WriteOperations);

public sealed record ProcessIoListDto(ProcessIoDto[] Processes);

public sealed record EolItemDto(string Component, string Version, string Status);

public sealed record EolReportDto(EolItemDto[] Items);

public sealed record StoragePoolDto(string Name, string Health, long SizeBytes, long AllocatedBytes);

public sealed record StorageDiskDto(string Name, string Media, string Health, long SizeBytes, string BusType);

public sealed record StorageInfoDto(StoragePoolDto[] Pools, StorageDiskDto[] Disks, string Note);

public sealed record CleanupTargetDto(string Path, long SizeBytes, bool Exists);

public sealed record CleanupEstimateDto(CleanupTargetDto[] Targets, long TotalBytes);

public sealed record AgentSummaryDto(string Os, string Machine, string User, int Processors, long RamBytes, int SoftwareCount, string Uptime, string AgentVersion);

public sealed record EnvironmentDiffEntryDto(string Name, string Machine, string User, string State);

public sealed record EnvironmentDiffDto(EnvironmentDiffEntryDto[] Entries);

public sealed record UsbDeviceDto(string Name, string Status, string DeviceId);

public sealed record UsbDeviceListDto(UsbDeviceDto[] Devices);

public sealed record PowerProfileDto(string Name, bool Active);

public sealed record PowerProfileListDto(PowerProfileDto[] Profiles, string Active);

public sealed record SecureBootDto(bool? SecureBoot, string TpmVersion, string TpmManufacturer, string TpmState);

public sealed record BitLockerVolumeDto(string Drive, string Status, string Protection, string Method);

public sealed record BitLockerListDto(BitLockerVolumeDto[] Volumes, string Note);

public sealed record HardwareErrorDto(string Time, int EventId, string Source, string Details);

public sealed record HardwareErrorListDto(HardwareErrorDto[] Errors);

public sealed record ThirdPartyServiceDto(string Name, string DisplayName, string State, string Account, string Path);

public sealed record ThirdPartyServiceListDto(ThirdPartyServiceDto[] Services);

public sealed record ActivationDto(string Product, string Status, string PartialKey, string GracePeriod);

public sealed record ActivationStatusDto(ActivationDto[] Products);

public sealed record SessionResourceDto(int SessionId, long MemoryBytes, double CpuSeconds);

public sealed record SessionResourceListDto(SessionResourceDto[] Sessions);

public sealed record PrinterDto(string Name, string Driver, string Port, string ShareName, string Status = "", bool Offline = false, int Jobs = 0);

public sealed record PrinterListDto(PrinterDto[] Printers);

public sealed record RunAsRequest(string FileName, string Arguments, string UserName, string Password, string? Domain);

public sealed record ProcessRunDto(int Pid, string FileName);

public sealed record JobRunRequest(string FileName, string Arguments, int MemoryLimitMb);

public sealed record JobStartRequest(string Command, string ShellType);

public sealed record JobInfoDto(int Id, int Pid, string Command, bool Running);

public sealed record JobListDto(JobInfoDto[] Jobs);

public sealed record JobOutputDto(int Id, string Output, bool Running);

public sealed record JobIdRequest(int Id);

public sealed record SocksConnectRequest(int Channel, string Host, int Port);

public sealed record CursorDto(int X, int Y);

/// <summary>
/// Remote cursor sample: position normalized (0..1) inside the captured area, the icon
/// hotspot in pixels, and the icon itself (base64 PNG) only when the shape changed.
/// </summary>
public sealed record RemoteCursorDto(double X, double Y, int HotspotX, int HotspotY, string? Shape = null);

public sealed record ConsentResultDto(bool Accepted);

public sealed record UpdateRequest(int Channel, long Size, string Hash = "");

public sealed record ReconnectRequest(string Host);

public sealed record ReconnectDto(string[] Hosts);

public sealed record UpdateDto(string Title, long SizeBytes, bool Downloaded);

public sealed record UpdateListDto(UpdateDto[] Updates);

public sealed record ServiceScheduleRequest(string Name, string Time);

public sealed record AclEntryDto(string Identity, string Rights, string Type, bool Inherited);

public sealed record FileAclDto(string Path, string Owner, AclEntryDto[] Entries);

public sealed record DiskDto(string Model, string InterfaceType, string MediaType, long SizeBytes, string Status, int Partitions);

public sealed record DiskListDto(DiskDto[] Disks);

public sealed record PartitionDto(string DeviceId, int DiskIndex, int Index, long SizeBytes, string Type);

public sealed record PartitionListDto(PartitionDto[] Partitions);

public sealed record SmartDto(string Instance, bool PredictFailure, int Reason);

public sealed record SmartAttributeDto(string Instance, int Id, string Name, int Value, uint Raw);

public sealed record SmartAttributeListDto(SmartAttributeDto[] Attributes);

public sealed record SmartListDto(SmartDto[] Entries);

public sealed record VolumeDto(string VolumePath, string[] MountPoints);

public sealed record VolumeListDto(VolumeDto[] Volumes);

public sealed record AssignLetterRequest(string VolumePath, string Letter);
