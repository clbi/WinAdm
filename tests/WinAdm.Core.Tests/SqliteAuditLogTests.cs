using Microsoft.Data.Sqlite;
using WinAdm.Core.Abstractions;
using WinAdm.Storage;

namespace WinAdm.Core.Tests;

public sealed class SqliteAuditLogTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static AuditEntry Entry(int minutes, string operation) =>
        new(T0.AddMinutes(minutes), "admin@fab.example", "Fabrikam", operation, true, [new PlannedChange("anna@fab.example", "department", "Sales", "Finance")], null);

    private async Task SeedAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await _db.Log.AppendAsync(Entry(i, $"Operation {i}"));
        }
    }

    /// <summary>Runs SQL on the file the way an outside tool would, with the guard triggers dropped first.</summary>
    private void Tamper(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_db.FilePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP TRIGGER audit_entries_no_update; DROP TRIGGER audit_entries_no_delete;
            DROP TRIGGER audit_changes_no_update; DROP TRIGGER audit_changes_no_delete;
            {sql}
            """;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task Entries_survive_reopening_the_file()
    {
        await SeedAsync(3);

        var reopened = new SqliteAuditLog(_db.FilePath);

        Assert.Equal(3, (await reopened.ReadAsync()).Count);
        await reopened.AppendAsync(Entry(10, "After reopen"));
        Assert.True((await reopened.VerifyAsync()).IsIntact);
    }

    [Fact]
    public async Task Timestamps_round_trip_exactly()
    {
        var precise = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(-5)).AddTicks(1234567);
        await _db.Log.AppendAsync(Entry(0, "x") with { Timestamp = precise });

        var read = Assert.Single(await _db.Log.ReadAsync());

        Assert.Equal(precise.UtcTicks, read.Timestamp.UtcTicks);
        Assert.Equal(precise.Offset, read.Timestamp.Offset);
    }

    [Theory]
    [InlineData("UPDATE audit_entries SET actor = 'someone else'")]
    [InlineData("DELETE FROM audit_entries")]
    [InlineData("UPDATE audit_changes SET after_value = 'Sales'")]
    [InlineData("DELETE FROM audit_changes")]
    public async Task Database_refuses_updates_and_deletes(string sql)
    {
        await SeedAsync(2);

        using var connection = new SqliteConnection($"Data Source={_db.FilePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("append-only", error.Message);
        Assert.True((await _db.Log.VerifyAsync()).IsIntact);
    }

    [Fact]
    public async Task Verify_passes_on_an_untouched_log()
    {
        await SeedAsync(5);

        var result = await _db.Log.VerifyAsync();

        Assert.True(result.IsIntact);
        Assert.Equal(5, result.EntriesChecked);
    }

    [Fact]
    public async Task Verify_passes_on_an_empty_log()
    {
        Assert.Equal(new AuditIntegrityResult(true, 0), await _db.Log.VerifyAsync());
    }

    [Fact]
    public async Task Verify_detects_an_edited_entry()
    {
        await SeedAsync(3);
        Tamper("UPDATE audit_entries SET actor = 'someone@else' WHERE id = 2");

        var result = await _db.Log.VerifyAsync();

        Assert.False(result.IsIntact);
        Assert.Contains("Entry 2", result.Problem);
    }

    [Fact]
    public async Task Verify_detects_an_edited_change()
    {
        await SeedAsync(3);
        Tamper("UPDATE audit_changes SET after_value = 'Sales' WHERE entry_id = 1");

        var result = await _db.Log.VerifyAsync();

        Assert.False(result.IsIntact);
        Assert.Contains("Entry 1", result.Problem);
    }

    [Fact]
    public async Task Verify_detects_a_removed_entry_in_the_middle()
    {
        await SeedAsync(3);
        Tamper("DELETE FROM audit_changes WHERE entry_id = 2; DELETE FROM audit_entries WHERE id = 2");

        var result = await _db.Log.VerifyAsync();

        Assert.False(result.IsIntact);
        Assert.Contains("missing", result.Problem);
    }

    [Fact]
    public async Task Verify_detects_removed_entries_at_the_end()
    {
        await SeedAsync(3);
        Tamper("DELETE FROM audit_changes WHERE entry_id = 3; DELETE FROM audit_entries WHERE id = 3");

        var result = await _db.Log.VerifyAsync();

        Assert.False(result.IsIntact);
        Assert.Contains("last 1 entries were removed", result.Problem);
    }

    [Fact]
    public async Task Concurrent_appends_keep_the_chain_intact()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => _db.Log.AppendAsync(Entry(i, $"Op {i}")))));

        var result = await _db.Log.VerifyAsync();

        Assert.True(result.IsIntact, result.Problem);
        Assert.Equal(20, result.EntriesChecked);
    }

    [Fact]
    public async Task Two_instances_on_the_same_file_keep_the_chain_intact()
    {
        var other = new SqliteAuditLog(_db.FilePath);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() => (i % 2 == 0 ? _db.Log : other).AppendAsync(Entry(i, $"Op {i}")))));

        Assert.True((await _db.Log.VerifyAsync()).IsIntact);
    }

    [Fact]
    public async Task Refuses_a_file_from_a_newer_version()
    {
        await SeedAsync(1);
        using (var connection = new SqliteConnection($"Data Source={_db.FilePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new SqliteAuditLog(_db.FilePath).ReadAsync());

        Assert.Contains("newer version", error.Message);
    }

    [Fact]
    public async Task Works_with_the_operation_runner()
    {
        var runner = new OperationRunner(_db.Log, TimeProvider.System);
        var session = new Session("admin@fab.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

        await runner.RunAsync(new StubOperation(), session);

        var entry = Assert.Single(await _db.Log.ReadAsync());
        Assert.Equal("Stub", entry.Operation);
        Assert.Single(entry.Changes);
    }

    private sealed class StubOperation : IOperation
    {
        public string Name => "Stub";

        public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PlannedChange>>([]);

        public Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Success([new PlannedChange("anna", "title", "A", "B")]));
    }
}
