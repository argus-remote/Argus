using System.Diagnostics;
using NAudio.Wave;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Plays a media file on the target machine: audio in-process (no window),
/// video through the default player.
/// </summary>
internal sealed class MediaPlayerHost : IDisposable
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".wma", ".aac", ".m4a", ".flac", ".ogg", ".opus"
    };

    private WaveOutEvent? _output;
    private MediaFoundationReader? _reader;
    private Process? _video;
    private int _disposed;

    public MediaInfoDto Play(string path)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException($"Media file not found: {path}");
        }

        if (AudioExtensions.Contains(Path.GetExtension(path)))
        {
            _reader = new MediaFoundationReader(path);
            _output = new WaveOutEvent();
            _output.Init(_reader);
            _output.Play();
            return new MediaInfoDto(path, "audio");
        }

        _video = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return new MediaInfoDto(path, "video");
    }

    public void Stop()
    {
        if (_output is not null)
        {
            try
            {
                _output.Stop();
            }
            catch
            {
                // Device already gone.
            }

            _output.Dispose();
            _output = null;
        }

        _reader?.Dispose();
        _reader = null;

        if (_video is not null)
        {
            try
            {
                if (!_video.HasExited)
                {
                    _video.Kill(true);
                }
            }
            catch
            {
                // Player already closed.
            }

            _video.Dispose();
            _video = null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        Stop();
    }
}
