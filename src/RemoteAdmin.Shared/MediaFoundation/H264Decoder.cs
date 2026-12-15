using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.MediaFoundation;
using static NAudio.MediaFoundation.MediaFoundationApi;

namespace RemoteAdmin.Shared.MediaFoundation;

public enum DecodeResult
{
    /// <summary>A frame was decoded.</summary>
    Frame,

    /// <summary>The decoder buffered the data and has nothing to show yet.</summary>
    NeedMoreInput,

    /// <summary>The decoder lost its state (corrupt stream, missing reference frame). Ask for a keyframe.</summary>
    Failed
}

/// <summary>
/// H.264 decoder built on the Media Foundation decoder MFT that ships with Windows.
/// Takes the Annex B stream produced by <see cref="H264Encoder"/> and returns NV12
/// frames converted to BGRA32, ready to be blitted into a Bitmap.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class H264Decoder : IDisposable
{
    private static int _availability; // 0 = unknown, 1 = available, 2 = not available
    private readonly object _gate = new();
    private readonly long _frameDuration = 333_333;
    private IMFTransform? _transform;
    private MFT_OUTPUT_STREAM_INFO _outputInfo;
    private int _width;
    private int _height;
    private byte[] _nv12 = Array.Empty<byte>();
    private byte[] _bgra = Array.Empty<byte>();
    private long _timestamp;
    private bool _mfStarted;
    private bool _disposed;

    /// <summary>True when this machine has a usable H.264 decoder MFT (probed once).</summary>
    public static bool IsAvailable
    {
        get
        {
            var state = Volatile.Read(ref _availability);
            if (state != 0)
            {
                return state == 1;
            }

            try
            {
                using var decoder = new H264Decoder();
                state = decoder.CreateTransform() ? 1 : 2;
            }
            catch
            {
                state = 2;
            }

            Volatile.Write(ref _availability, state);
            return state == 1;
        }
    }

    /// <summary>
    /// Decodes the given Annex B payload (which may contain several NAL units and even
    /// several frames). On <see cref="DecodeResult.Frame"/> the BGRA32 pixels are exposed
    /// through <paramref name="bgra"/> and stay valid until the next call.
    /// </summary>
    public DecodeResult Decode(byte[] annexB, int offset, out int width, out int height, out ReadOnlySpan<byte> bgra)
    {
        width = 0;
        height = 0;
        bgra = default;
        lock (_gate)
        {
            if (_disposed)
            {
                return DecodeResult.Failed;
            }

            try
            {
                if (_transform is null && !CreateTransform())
                {
                    return DecodeResult.Failed;
                }

                var sample = CreateInputSample(annexB, offset);
                try
                {
                    _transform!.ProcessInput(0, sample, 0);
                }
                catch (Exception exception) when (exception.HResult == MfGuids.ENotAccepting)
                {
                    if (Collect(out _, out _, out _) == DecodeResult.Failed)
                    {
                        Reset();
                        return DecodeResult.Failed;
                    }

                    _transform!.ProcessInput(0, sample, 0);
                }

                return Collect(out width, out height, out bgra);
            }
            catch
            {
                Reset();
                return DecodeResult.Failed;
            }
        }
    }

    private bool CreateTransform()
    {
        if (!_mfStarted)
        {
            MfSession.Startup();
            _mfStarted = true;
        }

        if (!MfSession.TryCreateTransform(MediaFoundationTransformCategories.VideoDecoder, Configure, out var transform))
        {
            MfSession.Shutdown();
            _mfStarted = false;
            return false;
        }

        if (transform is null)
        {
            return false;
        }

        _transform = transform;
        transform.GetOutputStreamInfo(0, out _outputInfo);
        transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
        transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
        return true;
    }

    private bool Configure(IMFTransform transform)
    {
        try
        {
            transform.GetAttributes(out var attributes);
            attributes.SetUINT32(MfGuids.LowLatency, 1);
            var input = CreateMediaType();
            input.SetGUID(MediaFoundationAttributes.MF_MT_MAJOR_TYPE, MediaTypes.MFMediaType_Video);
            input.SetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, MfGuids.VideoFormatH264);
            transform.SetInputType(0, input, 0);

            // The decoder refuses to produce anything (even MF_E_TRANSFORM_STREAM_CHANGE)
            // until an output type is set; any NV12 type works and the real frame size is
            // renegotiated from the SPS on the first decoded sample.
            SetOutputType(transform);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Picks the first NV12 output type and sets it. The frame size may still be unknown.</summary>
    private static bool SetOutputType(IMFTransform transform)
    {
        for (var index = 0; ; index++)
        {
            IMFMediaType? type;
            try
            {
                transform.GetOutputAvailableType(0, index, out type);
            }
            catch
            {
                return false;
            }

            type.GetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, out var subtype);
            if (subtype != MfGuids.VideoFormatNv12)
            {
                continue;
            }

            try
            {
                transform.SetOutputType(0, type, 0);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private IMFSample CreateInputSample(byte[] annexB, int offset)
    {
        var length = annexB.Length - offset;
        var buffer = CreateMemoryBuffer(length);
        buffer.Lock(out var pointer, out _, out _);
        Marshal.Copy(annexB, offset, pointer, length);
        buffer.Unlock();
        buffer.SetCurrentLength(length);

        var sample = CreateSample();
        sample.AddBuffer(buffer);
        sample.SetSampleTime(_timestamp);
        sample.SetSampleDuration(_frameDuration);
        _timestamp += _frameDuration;
        return sample;
    }

    private DecodeResult Collect(out int width, out int height, out ReadOnlySpan<byte> bgra)
    {
        width = 0;
        height = 0;
        bgra = default;
        var produced = false;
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
            var hr = _transform!.ProcessOutput(0, 1, buffers, out _);
            if (hr == MfGuids.ETransformNeedMoreInput)
            {
                break;
            }

            if (hr is MfGuids.ETransformStreamChange or MfGuids.ETransformTypeNotSet)
            {
                if (!RenegotiateOutput())
                {
                    return DecodeResult.Failed;
                }

                continue;
            }

            if (hr != 0)
            {
                return DecodeResult.Failed;
            }

            var output = buffers[0].pSample ?? sample;
            if (output is null)
            {
                break;
            }

            output.ConvertToContiguousBuffer(out var contiguous);
            contiguous.Lock(out var pointer, out _, out var length);
            try
            {
                var frameSize = Nv12Converter.FrameSize(_width, _height);
                if (_width <= 0 || _height <= 0 || length < frameSize)
                {
                    continue;
                }

                Marshal.Copy(pointer, _nv12, 0, frameSize);
                Nv12Converter.Nv12ToBgra32(_nv12, _width, _height, _bgra, _width * 4);
                produced = true;
                width = _width;
                height = _height;
                bgra = _bgra;
            }
            finally
            {
                contiguous.Unlock();
            }
        }

        return produced ? DecodeResult.Frame : DecodeResult.NeedMoreInput;
    }

    /// <summary>Picks NV12 from the decoder's output types after a stream change and resizes the buffers.</summary>
    private bool RenegotiateOutput()
    {
        for (var index = 0; ; index++)
        {
            IMFMediaType? type;
            try
            {
                _transform!.GetOutputAvailableType(0, index, out type);
            }
            catch
            {
                return false;
            }

            type.GetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, out var subtype);
            if (subtype != MfGuids.VideoFormatNv12)
            {
                continue;
            }

            long size = 0;
            try
            {
                type.GetUINT64(MfGuids.FrameSize, out size);
            }
            catch
            {
                // Frame size stays unknown: the decoder will report it on the next sample.
            }

            try
            {
                _transform!.SetOutputType(0, type, 0);
            }
            catch
            {
                continue;
            }

            if (size > 0)
            {
                SetFrameSize((int)(size >> 32), (int)(size & 0xFFFFFFFF));
            }

            _transform!.GetOutputStreamInfo(0, out _outputInfo);
            return true;
        }
    }

    private void SetFrameSize(int width, int height)
    {
        if (width <= 0 || height <= 0 || (width == _width && height == _height))
        {
            return;
        }

        _width = width;
        _height = height;
        _nv12 = new byte[Nv12Converter.FrameSize(width, height)];
        _bgra = new byte[width * height * 4];
    }

    private bool ProvidesSamples =>
        (_outputInfo.dwFlags & _MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0;

    private void Reset()
    {
        if (_transform is not null)
        {
            try
            {
                Marshal.ReleaseComObject(_transform);
            }
            catch
            {
                // Already gone.
            }

            _transform = null;
        }
        _width = 0;
        _height = 0;
        _nv12 = Array.Empty<byte>();
        _bgra = Array.Empty<byte>();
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
            Reset();
            if (_mfStarted)
            {
                MfSession.Shutdown();
                _mfStarted = false;
            }
        }
    }
}


