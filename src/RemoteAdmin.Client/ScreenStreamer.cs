using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using RemoteAdmin.Shared;
using RemoteAdmin.Shared.MediaFoundation;

namespace RemoteAdmin.Client;

/// <summary>
/// Captures one monitor and streams compressed frames to the server. H.264 (Media
/// Foundation) is used when available; JPEG with manual deltas stays as the fallback.
/// Frame header byte: 0 = JPEG full, 1 = JPEG delta, 2 = H.264.
/// </summary>
internal sealed class ScreenStreamer : IDisposable
{
    private static readonly ImageCodecInfo JpegEncoder =
        ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    private readonly ClientConnection _connection;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly Task _cursorLoop;
    private readonly MonitorDto _monitor;
    private readonly int _maxWidth;
    private int _quality;
    private readonly TimeSpan _interval;
    private readonly long _maxBytesPerSecond;
    private Bitmap? _previous;
    private H264Encoder? _encoder;
    private byte[]? _bgrBuffer;
    private long _sendWindowStart = Environment.TickCount64;
    private long _sendTotal;
    private int _sendCount;

    public ScreenStreamer(ClientConnection connection, MonitorDto monitor, int maxWidth, int quality, int fps, int maxKbps = 0, string codec = "auto")
    {
        _connection = connection;
        _monitor = monitor;
        _maxWidth = Math.Clamp(maxWidth <= 0 ? 1600 : maxWidth, 320, 3840);
        _quality = Math.Clamp(quality <= 0 ? 75 : quality, 20, 95);
        _interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(fps <= 0 ? 10 : fps, 1, 60));
        _maxBytesPerSecond = maxKbps <= 0 ? 0 : maxKbps * 1024L;

        if (!string.Equals(codec, "jpeg", StringComparison.OrdinalIgnoreCase))
        {
            TryStartH264(Math.Clamp(fps <= 0 ? 10 : fps, 1, 60), maxKbps);
        }

        Codec = _encoder is null ? "jpeg" : "h264";
        KeyframeIntervalMs = _encoder is null ? 0 : 2000; // GOP is 2 seconds (see H264Encoder)
        _loop = Task.Run(CaptureLoopAsync);
        _cursorLoop = Task.Run(CursorLoopAsync);
    }

    public ScreenInfoDto Info => new(_monitor.Width, _monitor.Height, _monitor.Index, Codec, KeyframeIntervalMs);

    public string Codec { get; }

    public int KeyframeIntervalMs { get; }

    private void TryStartH264(int fps, int maxKbps)
    {
        try
        {
            // H.264 codes whole 16x16 macroblocks: ask for dimensions the MFT will not pad.
            var width = Math.Max(16, Math.Min(_monitor.Width, _maxWidth) / 16 * 16);
            var height = Math.Max(16, (int)Math.Round(width * (double)_monitor.Height / Math.Max(1, _monitor.Width)) / 16 * 16);
            _encoder = new H264Encoder(width, height, fps, ComputeH264Bitrate(width, height, fps, _quality, maxKbps));
        }
        catch
        {
            _encoder = null;
        }
    }

    /// <summary>Bitrate for the encoder: the bandwidth limit when set, otherwise derived from quality.</summary>
    private static int ComputeH264Bitrate(int width, int height, int fps, int quality, int maxKbps)
    {
        if (maxKbps > 0)
        {
            return maxKbps * 1024 * 8;
        }

        var bitsPerPixel = 0.005 + quality / 100.0 * 0.03;
        return Math.Clamp((int)(width * height * fps * bitsPerPixel), 150_000, 30_000_000);
    }

    /// <summary>Asks the encoder for an I-frame (screen.keyframe from the server).</summary>
    public void RequestKeyframe() => _encoder?.ForceKeyframe();

    private async Task CaptureLoopAsync()
    {
        var bounds = new Rectangle(_monitor.X, _monitor.Y, _monitor.Width, _monitor.Height);
        long windowBytes = 0;
        var windowStart = Environment.TickCount64;
        while (true)
        {
            // Fullscreen content (game, video) gets double the frame rate; low battery halves it.
            var interval = _interval;
            if (IsFullscreenForeground())
            {
                interval = TimeSpan.FromMilliseconds(Math.Max(16, interval.TotalMilliseconds / 2));
            }

            if (OnLowBattery())
            {
                interval = TimeSpan.FromMilliseconds(interval.TotalMilliseconds * 2);
            }

            try
            {
                await Task.Delay(interval, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }

                if (_encoder is not null)
                {
                    // The codec does the delta encoding (P-frames): every frame is sent,
                    // and the encoder's own rate control keeps the bandwidth in check.
                    await SendH264Async(bitmap);
                    continue;
                }

                using var frame = bounds.Width > _maxWidth
                    ? new Bitmap(bitmap, _maxWidth, Math.Max(1, (int)(bounds.Height * (_maxWidth / (double)bounds.Width))))
                    : new Bitmap(bitmap);

                byte[] payload;
                Rectangle? sentRegion;
                if (_previous is null || _previous.Width != frame.Width || _previous.Height != frame.Height)
                {
                    payload = BuildFrame(frame, null);
                    sentRegion = null;
                }
                else
                {
                    var changed = GetChangedBounds(_previous, frame);
                    if (changed is null)
                    {
                        continue; // identical frame
                    }

                    var region = Align(changed.Value, frame.Width, frame.Height);
                    if (region.Width * region.Height > frame.Width * frame.Height * 6 / 10)
                    {
                        payload = BuildFrame(frame, null);
                        sentRegion = null;
                    }
                    else
                    {
                        payload = BuildFrame(frame, region);
                        sentRegion = region;
                    }
                }

                if (_maxBytesPerSecond > 0)
                {
                    var now = Environment.TickCount64;
                    if (now - windowStart >= 1000)
                    {
                        windowStart = now;
                        windowBytes = 0;
                    }

                    if (windowBytes + payload.Length > _maxBytesPerSecond)
                    {
                        continue; // Over budget: drop this frame.
                    }

                    windowBytes += payload.Length;
                }

                var sendStart = Environment.TickCount64;
                await _connection.SendScreenFrameAsync(payload, _cts.Token);
                AdaptQuality(Environment.TickCount64 - sendStart);

                // The reference frame only moves once the frame has been sent, otherwise a
                // dropped frame would leave the server's copy out of sync.
                if (sentRegion is null)
                {
                    _previous?.Dispose();
                    _previous = new Bitmap(frame);
                }
                else if (_previous is { } previous)
                {
                    using var graphics = Graphics.FromImage(previous);
                    graphics.DrawImage(frame, sentRegion.Value, sentRegion.Value, GraphicsUnit.Pixel);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Skip a frame that could not be captured or sent.
            }
        }
    }

    private async Task SendH264Async(Bitmap bitmap)
    {
        var encoder = _encoder;
        if (encoder is null)
        {
            return;
        }

        byte[]? h264;
        try
        {
            using var frame = new Bitmap(bitmap, encoder.Width, encoder.Height);
            var data = frame.LockBits(
                new Rectangle(0, 0, frame.Width, frame.Height),
                ImageLockMode.ReadOnly,
                PixelFormat.Format24bppRgb);
            try
            {
                var needed = data.Stride * frame.Height;
                if (_bgrBuffer is null || _bgrBuffer.Length < needed)
                {
                    _bgrBuffer = new byte[needed];
                }

                Marshal.Copy(data.Scan0, _bgrBuffer, 0, needed);
                h264 = encoder.Encode(_bgrBuffer.AsSpan(0, needed), data.Stride);
            }
            finally
            {
                frame.UnlockBits(data);
            }
        }
        catch
        {
            // A broken encoder falls back to JPEG for the rest of the session; the frame
            // header tells the server per frame which codec was used.
            _encoder = null;
            encoder.Dispose();
            return;
        }

        if (h264 is null || h264.Length == 0)
        {
            return;
        }

        var payload = new byte[1 + h264.Length];
        payload[0] = 2;
        h264.CopyTo(payload, 1);
        var started = Environment.TickCount64;
        await _connection.SendScreenFrameAsync(payload, _cts.Token);
        AdaptH264Bitrate(Environment.TickCount64 - started);
    }

    /// <summary>Adaptive bitrate for H.264: lower when sending saturates the frame budget, raise when idle.</summary>
    private void AdaptH264Bitrate(long sendMilliseconds)
    {
        var encoder = _encoder;
        if (encoder is null)
        {
            return;
        }

        _sendTotal += sendMilliseconds;
        _sendCount++;
        var now = Environment.TickCount64;
        if (now - _sendWindowStart < 2000)
        {
            return;
        }

        var average = _sendTotal / (double)Math.Max(1, _sendCount);
        _sendTotal = 0;
        _sendCount = 0;
        _sendWindowStart = now;
        var budget = _interval.TotalMilliseconds;
        if (average > budget * 0.8)
        {
            encoder.SetBitrate((int)(encoder.Bitrate * 0.85));
        }
        else if (average < budget * 0.3)
        {
            encoder.SetBitrate((int)(encoder.Bitrate * 1.05));
        }
    }

    /// <summary>True when the agent runs on battery and it is low: the stream then halves its rate.</summary>
    private static bool OnLowBattery()
    {
        try
        {
            var power = SystemInformation.PowerStatus;
            if (power.PowerLineStatus == PowerLineStatus.Online)
            {
                return false;
            }

            return power.BatteryLifePercent is > 0 and < 0.2f
                   || power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Low)
                   || power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Critical);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when the foreground window covers its whole monitor (game, video, presentation).</summary>
    private static bool IsFullscreenForeground()
    {
        try
        {
            var handle = GetForegroundWindow();
            if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect))
            {
                return false;
            }

            var bounds = Screen.FromHandle(handle).Bounds;
            return rect.Left <= bounds.Left
                   && rect.Top <= bounds.Top
                   && rect.Right >= bounds.Right
                   && rect.Bottom >= bounds.Bottom;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out WindowRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public Point ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    private const int CursorShowing = 1;

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr icon, ref IconInfo info);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    /// <summary>
    /// Streams the cursor position - and its icon when it changes - independently of the
    /// frame rate, so the pointer stays smooth even at 10 fps. Frames no longer contain it:
    /// the dashboard draws it as an overlay (and burns it into recordings).
    /// </summary>
    private async Task CursorLoopAsync()
    {
        var lastPosition = new Point(int.MinValue, int.MinValue);
        var lastHandle = IntPtr.Zero;
        while (true)
        {
            try
            {
                var info = new CursorInfo { cbSize = Marshal.SizeOf<CursorInfo>() };
                if (GetCursorInfo(ref info) && info.flags == CursorShowing && info.hCursor != IntPtr.Zero)
                {
                    var position = info.ptScreenPos;
                    if (position != lastPosition || info.hCursor != lastHandle)
                    {
                        var x = (position.X - _monitor.X) / (double)Math.Max(1, _monitor.Width);
                        var y = (position.Y - _monitor.Y) / (double)Math.Max(1, _monitor.Height);
                        if (x is >= 0 and <= 1 && y is >= 0 and <= 1)
                        {
                            var (hotspotX, hotspotY) = GetHotspot(info.hCursor);
                            string? shape = null;
                            if (info.hCursor != lastHandle)
                            {
                                lastHandle = info.hCursor;
                                shape = EncodeCursorShape(info.hCursor);
                            }

                            await _connection.SendEventAsync(
                                Commands.ScreenCursor,
                                new RemoteCursorDto(x, y, hotspotX, hotspotY, shape));
                            lastPosition = position;
                        }
                    }
                }

                await Task.Delay(33, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // A missed sample is harmless; retry on the next tick.
            }
        }
    }

    private static (int X, int Y) GetHotspot(IntPtr handle)
    {
        var icon = new IconInfo();
        if (!GetIconInfo(handle, ref icon))
        {
            return (0, 0);
        }

        DeleteObject(icon.hbmMask);
        DeleteObject(icon.hbmColor);
        return (icon.xHotspot, icon.yHotspot);
    }

    /// <summary>PNG (base64) of the cursor icon, sent once per shape change.</summary>
    private static string EncodeCursorShape(IntPtr handle)
    {
        try
        {
            using var icon = Icon.FromHandle(handle);
            using var bitmap = icon.ToBitmap();
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return Convert.ToBase64String(stream.ToArray());
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Frame payload: [flags][x,y,w,h as int32 when delta][JPEG].</summary>
    private byte[] BuildFrame(Bitmap frame, Rectangle? region)
    {
        var rect = region ?? new Rectangle(0, 0, frame.Width, frame.Height);
        using var cropped = new Bitmap(rect.Width, rect.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(cropped))
        {
            graphics.DrawImage(frame, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
        }

        var jpeg = EncodeJpeg(cropped);
        var header = region is null ? 1 : 17;
        var payload = new byte[header + jpeg.Length];
        payload[0] = (byte)(region is null ? 0 : 1);
        if (region is not null)
        {
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(1), rect.X);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(5), rect.Y);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(9), rect.Width);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(13), rect.Height);
        }

        jpeg.CopyTo(payload, header);
        return payload;
    }

    /// <summary>Bounding box of the differing pixels between two same-sized 24bpp bitmaps.</summary>
    private static Rectangle? GetChangedBounds(Bitmap previous, Bitmap current)
    {
        var width = current.Width;
        var height = current.Height;
        var rect = new Rectangle(0, 0, width, height);
        var previousData = previous.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var currentData = current.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var rowBytes = width * 3;
            var previousRow = new byte[rowBytes];
            var currentRow = new byte[rowBytes];
            var previousSpan = previousRow.AsSpan();
            var currentSpan = currentRow.AsSpan();

            int minX = width, minY = -1, maxX = -1, maxY = -1;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(previousData.Scan0, y * previousData.Stride), previousRow, 0, rowBytes);
                Marshal.Copy(IntPtr.Add(currentData.Scan0, y * currentData.Stride), currentRow, 0, rowBytes);
                if (previousSpan.SequenceEqual(currentSpan))
                {
                    continue;
                }

                if (minY < 0)
                {
                    minY = y;
                }

                maxY = y;
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 3;
                    if (previousRow[offset] != currentRow[offset]
                        || previousRow[offset + 1] != currentRow[offset + 1]
                        || previousRow[offset + 2] != currentRow[offset + 2])
                    {
                        if (x < minX)
                        {
                            minX = x;
                        }

                        if (x > maxX)
                        {
                            maxX = x;
                        }
                    }
                }
            }

            return maxY < 0 ? null : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }
        finally
        {
            previous.UnlockBits(previousData);
            current.UnlockBits(currentData);
        }
    }

    /// <summary>Grows the changed rectangle to a 16-pixel grid so the deltas stay stable.</summary>
    private static Rectangle Align(Rectangle rect, int width, int height)
    {
        const int step = 16;
        var left = rect.X / step * step;
        var top = rect.Y / step * step;
        var right = Math.Min(width, (rect.Right + step - 1) / step * step);
        var bottom = Math.Min(height, (rect.Bottom + step - 1) / step * step);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    /// <summary>Adaptive bitrate: lowers the JPEG quality when sending takes too long, raises it when there is headroom.</summary>
    private void AdaptQuality(long sendMilliseconds)
    {
        var budget = _interval.TotalMilliseconds;
        if (sendMilliseconds > budget * 0.8 && _quality > 25)
        {
            _quality = Math.Max(25, _quality - 2);
        }
        else if (sendMilliseconds < budget * 0.3 && _quality < 90)
        {
            _quality = Math.Min(90, _quality + 1);
        }
    }

    private byte[] EncodeJpeg(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, _quality);
        bitmap.Save(stream, JpegEncoder, parameters);
        return stream.ToArray();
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
            // Ignore loop failures while shutting down.
        }

        try
        {
            _cursorLoop.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Ignore cursor loop failures while shutting down.
        }

        _cts.Dispose();
        _previous?.Dispose();
        _previous = null;
        _encoder?.Dispose();
        _encoder = null;
    }
}

