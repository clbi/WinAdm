using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WinAdm.Core.Abstractions;

namespace WinAdm.Storage;

/// <summary>
/// The audit log as a local SQLite file. It is append-only in two ways:
/// triggers in the database refuse every UPDATE and DELETE, and each entry carries a SHA-256 hash
/// chained to the entry before it, so <see cref="VerifyAsync"/> can tell when the file was edited
/// with another tool.
/// </summary>
public sealed class SqliteAuditLog : IVerifiableAuditLog
{
    private const int SchemaVersion = 1;
    private const string GenesisHash = "";

    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteAuditLog(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // No pooling, so the file is closed between calls and can be backed up or moved while the app runs.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
    }

    /// <summary>Full path of the database file.</summary>
    public string Path { get; }

    /// <summary>The default location: %LOCALAPPDATA%\WinAdm\{fileName}.</summary>
    public static string DefaultPath(string fileName = "audit.db") =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinAdm", fileName);

    public async Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var previousHash = await ScalarAsync<string>(connection, transaction, "SELECT hash FROM audit_entries ORDER BY id DESC LIMIT 1", cancellationToken).ConfigureAwait(false)
                ?? GenesisHash;
            var hash = ComputeHash(previousHash, entry);

            long id;
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO audit_entries (utc_ticks, offset_minutes, actor, tenant, operation, succeeded, error, prev_hash, hash)
                    VALUES ($ticks, $offset, $actor, $tenant, $operation, $succeeded, $error, $prev, $hash)
                    RETURNING id
                    """;
                insert.Parameters.AddWithValue("$ticks", entry.Timestamp.UtcTicks);
                insert.Parameters.AddWithValue("$offset", (int)entry.Timestamp.Offset.TotalMinutes);
                insert.Parameters.AddWithValue("$actor", entry.Actor);
                insert.Parameters.AddWithValue("$tenant", entry.Tenant);
                insert.Parameters.AddWithValue("$operation", entry.Operation);
                insert.Parameters.AddWithValue("$succeeded", entry.Succeeded ? 1 : 0);
                insert.Parameters.AddWithValue("$error", (object?)entry.Error ?? DBNull.Value);
                insert.Parameters.AddWithValue("$prev", previousHash);
                insert.Parameters.AddWithValue("$hash", hash);
                id = (long)(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }

            for (var i = 0; i < entry.Changes.Count; i++)
            {
                var change = entry.Changes[i];
                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO audit_changes (entry_id, seq, target, what, before_value, after_value)
                    VALUES ($id, $seq, $target, $what, $before, $after)
                    """;
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$seq", i);
                insert.Parameters.AddWithValue("$target", change.Target);
                insert.Parameters.AddWithValue("$what", change.What);
                insert.Parameters.AddWithValue("$before", (object?)change.Before ?? DBNull.Value);
                insert.Parameters.AddWithValue("$after", (object?)change.After ?? DBNull.Value);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<IReadOnlyList<AuditEntry>> ReadAsync(DateTimeOffset? since = null, int max = 500, CancellationToken cancellationToken = default) =>
        QueryAsync(new AuditQuery(Since: since, Max: max), cancellationToken);

    public async Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Max <= 0)
        {
            return [];
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

        var rows = new List<(long Id, AuditEntry Entry)>();
        await using (var select = connection.CreateCommand())
        {
            // winadm_contains and winadm_equals are registered on every connection and use the same comparisons as AuditQuery.Matches.
            var sql = new StringBuilder("""
                SELECT id, utc_ticks, offset_minutes, actor, tenant, operation, succeeded, error
                FROM audit_entries e
                WHERE ($since IS NULL OR utc_ticks >= $since)
                  AND ($until IS NULL OR utc_ticks < $until)
                  AND ($outcome = 0 OR succeeded = ($outcome = 1))
                  AND ($actor IS NULL OR winadm_equals(actor, $actor))
                  AND ($operation IS NULL OR winadm_equals(operation, $operation))
                """);
            var terms = query.Terms;
            for (var i = 0; i < terms.Count; i++)
            {
                var p = $"$t{i}";
                sql.Append(CultureInfo.InvariantCulture, $"""

                      AND (winadm_contains(actor, {p}) OR winadm_contains(tenant, {p})
                           OR winadm_contains(operation, {p}) OR winadm_contains(error, {p})
                           OR EXISTS (SELECT 1 FROM audit_changes c WHERE c.entry_id = e.id
                                      AND (winadm_contains(c.target, {p}) OR winadm_contains(c.what, {p})
                                           OR winadm_contains(c.before_value, {p}) OR winadm_contains(c.after_value, {p}))))
                    """);
                select.Parameters.AddWithValue(p, terms[i]);
            }

            sql.Append("""

                ORDER BY utc_ticks DESC, id DESC
                LIMIT $max
                """);
            select.CommandText = sql.ToString();
            select.Parameters.AddWithValue("$since", (object?)query.Since?.UtcTicks ?? DBNull.Value);
            select.Parameters.AddWithValue("$until", (object?)query.Until?.UtcTicks ?? DBNull.Value);
            select.Parameters.AddWithValue("$outcome", (int)query.Outcome);
            select.Parameters.AddWithValue("$actor", NullIfBlank(query.Actor));
            select.Parameters.AddWithValue("$operation", NullIfBlank(query.Operation));
            select.Parameters.AddWithValue("$max", query.Max);

            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((reader.GetInt64(0), ReadEntry(reader, [])));
            }
        }

        if (rows.Count == 0)
        {
            return [];
        }

        var changes = await ReadChangesAsync(connection, rows.Select(r => r.Id), cancellationToken).ConfigureAwait(false);
        return rows.Select(r => r.Entry with { Changes = changes.GetValueOrDefault(r.Id) ?? [] }).ToList();
    }

    public async Task<AuditFacets> GetFacetsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return new AuditFacets(
            await DistinctAsync(connection, "actor", cancellationToken).ConfigureAwait(false),
            await DistinctAsync(connection, "operation", cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IReadOnlyList<string>> DistinctAsync(SqliteConnection connection, string column, CancellationToken cancellationToken)
    {
        await using var select = connection.CreateCommand();
        select.CommandText = $"SELECT DISTINCT {column} FROM audit_entries";
        var values = new List<string>();
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            values.Add(reader.GetString(0));
        }

        return AuditFacets.Distinct(values);
    }

    private static object NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    public async Task<AuditIntegrityResult> VerifyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var changes = await ReadChangesAsync(connection, null, cancellationToken).ConfigureAwait(false);

        await using var select = connection.CreateCommand();
        select.CommandText = """
            SELECT id, utc_ticks, offset_minutes, actor, tenant, operation, succeeded, error, prev_hash, hash
            FROM audit_entries ORDER BY id
            """;
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var expectedPrevious = GenesisHash;
        long lastId = 0;
        var count = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetInt64(0);
            var entry = ReadEntry(reader, changes.GetValueOrDefault(id) ?? []);
            var previous = reader.GetString(8);
            var stored = reader.GetString(9);
            count++;

            if (id != lastId + 1)
            {
                return new AuditIntegrityResult(false, count, $"Entries {lastId + 1}–{id - 1} are missing.");
            }

            if (previous != expectedPrevious)
            {
                return new AuditIntegrityResult(false, count, $"Entry {id} does not follow entry {lastId}: an entry was removed or reordered.");
            }

            if (ComputeHash(previous, entry) != stored)
            {
                return new AuditIntegrityResult(false, count, $"Entry {id} ({entry.Operation} by {entry.Actor}) was changed after it was written.");
            }

            expectedPrevious = stored;
            lastId = id;
        }

        await reader.DisposeAsync().ConfigureAwait(false);

        // AUTOINCREMENT remembers the highest id ever used, so removed entries at the end still show.
        var highest = await ScalarAsync<long?>(connection, null, "SELECT seq FROM sqlite_sequence WHERE name = 'audit_entries'", cancellationToken).ConfigureAwait(false) ?? 0;
        if (highest > lastId)
        {
            return new AuditIntegrityResult(false, count, $"The last {highest - lastId} entries were removed.");
        }

        return new AuditIntegrityResult(true, count);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            connection.CreateFunction<string?, string?, bool>(
                "winadm_contains",
                (value, text) => text is not null && AuditQuery.Contains(value, text),
                isDeterministic: true);
            connection.CreateFunction<string?, string?, bool>(
                "winadm_equals",
                (value, text) => value is not null && text is not null && string.Equals(value, text, StringComparison.OrdinalIgnoreCase),
                isDeterministic: true);
            await EnsureSchemaAsync(connection, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task EnsureSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            var version = await ScalarAsync<long>(connection, null, "PRAGMA user_version", cancellationToken).ConfigureAwait(false);
            if (version > SchemaVersion)
            {
                throw new InvalidOperationException($"The audit log at {Path} was written by a newer version of WinAdm (schema {version}).");
            }

            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS audit_entries (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    utc_ticks INTEGER NOT NULL,
                    offset_minutes INTEGER NOT NULL,
                    actor TEXT NOT NULL,
                    tenant TEXT NOT NULL,
                    operation TEXT NOT NULL,
                    succeeded INTEGER NOT NULL,
                    error TEXT,
                    prev_hash TEXT NOT NULL,
                    hash TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_audit_entries_time ON audit_entries (utc_ticks);
                CREATE TABLE IF NOT EXISTS audit_changes (
                    entry_id INTEGER NOT NULL REFERENCES audit_entries (id),
                    seq INTEGER NOT NULL,
                    target TEXT NOT NULL,
                    what TEXT NOT NULL,
                    before_value TEXT,
                    after_value TEXT,
                    PRIMARY KEY (entry_id, seq)
                );
                CREATE TRIGGER IF NOT EXISTS audit_entries_no_update BEFORE UPDATE ON audit_entries
                BEGIN SELECT RAISE(ABORT, 'The audit log is append-only.'); END;
                CREATE TRIGGER IF NOT EXISTS audit_entries_no_delete BEFORE DELETE ON audit_entries
                BEGIN SELECT RAISE(ABORT, 'The audit log is append-only.'); END;
                CREATE TRIGGER IF NOT EXISTS audit_changes_no_update BEFORE UPDATE ON audit_changes
                BEGIN SELECT RAISE(ABORT, 'The audit log is append-only.'); END;
                CREATE TRIGGER IF NOT EXISTS audit_changes_no_delete BEFORE DELETE ON audit_changes
                BEGIN SELECT RAISE(ABORT, 'The audit log is append-only.'); END;
                PRAGMA user_version = {SchemaVersion};
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static async Task<Dictionary<long, List<PlannedChange>>> ReadChangesAsync(SqliteConnection connection, IEnumerable<long>? entryIds, CancellationToken cancellationToken)
    {
        await using var select = connection.CreateCommand();
        select.CommandText = entryIds is null
            ? "SELECT entry_id, target, what, before_value, after_value FROM audit_changes ORDER BY entry_id, seq"
            : "SELECT entry_id, target, what, before_value, after_value FROM audit_changes WHERE entry_id IN (SELECT value FROM json_each($ids)) ORDER BY entry_id, seq";
        if (entryIds is not null)
        {
            select.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(entryIds));
        }

        var result = new Dictionary<long, List<PlannedChange>>();
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetInt64(0);
            if (!result.TryGetValue(id, out var list))
            {
                result[id] = list = [];
            }

            list.Add(new PlannedChange(reader.GetString(1), reader.GetString(2), NullableString(reader, 3), NullableString(reader, 4)));
        }

        return result;
    }

    private static AuditEntry ReadEntry(SqliteDataReader reader, IReadOnlyList<PlannedChange> changes)
    {
        var utc = new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero);
        var timestamp = utc.ToOffset(TimeSpan.FromMinutes(reader.GetInt32(2)));
        return new AuditEntry(timestamp, reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt64(6) != 0, changes, NullableString(reader, 7));
    }

    private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static async Task<T?> ScalarAsync<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull)
        {
            return default;
        }

        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }

    /// <summary>SHA-256 over the previous hash and an unambiguous JSON form of the entry, in hex.</summary>
    internal static string ComputeHash(string previousHash, AuditEntry entry)
    {
        var canonical = JsonSerializer.Serialize(new object?[]
        {
            previousHash,
            entry.Timestamp.UtcTicks,
            (int)entry.Timestamp.Offset.TotalMinutes,
            entry.Actor,
            entry.Tenant,
            entry.Operation,
            entry.Succeeded,
            entry.Error,
            entry.Changes.Select(c => new[] { c.Target, c.What, c.Before, c.After }).ToArray(),
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
