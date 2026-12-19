using System.Diagnostics;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Opens a media file with the desktop's default player (xdg-open).</summary>
internal sealed class MediaPlayerHost : IDisposable
{
    private Process? _process;

    public MediaInfoDto Play(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"File not found: {path}");
        }

        Stop();
        var (file, arguments) = Platform.IsMac
            ? ("open", new[] { path })
            : ("xdg-open", new[] { path });
        var info = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        _process = Process.Start(info);
        return new MediaInfoDto(path, "player");
    }

    public void Stop()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(true);
            }
        }
        catch
        {
            // Already exited.
        }

        _process?.Dispose();
        _process = null;
    }

    public void Dispose() => Stop();
}
