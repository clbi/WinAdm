using System.IO.Compression;
using System.Text;
using WinAdm.Core.Onboarding.HrImport;

namespace WinAdm.Core.Tests.HrImport;

public sealed class HrTableTests
{
    private static HrTable Csv(string text, Encoding? encoding = null) =>
        HrTable.ReadCsv(new MemoryStream((encoding ?? new UTF8Encoding(true)).GetPreamble().Concat((encoding ?? Encoding.UTF8).GetBytes(text)).ToArray()));

    [Fact]
    public void Reads_semicolon_csv_with_bom_and_swedish_letters()
    {
        var table = Csv("Förnamn;Efternamn;Avdelning\r\nMärta;Sjöström;Sälj\r\nÅke;Öberg;\r\n");

        Assert.Equal(["Förnamn", "Efternamn", "Avdelning"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["Märta", "Sjöström", "Sälj"], table.Rows[0]);
        Assert.Equal(["Åke", "Öberg", ""], table.Rows[1]);
    }

    [Fact]
    public void Reads_comma_csv_with_quotes_separators_and_line_breaks()
    {
        var table = Csv("First name,Last name,Job title\n\"Anna\",\"Berg\",\"Sales, \"\"North\"\"\nregion\"\nErik,Lind\n\n,,\n");

        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("Sales, \"North\"\nregion", table.Rows[0][2]);
        Assert.Equal(["Erik", "Lind", ""], table.Rows[1]);
    }

    [Fact]
    public void Reads_tab_separated_text()
    {
        var table = Csv("First name\tLast name\nAnna\tBerg");

        Assert.Equal(["Anna", "Berg"], Assert.Single(table.Rows));
    }

    [Fact]
    public void Reads_windows_1252_csv_from_excel()
    {
        var bytes = Encoding.Latin1.GetBytes("Förnamn;Efternamn\r\nÅsa;Ström\r\n");

        var table = HrTable.ReadCsv(new MemoryStream(bytes));

        Assert.Equal("Förnamn", table.Headers[0]);
        Assert.Equal(["Åsa", "Ström"], Assert.Single(table.Rows));
    }

    [Fact]
    public void Empty_file_is_an_error() =>
        Assert.Throws<InvalidDataException>(() => Csv("\r\n;;\r\n"));

    [Fact]
    public void Reads_first_sheet_of_xlsx_with_shared_and_inline_strings_gaps_and_dates()
    {
        using var stream = Xlsx.Build(
            """
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="D1" t="inlineStr"><is><t>Start date</t></is></c></row>
            <row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2" t="inlineStr"><is><t>Sjöström</t></is></c><c r="D2" s="1"><v>46027</v></c></row>
            <row r="3"></row>
            <row r="4"><c r="A4" t="inlineStr"><is><t>Erik</t></is></c><c r="B4" t="inlineStr"><is><t>Lind</t></is></c><c r="C4"><v>42</v></c></row>
            """,
            ["First name", "Last name", "Märta"]);

        var table = HrTable.ReadXlsx(stream);

        Assert.Equal(["First name", "Last name", "", "Start date"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["Märta", "Sjöström", "", "2026-01-05"], table.Rows[0]);
        Assert.Equal(["Erik", "Lind", "42", ""], table.Rows[1]);
    }

    [Fact]
    public void Not_a_workbook_is_an_error() =>
        Assert.Throws<InvalidDataException>(() => HrTable.ReadXlsx(new MemoryStream(Encoding.UTF8.GetBytes("First name;Last name"))));

    [Fact]
    public void Load_picks_reader_by_extension()
    {
        var dir = Directory.CreateTempSubdirectory("winadm-hr-");
        try
        {
            var csv = Path.Combine(dir.FullName, "people.csv");
            File.WriteAllText(csv, "First name;Last name\nAnna;Berg\n");
            var xlsx = Path.Combine(dir.FullName, "people.xlsx");
            using (var file = File.Create(xlsx))
            {
                Xlsx.Build("""<row r="1"><c r="A1" t="inlineStr"><is><t>First name</t></is></c></row><row r="2"><c r="A2" t="inlineStr"><is><t>Anna</t></is></c></row>""", []).CopyTo(file);
            }

            Assert.Equal("Berg", HrTable.Load(csv).Rows[0][1]);
            Assert.Equal("Anna", HrTable.Load(xlsx).Rows[0][0]);
            File.WriteAllText(Path.Combine(dir.FullName, "old.xls"), "x");
            Assert.Throws<InvalidDataException>(() => HrTable.Load(Path.Combine(dir.FullName, "old.xls")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}

/// <summary>Builds a minimal .xlsx the way Excel lays it out: workbook, relationships, shared strings, styles and one sheet.</summary>
internal static class Xlsx
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static MemoryStream Build(string sheetRows, IReadOnlyList<string> sharedStrings)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Staff" sheetId="1" r:id="rId7"/></sheets></workbook>""");
            Add(zip, "xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId7" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/staff.xml"/></Relationships>""");
            Add(zip, "xl/worksheets/staff.xml", $"""<worksheet xmlns="{Main}"><sheetData>{sheetRows}</sheetData></worksheet>""");
            Add(zip, "xl/sharedStrings.xml", $"""<sst xmlns="{Main}">{string.Concat(sharedStrings.Select(s => $"<si><t>{System.Security.SecurityElement.Escape(s)}</t></si>"))}</sst>""");
            Add(zip, "xl/styles.xml", $"""<styleSheet xmlns="{Main}"><cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="14"/></cellXfs></styleSheet>""");
        }

        stream.Position = 0;
        return stream;
    }

    private static void Add(ZipArchive zip, string path, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
