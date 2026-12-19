namespace RemoteAdmin.Shared.MediaFoundation;

/// <summary>
/// Converts between the BGR24 layout of GDI+ bitmaps and the NV12 frames the
/// H.264 MFTs consume. Uses the BT.709 matrix with studio (limited) range,
/// which is what the decoder expects from a 720p+ H.264 stream.
/// </summary>
public static class Nv12Converter
{
    /// <summary>Bytes of an NV12 frame with the given dimensions.</summary>
    public static int FrameSize(int width, int height) => width * height * 3 / 2;

    /// <summary>BGR24 (Format24bppRgb memory layout) to NV12, BT.709 limited range.</summary>
    public static void Bgr24ToNv12(ReadOnlySpan<byte> source, int stride, int width, int height, Span<byte> destination)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentException("NV12 requires positive even dimensions.");
        }

        if (stride < width * 3 || source.Length < stride * height)
        {
            throw new ArgumentException("The BGR24 source is smaller than the frame.", nameof(source));
        }

        var lumaSize = width * height;
        if (destination.Length < lumaSize + lumaSize / 2)
        {
            throw new ArgumentException("The NV12 destination is too small.", nameof(destination));
        }

        var luma = destination[..lumaSize];
        var chroma = destination.Slice(lumaSize, lumaSize / 2);
        for (var row = 0; row < height; row += 2)
        {
            var row0 = source.Slice(row * stride, stride);
            var row1 = source.Slice((row + 1) * stride, stride);
            var luma0 = luma.Slice(row * width, width);
            var luma1 = luma.Slice((row + 1) * width, width);
            var chromaRow = chroma.Slice(row / 2 * width, width);
            for (var column = 0; column < width; column += 2)
            {
                var offset = column * 3;
                var b0 = row0[offset];
                var g0 = row0[offset + 1];
                var r0 = row0[offset + 2];
                var b1 = row0[offset + 3];
                var g1 = row0[offset + 4];
                var r1 = row0[offset + 5];
                var b2 = row1[offset];
                var g2 = row1[offset + 1];
                var r2 = row1[offset + 2];
                var b3 = row1[offset + 3];
                var g3 = row1[offset + 4];
                var r3 = row1[offset + 5];

                luma0[column] = Clamp(Luma(r0, g0, b0));
                luma0[column + 1] = Clamp(Luma(r1, g1, b1));
                luma1[column] = Clamp(Luma(r2, g2, b2));
                luma1[column + 1] = Clamp(Luma(r3, g3, b3));

                var u = ChromaU(r0, g0, b0) + ChromaU(r1, g1, b1) + ChromaU(r2, g2, b2) + ChromaU(r3, g3, b3);
                var v = ChromaV(r0, g0, b0) + ChromaV(r1, g1, b1) + ChromaV(r2, g2, b2) + ChromaV(r3, g3, b3);
                chromaRow[column] = (byte)((u + 2) >> 2);
                chromaRow[column + 1] = (byte)((v + 2) >> 2);
            }
        }
    }

    /// <summary>NV12 to BGRA32 (Format32bppRgb memory layout, alpha set to 255).</summary>
    public static void Nv12ToBgra32(ReadOnlySpan<byte> source, int width, int height, Span<byte> destination, int stride)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentException("NV12 requires positive even dimensions.");
        }

        var lumaSize = width * height;
        if (source.Length < lumaSize + lumaSize / 2)
        {
            throw new ArgumentException("The NV12 source is smaller than the frame.", nameof(source));
        }

        if (stride < width * 4 || destination.Length < stride * height)
        {
            throw new ArgumentException("The BGRA destination is too small.", nameof(destination));
        }

        var luma = source[..lumaSize];
        var chroma = source.Slice(lumaSize);
        for (var row = 0; row < height; row++)
        {
            var lumaRow = luma.Slice(row * width, width);
            var chromaRow = chroma.Slice(row / 2 * width, width);
            var output = destination.Slice(row * stride, stride);
            for (var column = 0; column < width; column += 2)
            {
                var u = chromaRow[column] - 128;
                var v = chromaRow[column + 1] - 128;
                WritePixel(output, column * 4, lumaRow[column], u, v);
                WritePixel(output, (column + 1) * 4, lumaRow[column + 1], u, v);
            }
        }
    }

    private static int Luma(int r, int g, int b) => ((47 * r + 157 * g + 16 * b + 128) >> 8) + 16;

    private static int ChromaU(int r, int g, int b) => ((-26 * r - 87 * g + 112 * b + 128) >> 8) + 128;

    private static int ChromaV(int r, int g, int b) => ((112 * r - 102 * g - 10 * b + 128) >> 8) + 128;

    private static void WritePixel(Span<byte> destination, int offset, int y, int u, int v)
    {
        var normalized = (y - 16) * 298 >> 8;
        var r = normalized + (459 * v >> 8);
        var g = normalized - ((55 * u + 136 * v) >> 8);
        var b = normalized + (541 * u >> 8);
        destination[offset] = Clamp(b);
        destination[offset + 1] = Clamp(g);
        destination[offset + 2] = Clamp(r);
        destination[offset + 3] = 255;
    }

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
}
