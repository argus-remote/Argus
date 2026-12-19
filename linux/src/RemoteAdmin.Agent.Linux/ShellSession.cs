using System.Diagnostics;
using System.Text;

namespace RemoteAdmin.Client;

/// <summary>Interactive bash, sh, zsh or pwsh session whose output is streamed back to the server.</summary>
internal sealed class ShellSession : IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly Process _process;

    public ShellSession(int id, ClientConnection connection, string shellType)
    {
        var (file, arguments) = shellType switch
        {
            "pwsh" => ("pwsh", new[] { "-NoLogo", "-NoExit" }),
            "python3" => ("python3", new[] { "-i" }),
            "zsh" => ("/bin/zsh", new[] { "-i" }),
            "sh" => ("/bin/sh", new[] { "-i" }),
            _ => ("/bin/bash", new[] { "-i" })
        };

        var startInfo = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["TERM"] = "xterm-256color";
        if (!startInfo.Environment.ContainsKey("LANG"))
        {
            startInfo.Environment["LANG"] = "C.UTF-8";
        }
        startInfo.StandardInputEncoding = Utf8NoBom;
        startInfo.StandardOutputEncoding = Utf8NoBom;
        startInfo.StandardErrorEncoding = Utf8NoBom;

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                _ = connection.SendShellOutputAsync(id, eventArgs.Data + "\n", false);
            }
        };
        _process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                _ = connection.SendShellOutputAsync(id, eventArgs.Data + "\n", true);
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

    public void Write(string line)
    {
        _process.StandardInput.WriteLine(line);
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
