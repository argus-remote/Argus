using System.IO.Compression;
using System.Text;

namespace RemoteAdmin.Server;

/// <summary>
/// Minimal multi-sheet XLSX writer (Office Open XML): one zip with the workbook parts and
/// inline-string cells, enough for Excel, LibreOffice and Google Sheets. No dependency.
/// </summary>
public sealed class XlsxWriter
{
    private readonly List<(string Name, string[][] Rows)> _sheets = new();

    public void AddSheet(string name, string[][] rows) => _sheets.Add((name, rows));

    public int SheetCount => _sheets.Count;

    public void Save(string path)
    {
        if (_sheets.Count == 0)
        {
            throw new InvalidOperationException("Nothing to export.");
        }

        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(zip, "[Content_Types].xml", ContentTypes());
        Write(zip, "_rels/.rels", RootRelationships());
        Write(zip, "xl/workbook.xml", Workbook());
        Write(zip, "xl/_rels/workbook.xml.rels", WorkbookRelationships());
        for (var index = 0; index < _sheets.Count; index++)
        {
            Write(zip, $"xl/worksheets/sheet{index + 1}.xml", Sheet(_sheets[index].Rows));
        }
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        using var entryStream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        entryStream.Write(bytes, 0, bytes.Length);
    }

    private string ContentTypes()
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        builder.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        builder.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        builder.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        for (var index = 0; index < _sheets.Count; index++)
        {
            builder.Append($"<Override PartName=\"/xl/worksheets/sheet{index + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        }

        builder.Append("</Types>");
        return builder.ToString();
    }

    private static string RootRelationships() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
        + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
        + "</Relationships>";

    private string Workbook()
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        for (var index = 0; index < _sheets.Count; index++)
        {
            // Excel limits sheet names to 31 characters and forbids : \ / ? * [ ]
            var name = new string(_sheets[index].Name.Select(character => ":\\/?*[]".Contains(character) ? '-' : character).ToArray());
            if (name.Length > 31)
            {
                name = name[..31];
            }

            builder.Append($"<sheet name=\"{Escape(name)}\" sheetId=\"{index + 1}\" r:id=\"rId{index + 1}\"/>");
        }

        builder.Append("</sheets></workbook>");
        return builder.ToString();
    }

    private string WorkbookRelationships()
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var index = 0; index < _sheets.Count; index++)
        {
            builder.Append($"<Relationship Id=\"rId{index + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{index + 1}.xml\"/>");
        }

        builder.Append("</Relationships>");
        return builder.ToString();
    }

    private static string Sheet(string[][] rows)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        builder.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var row = 0; row < rows.Length; row++)
        {
            builder.Append($"<row r=\"{row + 1}\">");
            for (var column = 0; column < rows[row].Length; column++)
            {
                var value = rows[row][column] ?? "";
                var reference = ColumnName(column) + (row + 1);
                // Only plain numbers become numeric cells: "007" or "0.50" keep their exact text.
                var isNumber = value.Length > 0
                               && double.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var number)
                               && number.ToString(System.Globalization.CultureInfo.InvariantCulture) == value;
                if (isNumber)
                {
                    builder.Append($"<c r=\"{reference}\"><v>{Escape(value)}</v></c>");
                }
                else
                {
                    builder.Append($"<c r=\"{reference}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(value)}</t></is></c>");
                }
            }

            builder.Append("</row>");
        }

        builder.Append("</sheetData></worksheet>");
        return builder.ToString();
    }

    private static string ColumnName(int index)
    {
        var name = "";
        index++;
        while (index > 0)
        {
            var remainder = (index - 1) % 26;
            name = (char)('A' + remainder) + name;
            index = (index - 1) / 26;
        }

        return name;
    }

    private static string Escape(string value) =>
        value.Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;");
}
