using System.Diagnostics;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Audio capture on Linux through parec (PulseAudio/PipeWire): the system output is
/// captured from the sink monitor, the microphone from the default source, and the
/// raw PCM frames are streamed to the dashboard which resamples them for playback.
/// </summary>
internal sealed class AudioStreamer : IDisposable
{
    public const int SampleRate = 48000;
    public const int BitsPerSample = 16;

    private readonly ClientConnection _connection;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Process> _processes = new();
    private readonly List<Task> _loops = new();

    public AudioStreamer(ClientConnection connection) => _connection = connection;

    /// <summary>Render (outputs) and capture (inputs) devices from pactl (Linux) or NAudio (Windows).</summary>
    public static AudioDeviceListDto ListDevices()
    {
        if (OperatingSystem.IsWindows())
        {
            var capture = new List<AudioDeviceDto>();
            try
            {
                for (var index = 0; index < NAudio.Wave.WaveInEvent.DeviceCount; index++)
                {
                    capture.Add(new AudioDeviceDto(index, NAudio.Wave.WaveInEvent.GetCapabilities(index).ProductName));
                }
            }
            catch
            {
                // No capture device.
            }

            return new AudioDeviceListDto(Array.Empty<AudioDeviceDto>(), capture.ToArray());
        }

        if (!Platform.HasTool("pactl"))
        {
            return new AudioDeviceListDto(Array.Empty<AudioDeviceDto>(), Array.Empty<AudioDeviceDto>());
        }

        var render = ParseDevices("sinks");
        var sources = ParseDevices("sources");
        return new AudioDeviceListDto(render, sources);
    }

    private static AudioDeviceDto[] ParseDevices(string kind)
    {
        try
        {
            var (_, output) = Platform.Exec("pactl", new[] { "list", "short", kind }, timeoutMs: 10000);
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('\t'))
                .Where(parts => parts.Length >= 2 && int.TryParse(parts[0], out _))
                .Select(parts => new AudioDeviceDto(int.Parse(parts[0]), parts[1]))
                .ToArray();
        }
        catch
        {
            return Array.Empty<AudioDeviceDto>();
        }
    }

    public (bool System, bool Microphone, string Codec, int SystemChannels, int MicrophoneChannels) Configure(
        bool system,
        bool microphone,
        string codec,
        int systemDevice,
        int microphoneDevice,
        int gateThreshold)
    {
        if (!system && !microphone)
        {
            return (false, false, "pcm", 0, 0);
        }

        if (OperatingSystem.IsWindows())
        {
            return ConfigureWindows(system, microphone, microphoneDevice);
        }

        EnsureAudioTools();

        if (system)
        {
            var sink = systemDevice >= 0
                ? DeviceName("sinks", systemDevice) + ".monitor"
                : "@DEFAULT_MONITOR@";
            StartCapture(Commands.AudioSystemChannel, 2, sink, "system");
        }

        if (microphone)
        {
            var source = microphoneDevice >= 0
                ? DeviceName("sources", microphoneDevice)
                : "@DEFAULT_SOURCE@";
            StartCapture(Commands.AudioMicrophoneChannel, 1, source, "microphone");
        }

        return (system, microphone, "pcm", system ? 2 : 0, microphone ? 1 : 0);
    }

    private static string DeviceName(string kind, int index)
    {
        var device = ParseDevices(kind).FirstOrDefault(candidate => candidate.Index == index)
                     ?? throw new ArgumentException($"Audio device {index} not found.");
        return device.Name;
    }

    // ---------------------------------------------------------------- Windows capture (dev builds)

    private NAudio.Wave.IWaveIn? _windowsSystemCapture;
    private NAudio.Wave.IWaveIn? _windowsMicrophoneCapture;

    /// <summary>
    /// Windows capture with NAudio, like the Windows agent: WASAPI loopback for the
    /// system sound, waveIn for the microphone. Frames are converted to 16-bit PCM.
    /// </summary>
    private (bool, bool, string, int, int) ConfigureWindows(bool system, bool microphone, int microphoneDevice)
    {
        if (system)
        {
            var loopback = new NAudio.Wave.WasapiLoopbackCapture();
            _windowsSystemCapture = loopback;
            loopback.DataAvailable += (_, eventArgs) =>
                SendWindowsFrame(Commands.AudioSystemChannel, eventArgs.Buffer, eventArgs.BytesRecorded, loopback.WaveFormat);
            loopback.StartRecording();
        }

        if (microphone)
        {
            var waveIn = new NAudio.Wave.WaveInEvent
            {
                WaveFormat = new NAudio.Wave.WaveFormat(SampleRate, BitsPerSample, 1),
                DeviceNumber = microphoneDevice >= 0 ? microphoneDevice : 0
            };
            _windowsMicrophoneCapture = waveIn;
            waveIn.DataAvailable += (_, eventArgs) =>
            {
                var pcm = new byte[eventArgs.BytesRecorded];
                Buffer.BlockCopy(eventArgs.Buffer, 0, pcm, 0, eventArgs.BytesRecorded);
                _ = _connection.SendAudioFrameAsync(Commands.AudioMicrophoneChannel, pcm, _cts.Token);
            };
            waveIn.StartRecording();
        }

        return (system, microphone, "pcm", system ? 2 : 0, microphone ? 1 : 0);
    }

    /// <summary>Converts the IEEE-float WASAPI buffer to 16-bit PCM and sends it to the dashboard.</summary>
    private void SendWindowsFrame(int channel, byte[] buffer, int count, NAudio.Wave.WaveFormat format)
    {
        try
        {
            byte[] pcm;
            if (format.Encoding == NAudio.Wave.WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
            {
                var samples = count / 4;
                pcm = new byte[samples * 2];
                for (var i = 0; i < samples; i++)
                {
                    var value = BitConverter.ToSingle(buffer, i * 4);
                    var scaled = (short)Math.Clamp(value * 32767f, short.MinValue, short.MaxValue);
                    pcm[i * 2] = (byte)scaled;
                    pcm[i * 2 + 1] = (byte)(scaled >> 8);
                }
            }
            else
            {
                pcm = new byte[count];
                Buffer.BlockCopy(buffer, 0, pcm, 0, count);
            }

            _ = _connection.SendAudioFrameAsync(channel, pcm, _cts.Token);
        }
        catch
        {
            // Never let one frame kill the capture.
        }
    }

    // ---------------------------------------------------------------- dependencies

    /// <summary>
    /// parec (and pactl) come with the PulseAudio/PipeWire utilities. When they are
    /// missing, install the package automatically (directly as root, with passwordless
    /// sudo, or through the desktop's pkexec prompt).
    /// </summary>
    private static void EnsureAudioTools()
    {
        if (Platform.HasTool("parec"))
        {
            return;
        }

        Console.WriteLine("[*] Audio capture tools missing - trying to install them.");
        var (manager, package, installArguments) = DetectPackageManager();
        if (manager is null)
        {
            throw new NotSupportedException(
                "parec is required for audio capture and no supported package manager was found. " +
                "Install PulseAudio/PipeWire utilities (parec, pactl) and retry.");
        }

        string? error = null;
        foreach (var prefix in PrivilegePrefixes())
        {
            var (exitCode, output) = Platform.Exec(prefix[0], prefix.Skip(1).Concat(installArguments).ToArray(), timeoutMs: 300000);
            if (exitCode == 0)
            {
                error = null;
                break;
            }

            error = output.Trim();
        }

        if (!Platform.HasTool("parec"))
        {
            throw new NotSupportedException(
                $"The audio tools could not be installed ({manager} install {package}). " +
                (string.IsNullOrEmpty(error) ? "" : "Details: " + error) +
                $"\nRun manually: sudo {manager} install {package}");
        }

        Console.WriteLine("[+] Audio capture tools installed.");
    }

    /// <summary>Package manager and install command for the audio tools on this distribution.</summary>
    private static (string? Manager, string Package, string[] InstallArguments) DetectPackageManager()
    {
        if (Platform.HasTool("apt-get"))
        {
            return ("apt-get", "pulseaudio-utils", new[] { "install", "-y", "pulseaudio-utils" });
        }

        if (Platform.HasTool("dnf"))
        {
            return ("dnf", "pulseaudio-utils", new[] { "install", "-y", "pulseaudio-utils" });
        }

        if (Platform.HasTool("yum"))
        {
            return ("yum", "pulseaudio-utils", new[] { "install", "-y", "pulseaudio-utils" });
        }

        if (Platform.HasTool("zypper"))
        {
            return ("zypper", "pulseaudio-utils", new[] { "--non-interactive", "install", "pulseaudio-utils" });
        }

        if (Platform.HasTool("pacman"))
        {
            return ("pacman", "libpulse", new[] { "-S", "--noconfirm", "libpulse" });
        }

        return (null, "", Array.Empty<string>());
    }

    /// <summary>Ways to get root, most discreet first: direct, passwordless sudo, desktop pkexec.</summary>
    private static IEnumerable<string[]> PrivilegePrefixes()
    {
        if (Platform.IsElevated)
        {
            yield return Array.Empty<string>();
            yield break;
        }

        if (Platform.HasTool("sudo"))
        {
            var (exitCode, _) = Platform.Exec("sudo", new[] { "-n", "true" }, timeoutMs: 5000);
            if (exitCode == 0)
            {
                yield return new[] { "sudo", "-n" };
            }
        }

        if (Platform.HasDisplay && Platform.HasTool("pkexec"))
        {
            yield return new[] { "pkexec" };
        }
    }

    private void StartCapture(int channel, int channels, string device, string label)
    {
        var process = Platform.StartStreaming("parec", new[]
        {
            "--format=s16le",
            $"--rate={SampleRate}",
            $"--channels={channels}",
            $"--device={device}",
            "--latency-msec=40"
        });
        lock (_processes)
        {
            _processes.Add(process);
        }

        _loops.Add(Task.Run(() => ReadLoopAsync(process, channel, channels, label, _cts.Token)));
    }

    private async Task ReadLoopAsync(Process process, int channel, int channels, string label, CancellationToken cancellationToken)
    {
        // 20 ms frames.
        var chunkSize = SampleRate * channels * (BitsPerSample / 8) / 50;
        var buffer = new byte[chunkSize];
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = 0;
                while (read < chunkSize)
                {
                    var got = await stream.ReadAsync(buffer.AsMemory(read, chunkSize - read), cancellationToken);
                    if (got == 0)
                    {
                        return;
                    }

                    read += got;
                }

                await _connection.SendAudioFrameAsync(channel, buffer.ToArray(), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch
        {
            // Device disappeared: stop this stream silently.
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                }
            }
            catch
            {
                // Already exited.
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _windowsSystemCapture?.StopRecording(); _windowsSystemCapture?.Dispose(); } catch { /* already stopped */ }
        try { _windowsMicrophoneCapture?.StopRecording(); _windowsMicrophoneCapture?.Dispose(); } catch { /* already stopped */ }
        lock (_processes)
        {
            foreach (var process in _processes)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }

                    process.Dispose();
                }
                catch
                {
                    // Already exited.
                }
            }

            _processes.Clear();
        }

        try
        {
            Task.WaitAll(_loops.ToArray(), TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Loops already stopped.
        }

        _cts.Dispose();
    }
}
