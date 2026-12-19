namespace RemoteAdmin.Client;

// Payload shapes for commands sent by the server. Property names match the
// camelCase JSON produced by the shared protocol serializer.

internal sealed record MouseInputRequest(string Action, double X, double Y, string? Button, int Delta);

internal sealed record KeyInputRequest(int Vk, bool Down);

internal sealed record TouchInputRequest(double X, double Y, string Action);

internal sealed record ControlStateRequest(bool Active);

internal sealed record TextInputRequest(string Text);

internal sealed record PathRequest(string Path);

internal sealed record RenameRequest(string Path, string NewPath);

internal sealed record CopyRequest(string Path, string NewPath, bool Overwrite, bool PreserveMetadata = false);

internal sealed record SearchRequest(string Path, string Pattern, int MaxResults, long MinSize = 0, int ModifiedWithinDays = 0, string Attributes = "");

internal sealed record KillRequest(int Pid, bool Tree);

internal sealed record PriorityRequest(int Pid, string Priority);

internal sealed record PidRequest(int Pid);

internal sealed record IoPriorityRequest(int Pid, string Priority);

internal sealed record SuspendUserRequest(string User, bool Suspend);

internal sealed record SignatureSearchRequest(string Path, string Signature, int MaxResults);

internal sealed record CompareRequest(string Path, string OtherPath);

internal sealed record ShellStartRequest(string ShellType, Dictionary<string, string>? Environment = null);

internal sealed record ShellWriteRequest(int ShellId, string Line, bool Raw = false);

internal sealed record ShellStopRequest(int ShellId);

internal sealed record ScreenStartRequest(int Monitor, int MaxWidth, int Quality, int Fps, int MaxKbps = 0, int X = 0, int Y = 0, int Width = 0, int Height = 0, string Codec = "auto");

internal sealed record RegistryRequest(string Hive, string Path);

internal sealed record RegistryWriteRequest(string Hive, string Path, string Name, string Type, string Data);

internal sealed record RegistryValueRequest(string Hive, string Path, string Name);

internal sealed record DownloadRequest(string Path, int Channel, bool Compress = false, long Offset = 0, long Length = 0);

internal sealed record ChannelRequest(int Channel);

internal sealed record ReadTextRequest(string Path, int MaxBytes, long Offset = 0);

internal sealed record WriteTextRequest(string Path, string Text);

internal sealed record UploadRequest(string Path, int Channel, long Size, long Offset = 0, bool Compress = false);

internal sealed record HashRequest(string Path, string Algorithm = "SHA-256");

internal sealed record GrepRequest(string Path, string Pattern, int MaxResults = 200);

internal sealed record PowerRequest(string Action, int DelaySeconds);

internal sealed record ServiceControlRequest(string Name, string Action, string? StartupType);

internal sealed record ServiceDetailsRequest(string Name);

internal sealed record StartupDeleteRequest(string Location, string Name, string Command);

internal sealed record PingRequest(string Host, int Count);

internal sealed record HostRequest(string Host);

internal sealed record TestPortRequest(string Host, int Port, int TimeoutMs);

internal sealed record MessageRequest(string? Title, string? Text);

internal sealed record ClipboardSetRequest(string? Text, string? Image = null);
