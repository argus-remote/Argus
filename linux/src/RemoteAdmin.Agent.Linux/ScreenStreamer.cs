using System.Text;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Screen capture on Linux without native dependencies: the frames are produced by the
/// standard desktop tools (ImageMagick import, grim, scrot, ffmpeg) already in JPEG form.
/// The H.264/Media Foundation pipeline of the Windows agent does not exist here, so the
/// stream is always JPEG - the dashboard already supports that fallback.
/// </summary>
internal sealed class ScreenStreamer : IDisposable
{
    private readonly ClientConnection _connection;
    private readonly MonitorDto _monitor;
    private readonly int _maxWidth;
    private readonly int _quality;
    private readonly int _fps;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private string? _captureCommand;

    /// <summary>Marker: capture in-process through GDI (Windows dev builds).</summary>
    private const string GdiSentinel = "__gdi__";

    public ScreenStreamer(ClientConnection connection, MonitorDto monitor, int maxWidth, int quality, int fps, int maxKbps)
    {
        _connection = connection;
        _monitor = monitor;
        _maxWidth = Math.Clamp(maxWidth <= 0 ? 1600 : maxWidth, 320, 7680);
        _quality = Math.Clamp(quality <= 0 ? 55 : quality, 10, 95);
        _fps = Math.Clamp(fps <= 0 ? 10 : fps, 1, 30);
        Info = new ScreenInfoDto(monitor.Width, monitor.Height, monitor.Index, "jpeg", 0);
        _captureCommand = DetectCaptureCommand()
                          ?? throw new NotSupportedException(
                              "No screen capture tool available. On Linux install ImageMagick (import), grim, ffmpeg or scrot."
                              + (LastProbeErrors.Length > 0 ? " Details: " + LastProbeErrors : ""));
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public ScreenInfoDto Info { get; }

    public void RequestKeyframe()
    {
        // Every frame is a full JPEG: nothing to request.
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        var frameDelay = TimeSpan.FromMilliseconds(1000.0 / _fps);
        var failures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            try
            {
                _captureCommand ??= DetectCaptureCommand();
                if (_captureCommand is null)
                {
                    await Task.Delay(5000, cancellationToken);
                    continue;
                }

                var frame = CaptureFrame();
                if (IsImage(frame))
                {
                    failures = 0;
                    await _connection.SendScreenFrameAsync(frame, cancellationToken);
                }
                else
                {
                    failures++;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                failures++;
                _captureCommand = null;
            }

            if (failures >= 10)
            {
                // Display went away or tools broke: wait and re-detect.
                failures = 0;
                _captureCommand = null;
                await Task.Delay(5000, cancellationToken);
                continue;
            }

            var elapsed = Environment.TickCount64 - started;
            var wait = (long)frameDelay.TotalMilliseconds - elapsed;
            if (wait > 0)
            {
                await Task.Delay((int)wait, cancellationToken);
            }
        }
    }

    /// <summary>Builds the capture pipeline for the current session type, keeping the first one that works.</summary>
    private string? DetectCaptureCommand()
    {
        var (x, y, width, height) = (_monitor.X, _monitor.Y, _monitor.Width, _monitor.Height);
        var scale = width > _maxWidth ? $"-resize {_maxWidth}x " : "";
        var quality = _quality;

        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            // Development builds only: in-process GDI capture (no external tool, no antivirus trigger).
            return GdiSentinel;
        }

        if (Platform.IsMac)
        {
            candidates.Add("screencapture -x -t jpg /tmp/argus-mac.jpg && cat /tmp/argus-mac.jpg; rm -f /tmp/argus-mac.jpg");
            return Probe(candidates);
        }

        if (Platform.IsWayland)
        {
            if (Platform.HasTool("grim"))
            {
                var geometry = _monitor.Index < 0 ? "" : $"-g \"{x},{y} {width}x{height}\" ";
                candidates.Add($"grim {geometry}-t jpeg -q {quality} -");
            }
        }
        else
        {
            if (Platform.HasTool("import"))
            {
                var crop = _monitor.Index < 0 ? "" : $"-crop {width}x{height}+{x}+{y} ";
                candidates.Add(scale.Length > 0
                    ? $"import -window root {crop}jpg:- | convert - {scale}-quality {quality} jpg:-"
                    : $"import -window root {crop}-quality {quality} jpg:-");
            }

            if (Platform.HasTool("ffmpeg") && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                var display = Environment.GetEnvironmentVariable("DISPLAY");
                candidates.Add(
                    $"ffmpeg -hide_banner -loglevel quiet -f x11grab -video_size {width}x{height} -i {display}+{x},{y} -frames:v 1 " +
                    $"-vf scale='min({_maxWidth},iw)':-1 -f mjpeg -q:v {Math.Clamp(31 - quality / 4, 2, 31)} -");
            }

            if (Platform.HasTool("scrot"))
            {
                candidates.Add($"scrot -o -q {quality} /tmp/argus-scrot.jpg && cat /tmp/argus-scrot.jpg; rm -f /tmp/argus-scrot.jpg");
            }
        }

        return Probe(candidates);
    }

    /// <summary>Captures one frame: in-process GDI on Windows, external pipeline elsewhere.</summary>
    private byte[] CaptureFrame()
    {
        if (_captureCommand == GdiSentinel)
        {
            var region = _monitor.Index < 0 ? (0, 0, 0, 0) : (_monitor.X, _monitor.Y, _monitor.Width, _monitor.Height);
            return GdiCapture.CapturePng(_maxWidth, region.Item1, region.Item2, region.Item3, region.Item4);
        }

        return RunCapture(_captureCommand!);
    }

    private static bool IsImage(byte[] data) =>
        data.Length > 512
        && ((data[0] == 0xFF && data[1] == 0xD8) || (data[0] == 0x89 && data[1] == 0x50));

    /// <summary>Runs a capture pipeline through the native shell of the host.</summary>
    private static byte[] RunCapture(string command)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows capture uses GDI.");
        }

        return Platform.ExecBytes("/bin/bash", new[] { "-c", command }, timeoutMs: 15000);
    }

    /// <summary>Last probe failures, included in the error shown by the dashboard.</summary>
    public static string LastProbeErrors { get; private set; } = "";

    /// <summary>Keeps the first capture pipeline that produces a valid JPEG.</summary>
    private static string? Probe(List<string> candidates)
    {
        var errors = new List<string>();
        foreach (var candidate in candidates)
        {
            try
            {
                var probe = RunCapture(candidate);
                if (probe.Length > 512 && probe[0] == 0xFF && probe[1] == 0xD8)
                {
                    return candidate;
                }

                errors.Add($"{candidate.Split(' ')[0]}: {probe.Length} bytes, not a JPEG" +
                           (probe.Length > 0 && probe.Length < 4096
                               ? " [" + System.Text.Encoding.UTF8.GetString(probe).Replace('\r', ' ').Replace('\n', ' ').Trim() + "]"
                               : ""));
            }
            catch (Exception exception)
            {
                errors.Add($"{candidate.Split(' ')[0]}: {exception.Message}");
            }
        }

        LastProbeErrors = string.Join("; ", errors);
        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Loop already stopped.
        }

        _cts.Dispose();
    }
}
