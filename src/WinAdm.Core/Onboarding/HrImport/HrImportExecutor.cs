using System.Globalization;
using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Onboarding.HrImport;

/// <summary>What happened to one person in an HR import.</summary>
public sealed record HrImportResult(HrImportRow Row, bool Succeeded, string? CreatedUserId, string Message)
{
    /// <summary>The generated password, if an account was created. Shown and exported for hand-over, never logged.</summary>
    public string? InitialPassword => CreatedUserId is null ? null : Row.Plan?.User.InitialPassword;
}

/// <summary>
/// Creates the people in an HR import one at a time. Each person is its own operation in the change log, so a failure
/// stops only that person and the rest carry on.
/// </summary>
public sealed class HrImportExecutor(IDirectoryWriter writer, OperationRunner runner)
{
    public async Task<IReadOnlyList<HrImportResult>> RunAsync(
        IEnumerable<HrImportRow> rows,
        Session session,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<HrImportResult>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row.CanCreate)
            {
                results.Add(new HrImportResult(row, false, null, "Skipped: " + string.Join(" ", row.Errors.Concat(row.Plan?.Errors ?? []).Distinct())));
            }
            else
            {
                var operation = new CreateUserOperation(row.Plan!, writer);
                var result = await runner.RunAsync(operation, session, cancellationToken).ConfigureAwait(false);
                var message = result.Succeeded
                    ? $"Created with {result.Applied.Count} changes."
                    : operation.CreatedUserId is null
                        ? $"Not created. {result.Error}"
                        : $"Created but not finished. {result.Error} Finish the rest by hand.";
                results.Add(new HrImportResult(row, result.Succeeded, operation.CreatedUserId, message));
            }

            progress?.Report(results.Count);
        }

        return results;
    }

    /// <summary>The results as CSV for hand-over to HR or managers. Includes the initial passwords, so treat the file as secret.</summary>
    public static string ToCsv(IEnumerable<HrImportResult> results, string? separator = null)
    {
        separator ??= CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        var lines = new List<string>
        {
            Csv.Line(["Row", "Display name", "User principal name", "Mail", "SAM account name", "Template", "Initial password", "Status", "Message"], separator),
        };
        foreach (var r in results)
        {
            var user = r.Row.Plan?.User;
            lines.Add(Csv.Line(
                [
                    r.Row.RowNumber.ToString(CultureInfo.InvariantCulture),
                    r.Row.DisplayName,
                    r.CreatedUserId is null ? null : user?.UserPrincipalName,
                    r.CreatedUserId is null ? null : user?.Mail,
                    r.CreatedUserId is null ? null : user?.SamAccountName,
                    r.Row.Template?.Name,
                    r.InitialPassword,
                    r.Succeeded ? "Created" : r.CreatedUserId is null ? "Not created" : "Partly created",
                    r.Message,
                ],
                separator));
        }

        return string.Join("\r\n", lines) + "\r\n";
    }
}
