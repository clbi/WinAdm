using System.Text;
using System.Text.Json;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Audit;

namespace WinAdm.Core.Tests;

public class AuditExporterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(1));

    private static readonly AuditEntry[] Entries =
    [
        new(T0, "admin@fab.example", "Fabrikam", "Add to group", true,
            [new PlannedChange("carl@fab.example", "memberOf", null, "Finance, Oslo"), new PlannedChange("dana@fab.example", "memberOf", null, "Finance")], null),
        new(T0.AddMinutes(-5), "helpdesk@fab.example", "Fabrikam", "Reset password", false, [], "Access \"denied\"\nby policy"),
    ];

    [Fact]
    public async Task Csv_has_one_row_per_change_and_quotes_when_needed()
    {
        var csv = await AuditExporter.WriteToStringAsync(Entries, AuditExportFormat.Csv);

        var lines = csv.Split("\r\n");
        Assert.Equal("Time,Admin,Tenant,Operation,Outcome,Error,Target,Attribute,Before,After", lines[0]);
        Assert.Equal("2026-12-01T09:30:00.000+01:00,admin@fab.example,Fabrikam,Add to group,Succeeded,,carl@fab.example,memberOf,,\"Finance, Oslo\"", lines[1]);
        Assert.Equal("2026-12-01T09:30:00.000+01:00,admin@fab.example,Fabrikam,Add to group,Succeeded,,dana@fab.example,memberOf,,Finance", lines[2]);
        Assert.StartsWith("2026-12-01T09:25:00.000+01:00,helpdesk@fab.example,Fabrikam,Reset password,Failed,\"Access \"\"denied\"\"\nby policy\",,,,", csv.Split("\r\n")[3]);
    }

    [Fact]
    public async Task Csv_starts_with_a_byte_order_mark_for_excel()
    {
        using var stream = new MemoryStream();
        await AuditExporter.WriteAsync(stream, Entries, AuditExportFormat.Csv);

        Assert.Equal(Encoding.UTF8.Preamble.ToArray(), stream.ToArray().Take(3));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("+46 70", "'+46 70")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("plain", "plain")]
    public async Task Csv_defuses_spreadsheet_formulas(string value, string expected)
    {
        AuditEntry[] entries = [new(T0, "a", "t", "Set attribute", true, [new PlannedChange("x", "phone", null, value)], null)];

        var csv = await AuditExporter.WriteToStringAsync(entries, AuditExportFormat.Csv);

        Assert.EndsWith("," + expected, csv.Split("\r\n")[1]);
    }

    [Fact]
    public async Task Json_is_an_array_of_entries_with_changes()
    {
        var json = await AuditExporter.WriteToStringAsync(Entries, AuditExportFormat.Json);

        using var doc = JsonDocument.Parse(json);
        var first = doc.RootElement[0];
        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal("2026-12-01T09:30:00.000+01:00", first.GetProperty("time").GetString());
        Assert.Equal("admin@fab.example", first.GetProperty("admin").GetString());
        Assert.Equal("Succeeded", first.GetProperty("outcome").GetString());
        Assert.Equal("Finance, Oslo", first.GetProperty("changes")[0].GetProperty("after").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("changes")[0].GetProperty("before").ValueKind);
        Assert.Equal("Access \"denied\"\nby policy", doc.RootElement[1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task Json_lines_has_one_compact_object_per_entry()
    {
        var text = await AuditExporter.WriteToStringAsync(Entries, AuditExportFormat.JsonLines);

        var lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => JsonDocument.Parse(line).Dispose());
        Assert.Equal("Reset password", JsonDocument.Parse(lines[1]).RootElement.GetProperty("operation").GetString());
    }

    [Fact]
    public async Task Cef_has_one_event_per_change_with_standard_fields()
    {
        var text = await AuditExporter.WriteToStringAsync(Entries, AuditExportFormat.Cef, "1.2.3");

        var lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Equal(
            $"CEF:0|WinAdm|WinAdm|1.2.3|add-to-group|Add to group|3|rt={T0.ToUnixTimeMilliseconds()} suser=admin@fab.example act=Add to group outcome=success " +
            "cs1Label=Tenant cs1=Fabrikam duser=carl@fab.example cs2Label=Attribute cs2=memberOf cs3Label=Before cs4Label=After cs4=Finance, Oslo",
            lines[0]);
        Assert.Contains("duser=dana@fab.example", lines[1]);
        Assert.StartsWith("CEF:0|WinAdm|WinAdm|1.2.3|reset-password|Reset password|7|", lines[2]);
        Assert.EndsWith("outcome=failure cs1Label=Tenant cs1=Fabrikam reason=Access \"denied\"\\nby policy", lines[2]);
    }

    [Fact]
    public async Task Cef_escapes_header_and_extension_values()
    {
        AuditEntry[] entries = [new(T0, "a=b\\c", "t", "Odd|name", true, [new PlannedChange("x", "y", "1=2", "line\r\nbreak")], null)];

        var line = (await AuditExporter.WriteToStringAsync(entries, AuditExportFormat.Cef)).TrimEnd('\n');

        Assert.Single(line.Split('\n'));
        Assert.StartsWith("CEF:0|WinAdm|WinAdm|1.0|odd-name|Odd\\|name|3|", line);
        Assert.Contains("suser=a\\=b\\\\c ", line);
        Assert.Contains("cs3=1\\=2 ", line);
        Assert.EndsWith("cs4=line\\nbreak", line);
    }

    [Fact]
    public async Task Empty_exports_are_valid()
    {
        Assert.Equal("Time,Admin,Tenant,Operation,Outcome,Error,Target,Attribute,Before,After\r\n", await AuditExporter.WriteToStringAsync([], AuditExportFormat.Csv));
        Assert.Equal("[]\n", await AuditExporter.WriteToStringAsync([], AuditExportFormat.Json));
        Assert.Equal(string.Empty, await AuditExporter.WriteToStringAsync([], AuditExportFormat.Cef));
    }

    [Theory]
    [InlineData(AuditExportFormat.Csv, ".csv")]
    [InlineData(AuditExportFormat.Json, ".json")]
    [InlineData(AuditExportFormat.JsonLines, ".jsonl")]
    [InlineData(AuditExportFormat.Cef, ".cef")]
    public void Every_format_has_an_extension_and_a_name(AuditExportFormat format, string extension)
    {
        Assert.Equal(extension, AuditExporter.FileExtension(format));
        Assert.False(string.IsNullOrWhiteSpace(AuditExporter.DisplayName(format)));
    }
}
