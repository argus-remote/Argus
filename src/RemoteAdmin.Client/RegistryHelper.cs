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

    /// <summary>Breadth-first search of value names and data under a hive path.</summary>
    public static RemoteAdmin.Shared.RegistrySearchResultDto Search(RemoteAdmin.Shared.RegistrySearchRequest request)
    {
        var pattern = request.Pattern ?? "";
        if (pattern.Length == 0)
        {
            throw new ArgumentException("A search pattern is required.");
        }

        var max = Math.Clamp(request.MaxResults <= 0 ? 200 : request.MaxResults, 1, 1000);
        var matches = new List<RemoteAdmin.Shared.RegistrySearchMatchDto>();
        using var baseKey = OpenBase(request.Hive);
        var pending = new Stack<string>();
        pending.Push(request.Path ?? "");

        while (pending.Count > 0 && matches.Count < max)
        {
            var path = pending.Pop();
            RegistryKey? key = null;
            try
            {
                key = path.Length == 0 ? baseKey : baseKey.OpenSubKey(path);
                if (key is null)
                {
                    continue;
                }

                foreach (var name in key.GetValueNames())
                {
                    try
                    {
                        var data = Format(key.GetValueKind(name), key.GetValue(name));
                        if (!name.Contains(pattern, StringComparison.OrdinalIgnoreCase)
                            && !data.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        matches.Add(new RemoteAdmin.Shared.RegistrySearchMatchDto(path, name, data));
                        if (matches.Count >= max)
                        {
                            break;
                        }
                    }
                    catch
                    {
                        // Value unreadable.
                    }
                }

                foreach (var subName in key.GetSubKeyNames())
                {
                    pending.Push(path.Length == 0 ? subName : path + "\\" + subName);
                }
            }
            catch
            {
                // Key unreadable.
            }
            finally
            {
                if (key is not null && !ReferenceEquals(key, baseKey))
                {
                    key.Dispose();
                }
            }
        }

        return new RemoteAdmin.Shared.RegistrySearchResultDto(matches.ToArray(), matches.Count >= max);
    }
}
