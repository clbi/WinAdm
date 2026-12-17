namespace WinAdm.Core.Abstractions;

public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string Actor,
    string Tenant,
    string Operation,
    bool Succeeded,
    IReadOnlyList<PlannedChange> Changes,
    string? Error);

/// <summary>Append-only log of everything WinAdm changed. Stored locally at the customer.</summary>
public interface IAuditLog
{
    Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditEntry>> ReadAsync(DateTimeOffset? since = null, int max = 500, CancellationToken cancellationToken = default);
}
