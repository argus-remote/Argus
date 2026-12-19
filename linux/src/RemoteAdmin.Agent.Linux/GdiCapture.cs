using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RemoteAdmin.Client;

/// <summary>
/// In-process screen capture for Windows dev builds (the production target is Linux,
/// where ImageMagick/grim/ffmpeg are used). Uses GDI BitBlt and encodes PNG with the
/// BCL zlib stream, so it needs no package and cannot be blocked by an antivirus.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class GdiCapture
{
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint SrCopy = 0x00CC0020;
    private const uint DibRgbColors = 0;

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    /// <summary>Captures the primary screen (or a region of it) as a PNG, scaled to maxWidth.</summary>
    public static byte[] CapturePng(int maxWidth, int regionX = 0, int regionY = 0, int regionWidth = 0, int regionHeight = 0)
    {
        var screenWidth = GetSystemMetrics(SmCxScreen);
        var screenHeight = GetSystemMetrics(SmCyScreen);
        if (screenWidth <= 0 || screenHeight <= 0)
        {
            throw new InvalidOperationException("No interactive desktop available.");
        }

        var x = regionWidth > 0 ? Math.Clamp(regionX, 0, screenWidth - 1) : 0;
        var y = regionHeight > 0 ? Math.Clamp(regionY, 0, screenHeight - 1) : 0;
        var width = regionWidth > 0 ? Math.Min(regionWidth, screenWidth - x) : screenWidth;
        var height = regionHeight > 0 ? Math.Min(regionHeight, screenHeight - y) : screenHeight;

        var screenDc = GetDC(IntPtr.Zero);
        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var previous = SelectObject(memoryDc, bitmap);
        try
        {
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SrCopy))
            {
                throw new InvalidOperationException("BitBlt failed.");
            }

            // Negative height: top-down rows, 32 bpp BGRA.
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0
                }
            };
            var pixels = new byte[width * height * 4];
            if (GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref info, DibRgbColors) == 0)
            {
                throw new InvalidOperationException("GetDIBits failed.");
            }

            var scale = width > maxWidth && maxWidth > 0 ? (int)Math.Ceiling(width / (double)maxWidth) : 1;
            var outWidth = width / scale;
            var outHeight = height / scale;
            var rgb = new byte[outWidth * outHeight * 3];
            for (var row = 0; row < outHeight; row++)
            {
                var sourceRow = row * scale;
                for (var column = 0; column < outWidth; column++)
                {
                    var source = (sourceRow * width + column * scale) * 4;
                    var target = (row * outWidth + column) * 3;
                    rgb[target] = pixels[source + 2];     // R
                    rgb[target + 1] = pixels[source + 1]; // G
                    rgb[target + 2] = pixels[source];     // B
                }
            }

            return Png.Encode(rgb, outWidth, outHeight);
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

/// <summary>Minimal PNG encoder (8-bit RGB, filter 0) using the built-in zlib stream.</summary>
internal static class Png
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var value = n;
            for (var k = 0; k < 8; k++)
            {
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            }

            table[n] = value;
        }

        return table;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFF;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFF;
    }

    public static byte[] Encode(byte[] rgb, int width, int height)
    {
        using var output = new MemoryStream();

        // Signature.
        output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        // IHDR: width, height, bit depth 8, color type 2 (RGB), no compression/filter/interlace.
        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, (uint)width);
        WriteBigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        WriteChunk(output, "IHDR", ihdr);

        // IDAT: one filter byte (0) per scanline, zlib-compressed.
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var stride = width * 3;
            for (var row = 0; row < height; row++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgb, row * stride, stride);
            }
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var header = new byte[4];
        WriteBigEndian(header, 0, (uint)data.Length);
        stream.Write(header);

        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        var crcInput = new byte[4 + data.Length];
        typeBytes.CopyTo(crcInput, 0);
        data.CopyTo(crcInput, 4);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc32(crcInput));
        stream.Write(crc);
    }

    private static void WriteBigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }
}
