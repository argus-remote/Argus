using System.Globalization;
using System.Text;

namespace RemoteAdmin.Server;

// Minimal dependency-free PDF 1.4 writer: A4 pages, Helvetica text, headings,
// key/value rows and simple tables. Everything is emitted as ASCII (WinAnsi
// text is escaped to octal), so no font or compression library is needed.
public sealed class PdfReport
{
    private const float PageWidth = 595;
    private const float PageHeight = 842;
    private const float Margin = 48;
    private const float LineHeight = 14;

    private readonly List<StringBuilder> _pages = new();
    private StringBuilder _current;
    private float _y;

    public PdfReport(string title, string subtitle = "")
    {
        _current = new StringBuilder();
        _pages.Add(_current);
        _y = PageHeight - Margin;

        WriteText(Margin, _y, 18, bold: true, title);
        _y -= 22;
        if (subtitle.Length > 0)
        {
            WriteText(Margin, _y, 10, bold: false, subtitle);
            _y -= LineHeight;
        }

        Line();
    }

    private void WriteText(float x, float y, float size, bool bold, string text) =>
        _current.Append(CultureInfo.InvariantCulture,
            $"BT /{(bold ? "F2" : "F1")} {size} Tf 1 0 0 1 {x} {y} Tm ({Escape(text)}) Tj ET\n");

    private void Line()
    {
        _current.Append(CultureInfo.InvariantCulture, $"0.7 w 0.75 0.75 0.75 RG {Margin} {_y} m {PageWidth - Margin} {_y} l S\n");
        _y -= 10;
    }

    private void NewPageIfNeeded(float needed)
    {
        if (_y - needed >= Margin)
        {
            return;
        }

        _current = new StringBuilder();
        _pages.Add(_current);
        _y = PageHeight - Margin;
    }

    public void Spacer(float height = 10) => _y -= height;

    public void Heading(string text)
    {
        NewPageIfNeeded(LineHeight * 3);
        _y -= 6;
        WriteText(Margin, _y, 13, bold: true, text);
        _y -= 8;
        _current.Append(CultureInfo.InvariantCulture, $"0.9 0.9 0.9 RG 0.7 w {Margin} {_y} m {Margin + 180} {_y} l S\n");
        _y -= LineHeight;
    }

    public void Text(string text)
    {
        foreach (var line in Wrap(text ?? "", 10, PageWidth - 2 * Margin))
        {
            NewPageIfNeeded(LineHeight);
            WriteText(Margin, _y, 10, bold: false, line);
            _y -= LineHeight;
        }
    }

    public void KeyValue(string key, string value)
    {
        var lines = Wrap(value ?? "", 10, PageWidth - 2 * Margin - 150);
        var first = true;
        foreach (var line in lines)
        {
            NewPageIfNeeded(LineHeight);
            if (first)
            {
                WriteText(Margin, _y, 10, bold: true, key);
                first = false;
            }

            WriteText(Margin + 150, _y, 10, bold: false, line);
            _y -= LineHeight;
        }
    }

    public void Table(string[] headers, IEnumerable<string[]> rows, float[] widths)
    {
        var cells = new List<string[]>();
        foreach (var row in rows)
        {
            cells.Add(row);
        }

        NewPageIfNeeded(LineHeight * 2 + (cells.Count > 0 ? LineHeight : 0));
        var x = Margin;
        for (var column = 0; column < headers.Length; column++)
        {
            WriteText(x, _y, 9, bold: true, Clip(headers[column], widths[column], 9));
            x += widths[column];
        }

        _y -= 4;
        _current.Append(CultureInfo.InvariantCulture,
            $"0.6 w 0.8 0.8 0.8 RG {Margin} {_y} m {Margin + widths.Sum()} {_y} l S\n");
        _y -= LineHeight - 2;

        foreach (var row in cells)
        {
            NewPageIfNeeded(LineHeight);
            x = Margin;
            for (var column = 0; column < row.Length && column < widths.Length; column++)
            {
                WriteText(x, _y, 9, bold: false, Clip(row[column], widths[column], 9));
                x += widths[column];
            }

            _y -= LineHeight;
        }
    }

    // Rough Helvetica width table would be overkill; average glyphs are ~0.5 em.
    private static string Clip(string text, float width, float size)
    {
        var max = Math.Max(4, (int)(width / (size * 0.5)));
        text ??= "";
        return text.Length <= max ? text : text[..Math.Max(1, max - 1)] + "...";
    }

    private static IEnumerable<string> Wrap(string text, float size, float width)
    {
        var max = Math.Max(10, (int)(width / (size * 0.5)));
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            if (paragraph.Length == 0)
            {
                yield return "";
                continue;
            }

            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (current.Length > 0 && current.Length + 1 + word.Length > max)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                if (current.Length > 0)
                {
                    current.Append(' ');
                }

                current.Append(word);
            }

            yield return current.ToString();
        }
    }

    private static string Escape(string? text)
    {
        var builder = new StringBuilder();
        foreach (var value in Encoding.Latin1.GetBytes(text ?? ""))
        {
            switch (value)
            {
                case (byte)'(' or (byte)')' or (byte)'\\':
                    builder.Append('\\').Append((char)value);
                    break;
                case >= 32 and < 127:
                    builder.Append((char)value);
                    break;
                default:
                    builder.Append('\\').Append(Convert.ToString(value, 8).PadLeft(3, '0'));
                    break;
            }
        }

        return builder.ToString();
    }

    public byte[] ToArray()
    {
        using var stream = new MemoryStream();
        WriteTo(stream);
        return stream.ToArray();
    }

    public void Save(string path) => File.WriteAllBytes(path, ToArray());

    private void WriteTo(Stream stream)
    {
        void Write(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes);
        }

        var pageObjects = _pages.Count;
        var objects = new List<string>();
        // 1: catalog, 2: pages, then one page + content object per page, then the fonts.
        var kids = string.Join(" ", Enumerable.Range(0, pageObjects).Select(index => $"{3 + index} 0 R"));
        var contentStart = 3 + pageObjects;
        var fontRegular = contentStart + pageObjects;
        var fontBold = fontRegular + 1;
        objects.Add($"<< /Type /Catalog /Pages 2 0 R >>");
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pageObjects} >>");
        for (var index = 0; index < pageObjects; index++)
        {
            objects.Add(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth} {PageHeight}] "
                + $"/Resources << /Font << /F1 {fontRegular} 0 R /F2 {fontBold} 0 R >> >> "
                + $"/Contents {contentStart + index} 0 R >>");
        }

        foreach (var page in _pages)
        {
            var content = page.ToString();
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream");
        }

        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

        Write("%PDF-1.4\n");
        Write("% Argus report\n");
        var offsets = new List<long>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(stream.Position);
            Write($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = stream.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
