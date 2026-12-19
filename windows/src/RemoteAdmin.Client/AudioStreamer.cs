using System.Threading.Channels;
using Concentus;
using Concentus.Enums;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>
/// Captures the system output (WASAPI loopback) and/or the default microphone,
/// converts both to 16 kHz mono 16-bit PCM and streams them as binary frames.
/// </summary>
internal sealed class AudioStreamer : IDisposable
{
    public const int SampleRate = 16000;
    public const int BitsPerSample = 16;
    public const int Channels = 1;

    private readonly ClientConnection _connection;
    private readonly List<AudioStream> _streams = new();

    public AudioStreamer(ClientConnection connection) => _connection = connection;

    /// <summary>Stops every running capture, then starts the requested sources.</summary>
    public (bool System, bool Microphone, string Codec, int SystemChannels, int MicrophoneChannels) Configure(
        bool system, bool microphone, string codec, int systemDevice, int microphoneDevice, int gateThreshold)
    {
        StopAll();
        Codec = string.Equals(codec, "pcm", StringComparison.OrdinalIgnoreCase) ? "pcm" : "opus";
        GateThreshold = Math.Clamp(gateThreshold, 0, 5000);
        var systemStarted = false;
        var microphoneStarted = false;
        var systemChannels = 1;
        var microphoneChannels = 1;
        if (system)
        {
            systemStarted = TryStart(() => CreateLoopback(systemDevice), Commands.AudioSystemChannel, 2, out systemChannels);
        }

        if (microphone)
        {
            microphoneStarted = TryStart(() => CreateCapture(microphoneDevice), Commands.AudioMicrophoneChannel, 1, out microphoneChannels);
        }
        return (systemStarted, microphoneStarted, Codec, systemChannels, microphoneChannels);
    }

    private static WasapiLoopbackCapture CreateLoopback(int deviceIndex)
    {
        if (deviceIndex < 0)
        {
            return new WasapiLoopbackCapture();
        }

        using var enumerator = new MMDeviceEnumerator();
        return new WasapiLoopbackCapture(enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)[deviceIndex]);
    }

    private static WasapiCapture CreateCapture(int deviceIndex)
    {
        if (deviceIndex < 0)
        {
            return new WasapiCapture();
        }

        using var enumerator = new MMDeviceEnumerator();
        return new WasapiCapture(enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)[deviceIndex]);
    }

    /// <summary>Render and capture devices available on this machine.</summary>
    public static AudioDeviceListDto ListDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var render = new List<AudioDeviceDto>();
        var index = 0;
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                render.Add(new AudioDeviceDto(index++, device.FriendlyName));
            }
        }

        var capture = new List<AudioDeviceDto>();
        index = 0;
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
            {
                capture.Add(new AudioDeviceDto(index++, device.FriendlyName));
            }
        }

        return new AudioDeviceListDto(render.ToArray(), capture.ToArray());
    }

    /// <summary>Negotiated codec: "opus" (default) or "pcm".</summary>
    public string Codec { get; private set; } = "opus";

    /// <summary>Silence threshold of the noise gate (0 disables it).</summary>
    public int GateThreshold { get; private set; } = 300;

    private bool TryStart(Func<IWaveIn> createCapture, int channel, int maxChannels, out int channels)
    {
        channels = 1;
        IWaveIn? capture = null;
        try
        {
            capture = createCapture();
            channels = Math.Clamp(capture.WaveFormat.Channels, 1, maxChannels);
            _streams.Add(new AudioStream(_connection, capture, channel, Codec, channels, GateThreshold));
            return true;
        }
        catch
        {
            try
            {
                capture?.Dispose();
            }
            catch
            {
                // Already gone.
            }

            return false;
        }
    }

    private void StopAll()
    {
        foreach (var stream in _streams)
        {
            stream.Dispose();
        }

        _streams.Clear();
    }

    public void Dispose() => StopAll();

    /// <summary>One captured source: device -> 16 kHz mono PCM -> bounded queue -> network sender.</summary>
    private sealed class AudioStream : IDisposable
    {
        private readonly IWaveIn _capture;
        private readonly Channel<byte[]> _queue;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _sender;
        private readonly IOpusEncoder _encoder;
        private readonly byte[] _pcmPending = new byte[8192];
        private readonly short[] _pcmFrame;
        private readonly byte[] _encoded = new byte[2048];
        private readonly int _channels;
        private int _pcmPendingCount;
        private double _position;
        private int _disposed;
        private readonly string _codec;
        private readonly int _gateThreshold;
        private long _lastLoudTimestamp;

        public AudioStream(ClientConnection connection, IWaveIn capture, int channel, string codec, int channels, int gateThreshold)
        {
            _capture = capture;
            _codec = codec;
            _channels = Math.Clamp(channels, 1, 2);
            _gateThreshold = gateThreshold;
            _encoder = OpusCodecFactory.CreateEncoder(SampleRate, _channels, OpusApplication.OPUS_APPLICATION_AUDIO, null!);
            _pcmFrame = new short[320 * _channels];
            _queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(50)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true
            });

            _capture.DataAvailable += OnDataAvailable;
            _capture.RecordingStopped += OnRecordingStopped;
            _sender = Task.Run(() => SendLoopAsync(connection, channel));
            _capture.StartRecording();
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs eventArgs)
        {
            try
            {
                var pcm = ConvertToPcm(eventArgs.Buffer, eventArgs.BytesRecorded, _capture.WaveFormat, ref _position, _channels);
                EnqueuePcm(pcm);
            }
            catch
            {
                // Skip a buffer that could not be converted.
            }
        }

        /// <summary>Buffers PCM and emits Opus frames (or raw PCM), with a simple silence gate.</summary>
        private void EnqueuePcm(byte[] pcm)
        {
            var frameBytes = _pcmFrame.Length * 2;
            var offset = 0;
            while (offset < pcm.Length)
            {
                var copy = Math.Min(pcm.Length - offset, _pcmPending.Length - _pcmPendingCount);
                Buffer.BlockCopy(pcm, offset, _pcmPending, _pcmPendingCount, copy);
                _pcmPendingCount += copy;
                offset += copy;

                while (_pcmPendingCount >= frameBytes)
                {
                    Buffer.BlockCopy(_pcmPending, 0, _pcmFrame, 0, frameBytes);

                    var isLoud = false;
                    foreach (var sample in _pcmFrame)
                    {
                        if (Math.Abs((int)sample) > _gateThreshold)
                        {
                            isLoud = true;
                            break;
                        }
                    }

                    if (isLoud)
                    {
                        _lastLoudTimestamp = Environment.TickCount64;
                    }

                    var keep = _gateThreshold <= 0 || isLoud || Environment.TickCount64 - _lastLoudTimestamp < 700;
                    if (keep)
                    {
                        if (_codec == "pcm")
                        {
                            _queue.Writer.TryWrite(_pcmFrame.SelectMany(BitConverter.GetBytes).ToArray());
                        }
                        else
                        {
                            var written = _encoder.Encode(_pcmFrame, _pcmFrame.Length / _channels, _encoded, _encoded.Length);
                            if (written > 0)
                            {
                                _queue.Writer.TryWrite(_encoded[..written]);
                            }
                        }
                    }

                    _pcmPendingCount -= frameBytes;
                    if (_pcmPendingCount > 0)
                    {
                        Buffer.BlockCopy(_pcmPending, frameBytes, _pcmPending, 0, _pcmPendingCount);
                    }
                }
            }
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs eventArgs) => _queue.Writer.TryComplete();

        private async Task SendLoopAsync(ClientConnection connection, int channel)
        {
            try
            {
                await foreach (var chunk in _queue.Reader.ReadAllAsync(_cts.Token))
                {
                    await connection.SendAudioFrameAsync(channel, chunk, _cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Connection closed or stream stopped.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            _cts.Cancel();
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            try
            {
                _capture.StopRecording();
            }
            catch
            {
                // Already stopped.
            }

            _queue.Writer.TryComplete();
            try
            {
                _sender.Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Sender did not stop in time.
            }

            // WASAPI teardown joins the capture thread and can block: never do it on
            // the thread that handles the stop request.
            var capture = _capture;
            _ = Task.Run(() =>
            {
                try
                {
                    capture.Dispose();
                }
                catch
                {
                    // Already gone.
                }
            });

            if (_sender.IsCompleted)
            {
                _cts.Dispose();
            }
        }

        /// <summary>
        /// Converts one captured buffer (float, 16/24/32-bit PCM, any rate/channels)
        /// into 16 kHz 16-bit PCM (mono or stereo) using linear interpolation.
        /// </summary>
        private static byte[] ConvertToPcm(byte[] buffer, int bytesRecorded, WaveFormat format, ref double position, int outputChannels)
        {
            var sourceChannels = Math.Max(1, format.Channels);
            var bytesPerSample = Math.Max(1, format.BitsPerSample / 8);
            var frameSize = bytesPerSample * sourceChannels;
            var frames = bytesRecorded / frameSize;
            if (frames < 2)
            {
                return Array.Empty<byte>();
            }

            var ratio = format.SampleRate / (double)SampleRate;
            var outputFrames = (int)Math.Floor((frames - 1 - position) / ratio) + 1;
            if (outputFrames <= 0)
            {
                return Array.Empty<byte>();
            }

            var output = new byte[outputFrames * outputChannels * 2];
            var write = 0;
            for (var i = 0; i < outputFrames; i++)
            {
                var sourcePosition = position + i * ratio;
                var index = (int)sourcePosition;
                var fraction = sourcePosition - index;
                for (var channel = 0; channel < outputChannels; channel++)
                {
                    float first;
                    float second;
                    if (outputChannels == 1)
                    {
                        first = ReadFrameAverage(buffer, index, format, sourceChannels, bytesPerSample);
                        second = ReadFrameAverage(buffer, index + 1, format, sourceChannels, bytesPerSample);
                    }
                    else
                    {
                        var sourceChannel = Math.Min(channel, sourceChannels - 1);
                        first = ReadSample(buffer, index, format, sourceChannels, bytesPerSample, sourceChannel);
                        second = ReadSample(buffer, index + 1, format, sourceChannels, bytesPerSample, sourceChannel);
                    }

                    var value = (short)Math.Clamp((first + (second - first) * fraction) * short.MaxValue, short.MinValue, short.MaxValue);
                    output[write++] = (byte)(value & 0xFF);
                    output[write++] = (byte)((value >> 8) & 0xFF);
                }
            }

            position += outputFrames * ratio - frames;
            if (position < 0)
            {
                position = 0;
            }

            return output;
        }

        private static float ReadFrameAverage(byte[] buffer, int frame, WaveFormat format, int channels, int bytesPerSample)
        {
            var sum = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                sum += ReadSample(buffer, frame, format, channels, bytesPerSample, channel);
            }

            return sum / channels;
        }

        private static float ReadSample(byte[] buffer, int frame, WaveFormat format, int channels, int bytesPerSample, int channel)
        {
            var sampleOffset = (frame * channels + channel) * bytesPerSample;
            return format.Encoding switch
            {
                WaveFormatEncoding.IeeeFloat when bytesPerSample == 4 => BitConverter.ToSingle(buffer, sampleOffset),
                WaveFormatEncoding.Pcm when bytesPerSample == 2 => BitConverter.ToInt16(buffer, sampleOffset) / 32768f,
                WaveFormatEncoding.Pcm when bytesPerSample == 3 => SignExtend24(buffer, sampleOffset) / 8388608f,
                WaveFormatEncoding.Pcm when bytesPerSample == 4 => BitConverter.ToInt32(buffer, sampleOffset) / 2147483648f,
                _ => 0f
            };
        }
        private static int SignExtend24(byte[] buffer, int offset)
        {
            var value = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16);
            return (value << 8) >> 8;
        }
    }
}
