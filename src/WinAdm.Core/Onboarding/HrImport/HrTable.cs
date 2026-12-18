using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace WinAdm.Core.Onboarding.HrImport;

/// <summary>A spreadsheet as text: a header row and the data rows under it. Every row has as many cells as there are headers.</summary>
public sealed record HrTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    /// <summary>Reads a .csv, .txt or .xlsx file, chosen by its extension.</summary>
    public static HrTable Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".xlsx" or ".xlsm" => ReadXlsx(stream),
            ".xls" => throw new InvalidDataException("Old .xls files are not supported. Save the file as .xlsx or .csv in Excel."),
            _ => ReadCsv(stream),
        };
    }

    /// <summary>
    /// Reads CSV the way Excel writes it: UTF-8 (with or without BOM) or Windows-1252, separated by semicolon, comma or tab
    /// (whichever the header row uses most), with quoted fields that may hold separators, quotes ("") and line breaks.
    /// </summary>
    public static HrTable ReadCsv(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var text = Decode(buffer.ToArray());

        var firstLine = text.Split('\n', 2)[0];
        var separator = new[] { ';', ',', '\t' }.OrderByDescending(c => firstLine.Count(x => x == c)).First();

        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return FromRows(rows);
    }

    /// <summary>Reads the first worksheet of an .xlsx file. Dates are shown as yyyy-MM-dd.</summary>
    public static HrTable ReadXlsx(Stream stream)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException("The file is not a valid .xlsx workbook.");
        }

        using (zip)
        {
            XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

            var sheetPath = "xl/worksheets/sheet1.xml";
            if (Xml(zip, "xl/workbook.xml") is { } workbook && Xml(zip, "xl/_rels/workbook.xml.rels") is { } rels
                && workbook.Descendants(main + "sheet").FirstOrDefault()?.Attribute(rel + "id")?.Value is { } relId
                && rels.Descendants(pkg + "Relationship").FirstOrDefault(r => r.Attribute("Id")?.Value == relId)?.Attribute("Target")?.Value is { } target)
            {
                sheetPath = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            }

            var sheet = Xml(zip, sheetPath) ?? throw new InvalidDataException("The workbook has no worksheet.");
            var shared = Xml(zip, "xl/sharedStrings.xml")?.Root?.Elements(main + "si")
                .Select(si => string.Concat(si.Descendants(main + "t").Select(t => t.Value))).ToList() ?? [];
            var dateStyles = DateStyles(Xml(zip, "xl/styles.xml"), main);

            var rows = new List<List<string>>();
            foreach (var rowElement in sheet.Descendants(main + "row"))
            {
                var row = new List<string>();
                foreach (var c in rowElement.Elements(main + "c"))
                {
                    var column = ColumnIndex(c.Attribute("r")?.Value) ?? row.Count;
                    while (row.Count < column)
                    {
                        row.Add(string.Empty);
                    }

                    var value = c.Element(main + "v")?.Value ?? string.Empty;
                    var style = int.TryParse(c.Attribute("s")?.Value, out var s) ? s : -1;
                    row.Add(c.Attribute("t")?.Value switch
                    {
                        "s" => int.TryParse(value, out var index) && index < shared.Count ? shared[index] : string.Empty,
                        "inlineStr" => string.Concat(c.Descendants(main + "t").Select(t => t.Value)),
                        "b" => value == "1" ? "TRUE" : "FALSE",
                        _ when dateStyles.Contains(style) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial)
                            => DateTime.FromOADate(serial).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        _ => value,
                    });
                }

                rows.Add(row);
            }

            return FromRows(rows);
        }
    }

    private static HrTable FromRows(List<List<string>> rows)
    {
        // Leading blank lines and fully empty rows (common at the end of exports) are ignored.
        var filled = rows.Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (filled.Count == 0)
        {
            throw new InvalidDataException("The file is empty.");
        }

        var headers = filled[0].Select(h => h.Trim()).ToList();
        while (headers.Count > 0 && headers[^1].Length == 0)
        {
            headers.RemoveAt(headers.Count - 1);
        }

        var data = filled.Skip(1)
            .Select(r => (IReadOnlyList<string>)Enumerable.Range(0, headers.Count).Select(i => i < r.Count ? r[i].Trim() : string.Empty).ToList())
            .ToList();
        return new HrTable(headers, data);
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Excel in Western European locales saves "CSV" as Windows-1252; Latin-1 decodes å, ä, ö the same way.
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static XDocument? Xml(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        if (entry is null)
        {
            return null;
        }

        using var s = entry.Open();
        return XDocument.Load(s);
    }

    private static int? ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return null;
        }

        var index = 0;
        foreach (var ch in reference.TakeWhile(char.IsLetter))
        {
            index = (index * 26) + (char.ToUpperInvariant(ch) - 'A' + 1);
        }

        return index - 1;
    }

    /// <summary>Style indexes whose number format is a date, so serial numbers can be shown as dates.</summary>
    private static HashSet<int> DateStyles(XDocument? styles, XNamespace main)
    {
        var result = new HashSet<int>();
        if (styles?.Root is null)
        {
            return result;
        }

        var customDates = styles.Descendants(main + "numFmt")
            .Where(f => f.Attribute("formatCode")?.Value is { } code && code.Contains('y') && code.Contains('d'))
            .Select(f => int.Parse(f.Attribute("numFmtId")!.Value, CultureInfo.InvariantCulture))
            .ToHashSet();
        var xfs = styles.Root.Element(main + "cellXfs")?.Elements(main + "xf").ToList() ?? [];
        for (var i = 0; i < xfs.Count; i++)
        {
            if (int.TryParse(xfs[i].Attribute("numFmtId")?.Value, out var id) && ((id >= 14 && id <= 22) || customDates.Contains(id)))
            {
                result.Add(i);
            }
        }

        return result;
    }
}
