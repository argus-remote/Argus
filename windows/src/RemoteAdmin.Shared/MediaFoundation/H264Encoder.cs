using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.MediaFoundation;
using static NAudio.MediaFoundation.MediaFoundationApi;

namespace RemoteAdmin.Shared.MediaFoundation;

/// <summary>
/// H.264 encoder built on the Media Foundation encoder MFT that ships with Windows.
/// Frames are fed as BGR24 and returned as an Annex B elementary stream, ready to be
/// sent as-is; the codec itself does the inter-frame (P-frame) delta encoding.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class H264Encoder : IDisposable
{
    private readonly object _gate = new();
    private readonly IMFTransform _transform;
    private readonly CodecApi _codecApi;
    private readonly MFT_OUTPUT_STREAM_INFO _outputInfo;
    private readonly byte[] _nv12;
    private readonly long _frameDuration;
    private int _bitrate;
    private long _timestamp;
    private bool _disposed;

    public H264Encoder(int width, int height, int fps, int bitrate)
    {
        // NV12 is 4:2:0: odd dimensions cannot be encoded.
        Width = Math.Max(16, width & ~1);
        Height = Math.Max(16, height & ~1);
        Fps = Math.Clamp(fps, 1, 60);
        _bitrate = Math.Clamp(bitrate, 50_000, 100_000_000);
        _frameDuration = 10_000_000L / Fps;
        _nv12 = new byte[Nv12Converter.FrameSize(Width, Height)];

        MfSession.Startup();
        try
        {
            if (!MfSession.TryCreateTransform(MediaFoundationTransformCategories.VideoEncoder, Configure, out var transform))
            {
                throw new NotSupportedException("No H.264 encoder MFT is available.");
            }

            _transform = transform!;
            _codecApi = new CodecApi(_transform);
            ConfigureCodecApi();
            _transform.GetOutputStreamInfo(0, out _outputInfo);
            _transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            _transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
        }
        catch
        {
            MfSession.Shutdown();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    public int Fps { get; }

    public int Bitrate => _bitrate;

    /// <summary>Retunes the running encoder (adaptive bitrate); ignored when the MFT refuses.</summary>
    public void SetBitrate(int bitrate)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            bitrate = Math.Clamp(bitrate, 50_000, 100_000_000);
            if (_codecApi.TrySet(MfGuids.CodecMeanBitRate, (uint)bitrate)
                && _codecApi.TrySet(MfGuids.CodecMaxBitRate, (uint)(bitrate + bitrate / 2)))
            {
                _bitrate = bitrate;
            }
        }
    }

    private bool Configure(IMFTransform transform)
    {
        try
        {
            transform.GetAttributes(out var attributes);
            attributes.SetUINT32(MfGuids.LowLatency, 1);

            // Encoders want their output type first: it decides what input is accepted.
            var output = MfSession.CreateVideoType(MfGuids.VideoFormatH264, Width, Height, Fps);
            output.SetUINT32(MediaFoundationAttributes.MF_MT_AVG_BITRATE, Bitrate);
            output.SetUINT32(MfGuids.MaxKeyframeSpacing, Fps * 2);
            transform.SetOutputType(0, output, 0);
            transform.SetInputType(0, MfSession.CreateVideoType(MfGuids.VideoFormatNv12, Width, Height, Fps), 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ConfigureCodecApi()
    {
        _codecApi.TrySet(MfGuids.CodecLowLatency, true);
        _codecApi.TrySet(MfGuids.CodecRateControlMode, MfGuids.RateControlCbr);
        _codecApi.TrySet(MfGuids.CodecMeanBitRate, (uint)_bitrate);
        _codecApi.TrySet(MfGuids.CodecMaxBitRate, (uint)(_bitrate + _bitrate / 2));
        _codecApi.TrySet(MfGuids.CodecBufferSize, (uint)Math.Max(_bitrate / 2, 64_000));
        _codecApi.TrySet(MfGuids.CodecGopSize, (uint)(Fps * 2));
        _codecApi.TrySet(MfGuids.CodecBPictureCount, 0u);
    }

    /// <summary>Encodes one frame; returns the Annex B bytes produced, or null when the encoder buffered the frame.</summary>
    public byte[]? Encode(ReadOnlySpan<byte> bgr24, int stride)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            Nv12Converter.Bgr24ToNv12(bgr24, stride, Width, Height, _nv12);
            var buffer = CreateMemoryBuffer(_nv12.Length);
            buffer.Lock(out var pointer, out _, out _);
            Marshal.Copy(_nv12, 0, pointer, _nv12.Length);
            buffer.Unlock();
            buffer.SetCurrentLength(_nv12.Length);

            var sample = CreateSample();
            sample.AddBuffer(buffer);
            sample.SetSampleTime(_timestamp);
            sample.SetSampleDuration(_frameDuration);
            _timestamp += _frameDuration;

            try
            {
                _transform.ProcessInput(0, sample, 0);
                return Collect();
            }
            catch (Exception exception) when (exception.HResult == MfGuids.ENotAccepting)
            {
                var pending = Collect();
                _transform.ProcessInput(0, sample, 0);
                return Combine(pending, Collect());
            }
        }
    }

    /// <summary>Asks the encoder for an I-frame (used when the viewer lost decoder state).</summary>
    public void ForceKeyframe()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _codecApi.TrySet(MfGuids.CodecForceKeyFrame, 1u);
            }
        }
    }

    private byte[]? Collect()
    {
        List<byte[]>? chunks = null;
        var buffers = new MFT_OUTPUT_DATA_BUFFER[1];
        while (true)
        {
            IMFSample? sample = null;
            if (!ProvidesSamples)
            {
                sample = CreateSample();
                sample.AddBuffer(CreateMemoryBuffer(Math.Max(_outputInfo.cbSize, 1)));
            }

            buffers[0].pSample = sample!;
            buffers[0].dwStatus = 0;
            buffers[0].pEvents = null!;
            var hr = _transform.ProcessOutput(0, 1, buffers, out _);
            if (hr == MfGuids.ETransformNeedMoreInput)
            {
                break;
            }

            if (hr == MfGuids.ETransformStreamChange)
            {
                continue;
            }

            if (hr != 0)
            {
                break;
            }

            var produced = buffers[0].pSample ?? sample;
            if (produced is null)
            {
                break;
            }

            produced.ConvertToContiguousBuffer(out var contiguous);
            contiguous.Lock(out var pointer, out _, out var length);
            if (length > 0)
            {
                var data = new byte[length];
                Marshal.Copy(pointer, data, 0, length);
                (chunks ??= new List<byte[]>()).Add(data);
            }

            contiguous.Unlock();
        }

        if (chunks is null)
        {
            return null;
        }

        if (chunks.Count == 1)
        {
            return chunks[0];
        }

        var result = new byte[chunks.Sum(chunk => chunk.Length)];
        var offset = 0;
        foreach (var chunk in chunks)
        {
            chunk.CopyTo(result, offset);
            offset += chunk.Length;
        }

        return result;
    }

    private bool ProvidesSamples =>
        (_outputInfo.dwFlags & _MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0;

    private static byte[]? Combine(byte[]? first, byte[]? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        var result = new byte[first.Length + second.Length];
        first.CopyTo(result, 0);
        second.CopyTo(result, first.Length);
        return result;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_OF_STREAM, IntPtr.Zero);
                _transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_STREAMING, IntPtr.Zero);
                Marshal.ReleaseComObject(_transform);
            }
            catch
            {
                // Already gone.
            }

            MfSession.Shutdown();
        }
    }
}
