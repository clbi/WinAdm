namespace WinAdm.Core.Abstractions;

public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string Actor,
    string Tenant,
    string Operation,
    bool Succeeded,
    IReadOnlyList<PlannedChange> Changes,
    string? Error);

public enum AuditOutcome
{
    Any,
    Succeeded,
    Failed,
}

/// <summary>
/// A filter for reading the audit log. <see cref="Since"/> is inclusive and <see cref="Until"/> exclusive.
/// <see cref="Text"/> matches, ignoring case, the actor, tenant, operation, error, or any change's target, attribute or values.
/// </summary>
public sealed record AuditQuery(
    DateTimeOffset? Since = null,
    DateTimeOffset? Until = null,
    string? Text = null,
    AuditOutcome Outcome = AuditOutcome.Any,
    int Max = 500)
{
    /// <summary>The reference semantics of a query. Every <see cref="IAuditLog"/> must return the same entries as this.</summary>
    public bool Matches(AuditEntry entry)
    {
        if (Since is { } since && entry.Timestamp < since)
        {
            return false;
        }

        if (Until is { } until && entry.Timestamp >= until)
        {
            return false;
        }

        if (Outcome == AuditOutcome.Succeeded && !entry.Succeeded || Outcome == AuditOutcome.Failed && entry.Succeeded)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(Text))
        {
            return true;
        }

        var text = Text.Trim();
        return Contains(entry.Actor, text) || Contains(entry.Tenant, text) || Contains(entry.Operation, text) || Contains(entry.Error, text)
            || entry.Changes.Any(c => Contains(c.Target, text) || Contains(c.What, text) || Contains(c.Before, text) || Contains(c.After, text));
    }

    public static bool Contains(string? value, string text) => value is not null && value.Contains(text, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Append-only log of everything WinAdm changed. Stored locally at the customer. Nothing in the app can edit or delete entries.</summary>
public interface IAuditLog
{
    Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Entries matching the query, newest first, at most <see cref="AuditQuery.Max"/>.</summary>
    Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditEntry>> ReadAsync(DateTimeOffset? since = null, int max = 500, CancellationToken cancellationToken = default) =>
        QueryAsync(new AuditQuery(Since: since, Max: max), cancellationToken);
}

/// <param name="IsIntact">True when every entry still matches the hash chain written when it was appended.</param>
/// <param name="EntriesChecked">How many entries were checked.</param>
/// <param name="Problem">What was wrong, and at which entry, when <paramref name="IsIntact"/> is false.</param>
public sealed record AuditIntegrityResult(bool IsIntact, int EntriesChecked, string? Problem = null);

/// <summary>An audit log that can prove its entries were not changed or removed outside the app.</summary>
public interface IVerifiableAuditLog : IAuditLog
{
    Task<AuditIntegrityResult> VerifyAsync(CancellationToken cancellationToken = default);
}
