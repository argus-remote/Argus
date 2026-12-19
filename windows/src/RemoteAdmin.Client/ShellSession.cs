using System.Diagnostics;
using System.Text;

namespace RemoteAdmin.Client;

/// <summary>Interactive cmd.exe or PowerShell session whose output is streamed back to the server.</summary>
internal sealed class ShellSession : IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly Process _process;

    public ShellSession(int id, ClientConnection connection, string shellType, IReadOnlyDictionary<string, string>? environment = null)
    {
        var isPowerShell = string.Equals(shellType, "powershell", StringComparison.OrdinalIgnoreCase);
        var startInfo = isPowerShell
            ? new ProcessStartInfo("powershell.exe", "-NoLogo -NoExit -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $OutputEncoding=[System.Text.Encoding]::UTF8\"")
            : new ProcessStartInfo("cmd.exe", "/Q /K chcp 65001>nul");

        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                startInfo.Environment[name] = value;
            }
        }

        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;
        startInfo.StandardInputEncoding = Utf8NoBom;
        startInfo.StandardOutputEncoding = Utf8NoBom;
        startInfo.StandardErrorEncoding = Utf8NoBom;

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                _ = connection.SendShellOutputAsync(id, NormalizeEncoding(eventArgs.Data) + "\r\n", false);
            }
        };
        _process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                _ = connection.SendShellOutputAsync(id, NormalizeEncoding(eventArgs.Data) + "\r\n", true);
            }
        };
        _process.Exited += (_, _) =>
        {
            var exitCode = -1;
            try
            {
                exitCode = _process.ExitCode;
            }
            catch
            {
                // Process handle already released.
            }

            _ = connection.SendShellExitAsync(id, exitCode);
        };

        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>Repairs UTF-16LE output that was decoded as UTF-8 (NUL bytes between characters).</summary>
    private static string NormalizeEncoding(string data)
    {
        if (data.IndexOf('\0') < 0)
        {
            return data;
        }

        var bytes = Utf8NoBom.GetBytes(data);
        if (bytes.Length >= 2 && bytes.Length % 2 == 0)
        {
            var text = Encoding.Unicode.GetString(bytes);
            if (!text.Contains('\0'))
            {
                return text;
            }
        }

        return data.Replace("\0", "");
    }

    public void Write(string line, bool raw = false)    {
        if (raw)
        {
            _process.StandardInput.Write(line);
        }
        else
        {
            _process.StandardInput.WriteLine(line);
        }

        _process.StandardInput.Flush();
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(true);
            }
        }
        catch
        {
            // Already exited.
        }

        _process.Dispose();
    }
}
