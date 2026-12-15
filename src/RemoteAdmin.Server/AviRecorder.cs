using System.Text;

namespace RemoteAdmin.Server;

/// <summary>
/// Minimal MJPEG AVI writer: records the JPEG frames received from the desktop stream
/// into a file playable by any standard video player.
/// </summary>
public sealed class AviRecorder : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly int _fps;
    private readonly int _width;
    private readonly int _height;
    private readonly List<(int Offset, int Size)> _frames = new();
    private readonly long _moviSizePosition;
    private readonly long _moviStart;
    private readonly long _avihFramesPosition;
    private readonly long _strhLengthPosition;
    private int _frameCount;
    private bool _disposed;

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
        _writer.Write((uint)(1_000_000 / _fps));              // microseconds per frame
        _writer.Write((uint)(_width * _height * 3 * _fps));   // max bytes per second
        _writer.Write(0u);                                   // padding granularity
        _writer.Write(0x10u);                                // AVIF_HASINDEX
        _avihFramesPosition = _stream.Position;
        _writer.Write(0);                                    // total frames, patched
        _writer.Write(0);                                    // initial frames
        _writer.Write(1);                                    // streams
        _writer.Write((uint)(_width * _height * 3));          // suggested buffer size
        _writer.Write((uint)_width);
        _writer.Write((uint)_height);
        for (var i = 0; i < 4; i++)
        {
            _writer.Write(0);
        }

        // LIST strl
        _writer.Write(FourCc("LIST"));
        var strlSizePosition = _stream.Position;
        _writer.Write(0);
        _writer.Write(FourCc("strl"));

        // strh
        _writer.Write(FourCc("strh"));
        _writer.Write(56);
        _writer.Write(FourCc("vids"));
        _writer.Write(FourCc("MJPG"));
        _writer.Write(0);                // flags
        _writer.Write((ushort)0);       // priority
        _writer.Write((ushort)0);       // language
        _writer.Write(0);               // initial frames
        _writer.Write(1);               // scale
        _writer.Write(_fps);            // rate
        _writer.Write(0);               // start
        _strhLengthPosition = _stream.Position;
        _writer.Write(0);               // length, patched
        _writer.Write((uint)(_width * _height * 3));
        _writer.Write(-1);              // quality
        _writer.Write(0);               // sample size
        _writer.Write((short)0);        // left
        _writer.Write((short)0);        // top
        _writer.Write((short)_width);   // right
        _writer.Write((short)_height);  // bottom

        // strf : BITMAPINFOHEADER
        _writer.Write(FourCc("strf"));
        _writer.Write(40);
        _writer.Write(40);              // biSize
        _writer.Write(_width);
        _writer.Write(_height);
        _writer.Write((short)1);        // planes
        _writer.Write((short)24);       // bit count
        _writer.Write(FourCc("MJPG"));
        _writer.Write(_width * _height * 3);
        _writer.Write(0); _writer.Write(0); _writer.Write(0); _writer.Write(0);

        PatchSize(strlSizePosition);
        PatchSize(hdrlSizePosition);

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

        _frames.Add((offset, jpeg.Length));
        _frameCount++;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // movi LIST size must be patched before the index is appended.
        PatchSize(_moviSizePosition);

        _writer.Write(FourCc("idx1"));
        _writer.Write(_frames.Count * 16);
        foreach (var (offset, size) in _frames)
        {
            _writer.Write(FourCc("00dc"));
            _writer.Write(0x10u); // AVIIF_KEYFRAME
            _writer.Write(offset);
            _writer.Write(size);
        }

        PatchSize(4); // RIFF size

        _stream.Position = _avihFramesPosition;
        _writer.Write(_frameCount);
        _stream.Position = _strhLengthPosition;
        _writer.Write(_frameCount);

        _writer.Flush();
        _writer.Dispose();
        _stream.Dispose();
    }

    private void PatchSize(long sizePosition)
    {
        var end = _stream.Position;
        _stream.Position = sizePosition;
        _writer.Write((uint)(end - sizePosition - 4));
        _stream.Position = end;
    }

    private static int FourCc(string value) =>
        value[0] | (value[1] << 8) | (value[2] << 16) | (value[3] << 24);
}
