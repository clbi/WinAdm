using WinAdm.Core.Abstractions;

namespace WinAdm.Demo;

/// <summary>Audit log kept in memory. Used in demo mode and tests; the live app will use a local SQLite file.</summary>
public sealed class InMemoryAuditLog : IAuditLog
{
    private readonly List<AuditEntry> _entries = [];
    private readonly Lock _lock = new();

    public Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _entries.Add(entry);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AuditEntry>> ReadAsync(DateTimeOffset? since = null, int max = 500, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            IReadOnlyList<AuditEntry> result = _entries
                .Where(e => since is null || e.Timestamp >= since)
                .OrderByDescending(e => e.Timestamp)
                .Take(max)
                .ToList();
            return Task.FromResult(result);
        }
    }
}
