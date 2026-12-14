using System.Threading.Channels;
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
    public (bool System, bool Microphone) Configure(bool system, bool microphone)
    {
        StopAll();
        var systemStarted = system && TryStart(() => new WasapiLoopbackCapture(), Commands.AudioSystemChannel);
        var microphoneStarted = microphone && TryStart(() => new WasapiCapture(), Commands.AudioMicrophoneChannel);
        return (systemStarted, microphoneStarted);
    }

    private bool TryStart(Func<IWaveIn> createCapture, int channel)
    {
        IWaveIn? capture = null;
        try
        {
            capture = createCapture();
            _streams.Add(new AudioStream(_connection, capture, channel));
            return true;
        }
        catch
        {
            // No device, or the device refuses the requested mode: the source is simply skipped.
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
        private double _position;
        private int _disposed;

        public AudioStream(ClientConnection connection, IWaveIn capture, int channel)
        {
            _capture = capture;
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
                var pcm = ConvertToPcm(eventArgs.Buffer, eventArgs.BytesRecorded, _capture.WaveFormat, ref _position);
                if (pcm.Length > 0)
                {
                    _queue.Writer.TryWrite(pcm);
                }
            }
            catch
            {
                // Skip a buffer that could not be converted.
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
        /// into 16 kHz mono 16-bit PCM using linear interpolation.
        /// </summary>
        private static byte[] ConvertToPcm(byte[] buffer, int bytesRecorded, WaveFormat format, ref double position)
        {
            var channels = Math.Max(1, format.Channels);
            var bytesPerSample = Math.Max(1, format.BitsPerSample / 8);
            var frameSize = bytesPerSample * channels;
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

            var output = new byte[outputFrames * 2];
            for (var i = 0; i < outputFrames; i++)
            {
                var sourcePosition = position + i * ratio;
                var index = (int)sourcePosition;
                var fraction = sourcePosition - index;
                var first = ReadMono(buffer, index, format, channels, bytesPerSample);
                var second = ReadMono(buffer, index + 1, format, channels, bytesPerSample);
                var value = (short)Math.Clamp((first + (second - first) * fraction) * short.MaxValue, short.MinValue, short.MaxValue);
                output[i * 2] = (byte)(value & 0xFF);
                output[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
            }

            position += outputFrames * ratio - frames;
            if (position < 0)
            {
                position = 0;
            }

            return output;
        }

        private static float ReadMono(byte[] buffer, int frame, WaveFormat format, int channels, int bytesPerSample)
        {
            var offset = frame * channels * bytesPerSample;
            var sum = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                var sampleOffset = offset + channel * bytesPerSample;
                sum += format.Encoding switch
                {
                    WaveFormatEncoding.IeeeFloat when bytesPerSample == 4 => BitConverter.ToSingle(buffer, sampleOffset),
                    WaveFormatEncoding.Pcm when bytesPerSample == 2 => BitConverter.ToInt16(buffer, sampleOffset) / 32768f,
                    WaveFormatEncoding.Pcm when bytesPerSample == 3 => SignExtend24(buffer, sampleOffset) / 8388608f,
                    WaveFormatEncoding.Pcm when bytesPerSample == 4 => BitConverter.ToInt32(buffer, sampleOffset) / 2147483648f,
                    _ => 0f
                };
            }

            return sum / channels;
        }

        private static int SignExtend24(byte[] buffer, int offset)
        {
            var value = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16);
            return (value << 8) >> 8;
        }
    }
}
