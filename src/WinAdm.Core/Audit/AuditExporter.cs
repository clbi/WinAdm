using System.Globalization;
using System.Text;
using System.Text.Json;
using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Audit;

public enum AuditExportFormat
{
    /// <summary>Comma-separated values, one row per change, for Excel and auditors.</summary>
    Csv,

    /// <summary>One JSON document with every entry and its changes.</summary>
    Json,

    /// <summary>One JSON object per line (NDJSON), one line per entry. Read by Microsoft Sentinel, Splunk and Elastic.</summary>
    JsonLines,

    /// <summary>ArcSight Common Event Format, one line per change. Read by most SIEMs, including Sentinel, QRadar and Splunk.</summary>
    Cef,
}

/// <summary>Writes audit entries to a file format for auditors or a SIEM. Times are ISO 8601 with their offset (CEF uses epoch milliseconds).</summary>
public static class AuditExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly PlannedChange?[] NoChange = [null];
    private static readonly JsonSerializerOptions JsonLineOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string FileExtension(AuditExportFormat format) => format switch
    {
        AuditExportFormat.Csv => ".csv",
        AuditExportFormat.Json => ".json",
        AuditExportFormat.JsonLines => ".jsonl",
        AuditExportFormat.Cef => ".cef",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string DisplayName(AuditExportFormat format) => format switch
    {
        AuditExportFormat.Csv => "CSV (Excel)",
        AuditExportFormat.Json => "JSON",
        AuditExportFormat.JsonLines => "JSON Lines (SIEM)",
        AuditExportFormat.Cef => "CEF (SIEM)",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>Writes the entries in the given order. <paramref name="productVersion"/> goes in the CEF header.</summary>
    public static async Task WriteAsync(Stream stream, IEnumerable<AuditEntry> entries, AuditExportFormat format, string productVersion = "1.0", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(entries);

        // CSV gets a byte order mark so Excel reads it as UTF-8; the SIEM formats do not.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == AuditExportFormat.Csv);
        await using var writer = new StreamWriter(stream, encoding, bufferSize: 64 * 1024, leaveOpen: true) { NewLine = format == AuditExportFormat.Csv ? "\r\n" : "\n" };
        switch (format)
        {
            case AuditExportFormat.Csv:
                await WriteCsvAsync(writer, entries, cancellationToken).ConfigureAwait(false);
                break;
            case AuditExportFormat.Json:
                await writer.WriteAsync(JsonSerializer.Serialize(entries.Select(ToRecord).ToList(), JsonOptions).AsMemory(), cancellationToken).ConfigureAwait(false);
                await writer.WriteLineAsync().ConfigureAwait(false);
                break;
            case AuditExportFormat.JsonLines:
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await writer.WriteLineAsync(JsonSerializer.Serialize(ToRecord(entry), JsonLineOptions).AsMemory(), cancellationToken).ConfigureAwait(false);
                }

                break;
            case AuditExportFormat.Cef:
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (var line in ToCef(entry, productVersion))
                    {
                        await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
                    }
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The export as a string, for tests and the clipboard.</summary>
    public static async Task<string> WriteToStringAsync(IEnumerable<AuditEntry> entries, AuditExportFormat format, string productVersion = "1.0")
    {
        using var stream = new MemoryStream();
        await WriteAsync(stream, entries, format, productVersion).ConfigureAwait(false);
        return new UTF8Encoding(false).GetString(stream.ToArray()).TrimStart('\uFEFF');
    }

    // ---- CSV ----

    internal static readonly string[] CsvHeader = ["Time", "Admin", "Tenant", "Operation", "Outcome", "Error", "Target", "Attribute", "Before", "After"];

    private static async Task WriteCsvAsync(StreamWriter writer, IEnumerable<AuditEntry> entries, CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync(string.Join(',', CsvHeader).AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string?[] common = [FormatTime(entry.Timestamp), entry.Actor, entry.Tenant, entry.Operation, Outcome(entry), entry.Error];

            // One row per change, so before and after values can be filtered in Excel; an entry with no changes still gets a row.
            IEnumerable<PlannedChange?> changes = entry.Changes.Count == 0 ? NoChange : (IEnumerable<PlannedChange?>)entry.Changes;
            foreach (var change in changes)
            {
                string?[] row = [.. common, change?.Target, change?.What, change?.Before, change?.After];
                await writer.WriteLineAsync(string.Join(',', row.Select(CsvField)).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Quotes a field when needed, and defuses values a spreadsheet would run as a formula.</summary>
    internal static string CsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    // ---- JSON ----

    private sealed record ChangeRecord(string Target, string Attribute, string? Before, string? After);

    private sealed record EntryRecord(string Time, string Admin, string Tenant, string Operation, string Outcome, string? Error, IReadOnlyList<ChangeRecord> Changes);

    private static EntryRecord ToRecord(AuditEntry entry) =>
        new(FormatTime(entry.Timestamp), entry.Actor, entry.Tenant, entry.Operation, Outcome(entry), entry.Error,
            entry.Changes.Select(c => new ChangeRecord(c.Target, c.What, c.Before, c.After)).ToList());

    // ---- CEF ----

    /// <summary>
    /// CEF lines for one entry: one per change, or one for an entry without changes.
    /// Format: CEF:0|Vendor|Product|Version|SignatureID|Name|Severity|Extension.
    /// </summary>
    internal static IEnumerable<string> ToCef(AuditEntry entry, string productVersion)
    {
        var header = string.Join('|',
            "CEF:0",
            CefHeader("WinAdm"),
            CefHeader("WinAdm"),
            CefHeader(productVersion),
            CefHeader(SignatureId(entry.Operation)),
            CefHeader(entry.Operation),
            entry.Succeeded ? "3" : "7");

        IEnumerable<PlannedChange?> changes = entry.Changes.Count == 0 ? NoChange : (IEnumerable<PlannedChange?>)entry.Changes;
        foreach (var change in changes)
        {
            var fields = new List<(string Key, string? Value)>
            {
                ("rt", entry.Timestamp.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
                ("suser", entry.Actor),
                ("act", entry.Operation),
                ("outcome", entry.Succeeded ? "success" : "failure"),
                ("cs1Label", "Tenant"),
                ("cs1", entry.Tenant),
            };

            if (change is not null)
            {
                fields.Add(("duser", change.Target));
                fields.Add(("cs2Label", "Attribute"));
                fields.Add(("cs2", change.What));
                fields.Add(("cs3Label", "Before"));
                fields.Add(("cs3", change.Before));
                fields.Add(("cs4Label", "After"));
                fields.Add(("cs4", change.After));
            }

            if (entry.Error is not null)
            {
                fields.Add(("reason", entry.Error));
            }

            var extension = string.Join(' ', fields.Where(f => f.Value is not null).Select(f => $"{f.Key}={CefValue(f.Value!)}"));
            yield return $"{header}|{extension}";
        }
    }

    /// <summary>A stable id for an operation, such as "reset-password".</summary>
    internal static string SignatureId(string operation)
    {
        var builder = new StringBuilder(operation.Length);
        foreach (var c in operation.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        return builder.ToString().TrimEnd('-') is { Length: > 0 } id ? id : "operation";
    }

    // Header fields escape backslash and pipe; extension values escape backslash, equals and line breaks.
    internal static string CefHeader(string value) =>
        OneLine(value).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal);

    internal static string CefValue(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("=", "\\=", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal);

    private static string OneLine(string value) => value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    // ---- shared ----

    private static string FormatTime(DateTimeOffset time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    private static string Outcome(AuditEntry entry) => entry.Succeeded ? "Succeeded" : "Failed";
}
