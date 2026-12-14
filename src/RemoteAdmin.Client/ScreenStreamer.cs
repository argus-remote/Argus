using System.Drawing;
using System.Drawing.Imaging;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Captures one monitor and streams compressed frames to the server.</summary>
internal sealed class ScreenStreamer : IDisposable
{
    private static readonly ImageCodecInfo JpegEncoder =
        ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    private readonly ClientConnection _connection;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly MonitorDto _monitor;
    private readonly int _maxWidth;
    private readonly long _quality;
    private readonly TimeSpan _interval;

    public ScreenStreamer(ClientConnection connection, MonitorDto monitor, int maxWidth, int quality, int fps)
    {
        _connection = connection;
        _monitor = monitor;
        _maxWidth = Math.Clamp(maxWidth <= 0 ? 1600 : maxWidth, 320, 3840);
        _quality = Math.Clamp(quality <= 0 ? 55 : quality, 20, 90);
        _interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(fps <= 0 ? 10 : fps, 1, 30));
        _loop = Task.Run(CaptureLoopAsync);
    }

    public ScreenInfoDto Info => new(_monitor.Width, _monitor.Height, _monitor.Index);

    private async Task CaptureLoopAsync()
    {
        using var timer = new PeriodicTimer(_interval);
        var bounds = new Rectangle(_monitor.X, _monitor.Y, _monitor.Width, _monitor.Height);
        while (true)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(_cts.Token))
                {
                    break;
                }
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

                byte[] jpeg;
                if (bounds.Width > _maxWidth)
                {
                    var height = Math.Max(1, (int)(bounds.Height * (_maxWidth / (double)bounds.Width)));
                    using var scaled = new Bitmap(bitmap, _maxWidth, height);
                    jpeg = EncodeJpeg(scaled);
                }
                else
                {
                    jpeg = EncodeJpeg(bitmap);
                }

                await _connection.SendScreenFrameAsync(jpeg, _cts.Token);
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

        _cts.Dispose();
    }
}
