using System.Text;

namespace RemoteAdmin.Server;

/// <summary>
/// Minimal AVI writer with an MJPEG video stream and one PCM audio stream,
/// used to record remote desktop sessions (audio is downmixed to 16 kHz mono).
/// </summary>
public sealed class AviRecorder : IDisposable
{
    private const int AudioSampleRate = 16000;
    private const int AudioChannels = 1;
    private const int AudioBitsPerSample = 16;
    private const int AudioBlockAlign = AudioChannels * AudioBitsPerSample / 8;

    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly int _fps;
    private readonly int _width;
    private readonly int _height;
    private readonly List<(int Offset, int Size)> _videoIndex = new();
    private readonly List<(int Offset, int Size)> _audioIndex = new();
    private readonly long _moviSizePosition;
    private readonly long _moviStart;
    private readonly long _avihFramesPosition;
    private readonly long _videoLengthPosition;
    private readonly long _audioLengthPosition;
    private int _frameCount;
    private long _audioBytes;
    private bool _disposed;
    private readonly object _sync = new();

    public AviRecorder(string path, int fps, int width, int height)
    {
        _fps = Math.Clamp(fps, 1, 30);
        _width = Math.Max(2, width);
        _height = Math.Max(2, height);
        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        _writer = new BinaryWriter(_stream, Encoding.ASCII, leaveOpen: true);

        _writer.Write(FourCc("RIFF"));
        _writer.Write(0); // RIFF size, patched at the end
        _writer.Write(FourCc("AVI "));

        // LIST hdrl
        _writer.Write(FourCc("LIST"));
        var hdrlSizePosition = _stream.Position;
        _writer.Write(0);
        _writer.Write(FourCc("hdrl"));

        // avih
        _writer.Write(FourCc("avih"));
        _writer.Write(56);
        _writer.Write((uint)(1_000_000 / _fps));
        _writer.Write((uint)(_width * _height * 3 * _fps));
        _writer.Write(0u);
        _writer.Write(0x10u); // AVIF_HASINDEX
        _avihFramesPosition = _stream.Position;
        _writer.Write(0); // total frames, patched
        _writer.Write(0);
        _writer.Write(2); // streams: video + audio
        _writer.Write((uint)(_width * _height * 3));
        _writer.Write((uint)_width);
        _writer.Write((uint)_height);
        for (var i = 0; i < 4; i++)
        {
            _writer.Write(0);
        }

        // Video stream
        _writer.Write(FourCc("LIST"));
        var videoListSize = _stream.Position;
        _writer.Write(0);
        _writer.Write(FourCc("strl"));
        _writer.Write(FourCc("strh"));
        _writer.Write(56);
        _writer.Write(FourCc("vids"));
        _writer.Write(FourCc("MJPG"));
        _writer.Write(0);
        _writer.Write((ushort)0);
        _writer.Write((ushort)0);
        _writer.Write(0);
        _writer.Write(1);
        _writer.Write(_fps);
        _writer.Write(0);
        _videoLengthPosition = _stream.Position;
        _writer.Write(0);
        _writer.Write((uint)(_width * _height * 3));
        _writer.Write(-1);
        _writer.Write(0);
        _writer.Write((short)0);
        _writer.Write((short)0);
        _writer.Write((short)_width);
        _writer.Write((short)_height);

        _writer.Write(FourCc("strf"));
        _writer.Write(40);
        _writer.Write(40);
        _writer.Write(_width);
        _writer.Write(_height);
        _writer.Write((short)1);
        _writer.Write((short)24);
        _writer.Write(FourCc("MJPG"));
        _writer.Write(_width * _height * 3);
        _writer.Write(0);
        _writer.Write(0);
        _writer.Write(0);
        _writer.Write(0);
        PatchSize(videoListSize, -1);

        // Audio stream (PCM 16 kHz mono 16-bit)
        _writer.Write(FourCc("LIST"));
        var audioListSize = _stream.Position;
        _writer.Write(0);
        _writer.Write(FourCc("strl"));
        _writer.Write(FourCc("strh"));
        _writer.Write(56);
        _writer.Write(FourCc("auds"));
        _writer.Write(0); // no handler for PCM
        _writer.Write(0);
        _writer.Write((ushort)0);
        _writer.Write((ushort)0);
        _writer.Write(0);
        _writer.Write(AudioBlockAlign);
        _writer.Write(AudioSampleRate * AudioBlockAlign);
        _writer.Write(0);
        _audioLengthPosition = _stream.Position;
        _writer.Write(0);
        _writer.Write((uint)(AudioSampleRate * AudioBlockAlign));
        _writer.Write(-1);
        _writer.Write((uint)AudioBlockAlign);
        _writer.Write((short)0);
        _writer.Write((short)0);
        _writer.Write((short)0);
        _writer.Write((short)0);

        _writer.Write(FourCc("strf"));
        _writer.Write(18); // WAVEFORMATEX
        _writer.Write((ushort)1); // PCM
        _writer.Write((ushort)AudioChannels);
        _writer.Write(AudioSampleRate);
        _writer.Write(AudioSampleRate * AudioBlockAlign);
        _writer.Write((ushort)AudioBlockAlign);
        _writer.Write((ushort)AudioBitsPerSample);
        _writer.Write((ushort)0); // cbSize
        PatchSize(audioListSize, -1);
        PatchSize(hdrlSizePosition, -1);

        // LIST movi
        _writer.Write(FourCc("LIST"));
        _moviSizePosition = _stream.Position;
        _writer.Write(0);
        _moviStart = _stream.Position;
        _writer.Write(FourCc("movi"));
    }

    public int FrameCount => _frameCount;

    /// <summary>Appends one JPEG frame to the video stream.</summary>
    public void WriteFrame(byte[] jpeg)
    {
        lock (_sync)
        {
            WriteFrameCore(jpeg);
        }
    }

    public void WriteAudio(byte[] pcm, int channels)
    {
        lock (_sync)
        {
            WriteAudioCore(pcm, channels);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            DisposeCore();
        }
    }

    private void WriteFrameCore(byte[] jpeg)
    {
        if (_disposed || jpeg.Length == 0)
        {
            return;
        }

        var offset = (int)(_stream.Position - _moviStart);
        _writer.Write(FourCc("00dc"));
        _writer.Write(jpeg.Length);
        _writer.Write(jpeg);
        if ((jpeg.Length & 1) == 1)
        {
            _writer.Write((byte)0);
        }

        _videoIndex.Add((offset, jpeg.Length));
        _frameCount++;
    }

    /// <summary>Appends PCM audio (downmixed to mono when the source is stereo).</summary>
    private void WriteAudioCore(byte[] pcm, int channels)
    {
        if (_disposed || pcm.Length < 2)
        {
            return;
        }

        byte[] mono;
        if (channels <= 1)
        {
            mono = pcm;
        }
        else
        {
            var frames = pcm.Length / (channels * 2);
            mono = new byte[frames * 2];
            for (var i = 0; i < frames; i++)
            {
                var sum = 0;
                for (var channel = 0; channel < channels; channel++)
                {
                    sum += BitConverter.ToInt16(pcm, (i * channels + channel) * 2);
                }

                var value = (short)(sum / channels);
                mono[i * 2] = (byte)(value & 0xFF);
                mono[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
            }
        }

        var offset = (int)(_stream.Position - _moviStart);
        _writer.Write(FourCc("01wb"));
        _writer.Write(mono.Length);
        _writer.Write(mono);
        if ((mono.Length & 1) == 1)
        {
            _writer.Write((byte)0);
        }

        _audioIndex.Add((offset, mono.Length));
        _audioBytes += mono.Length;
    }

    private void DisposeCore()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // movi LIST size must be patched before the index is appended.
        PatchSize(_moviSizePosition, -1);

        _writer.Write(FourCc("idx1"));
        _writer.Write((_videoIndex.Count + _audioIndex.Count) * 16);
        foreach (var (offset, size) in _videoIndex)
        {
            _writer.Write(FourCc("00dc"));
            _writer.Write(0x10u); // AVIIF_KEYFRAME
            _writer.Write(offset);
            _writer.Write(size);
        }

        foreach (var (offset, size) in _audioIndex)
        {
            _writer.Write(FourCc("01wb"));
            _writer.Write(0u);
            _writer.Write(offset);
            _writer.Write(size);
        }

        PatchSize(4, -1); // RIFF size
        _stream.Position = _avihFramesPosition;
        _writer.Write(_frameCount);
        _stream.Position = _videoLengthPosition;
        _writer.Write(_frameCount);
        _stream.Position = _audioLengthPosition;
        _writer.Write((int)(_audioBytes / AudioBlockAlign));

        _writer.Flush();
        _writer.Dispose();
        _stream.Dispose();
    }

    private void PatchSize(long sizePosition, long endOverride)
    {
        var end = endOverride >= 0 ? endOverride : _stream.Position;
        _stream.Position = sizePosition;
        _writer.Write((uint)(end - sizePosition - 4));
        if (endOverride < 0)
        {
            _stream.Position = end;
        }
    }

    private static int FourCc(string value) =>
        value[0] | (value[1] << 8) | (value[2] << 16) | (value[3] << 24);
}
