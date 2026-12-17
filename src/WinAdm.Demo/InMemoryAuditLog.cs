using WinAdm.Core.Abstractions;

namespace WinAdm.Demo;

/// <summary>Audit log kept in memory. Used in tests; the app uses the SQLite log in WinAdm.Storage.</summary>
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

    public Task<IReadOnlyList<AuditEntry>> ReadAsync(DateTimeOffset? since = null, int max = 500, CancellationToken cancellationToken = default) =>
        QueryAsync(new AuditQuery(Since: since, Max: max), cancellationToken);

    public Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            // Stable for equal timestamps: later appends come first, as in the SQLite log.
            IReadOnlyList<AuditEntry> result = _entries
                .Select((entry, index) => (entry, index))
                .Where(x => query.Matches(x.entry))
                .OrderByDescending(x => x.entry.Timestamp)
                .ThenByDescending(x => x.index)
                .Take(query.Max)
                .Select(x => x.entry)
                .ToList();
            return Task.FromResult(result);
        }
    }
}
