using Microsoft.Win32;

namespace RemoteAdmin.Client;

internal static class RegistryHelper
{
    public static RegistryKey OpenBase(string hive) => hive switch
    {
        "HKEY_LOCAL_MACHINE" or "HKLM" => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default),
        "HKEY_CURRENT_USER" or "HKCU" => RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default),
        "HKEY_CLASSES_ROOT" or "HKCR" => RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Default),
        "HKEY_USERS" or "HKU" => RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default),
        "HKEY_CURRENT_CONFIG" or "HKCC" => RegistryKey.OpenBaseKey(RegistryHive.CurrentConfig, RegistryView.Default),
        _ => throw new ArgumentException($"Unknown registry hive '{hive}'")
    };

    public static string Format(RegistryValueKind kind, object? value) => kind switch
    {
        RegistryValueKind.String or RegistryValueKind.ExpandString => value as string ?? "",
        RegistryValueKind.DWord => value is int dword ? dword.ToString() : value?.ToString() ?? "",
        RegistryValueKind.QWord => value is long qword ? qword.ToString() : value?.ToString() ?? "",
        RegistryValueKind.Binary => value is byte[] bytes ? Convert.ToHexString(bytes) : "",
        RegistryValueKind.MultiString => value is string[] lines ? string.Join("\n", lines) : "",
        _ => value?.ToString() ?? ""
    };

    public static object Parse(RegistryValueKind kind, string data) => kind switch
    {
        RegistryValueKind.DWord => int.TryParse(data, out var dword)
            ? dword
            : throw new FormatException("DWORD values must be integers"),
        RegistryValueKind.QWord => long.TryParse(data, out var qword)
            ? qword
            : throw new FormatException("QWORD values must be integers"),
        RegistryValueKind.Binary => Convert.FromHexString(data.Replace(" ", "").Replace("-", "")),
        RegistryValueKind.MultiString => data.Replace("\r\n", "\n").Split('\n'),
        _ => data
    };
}
