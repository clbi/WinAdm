using WinAdm.Core.Abstractions;
using WinAdm.Demo;
using WinAdm.Storage;

namespace WinAdm.Core.Tests;

/// <summary>Behaviour every audit log must share. Runs against the in-memory log and the SQLite log.</summary>
public abstract class AuditLogContractTests : IDisposable
{
    protected static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(1));

    protected abstract IAuditLog Log { get; }

    public virtual void Dispose() => GC.SuppressFinalize(this);

    protected static AuditEntry Entry(int minutes, string operation = "Disable account", bool ok = true, string actor = "admin@fab.example", params PlannedChange[] changes) =>
        new(T0.AddMinutes(minutes), actor, "Fabrikam", operation, ok, changes, ok ? null : "Access denied");

    private async Task SeedAsync()
    {
        await Log.AppendAsync(Entry(0, "Disable account", true, "admin@fab.example", new PlannedChange("anna@fab.example", "accountEnabled", "true", "false")));
        await Log.AppendAsync(Entry(10, "Reset password", false, "helpdesk@fab.example", new PlannedChange("Björn Öberg", "password", null, "(set)")));
        await Log.AppendAsync(Entry(20, "Add to group", true, "admin@fab.example",
            new PlannedChange("carl@fab.example", "memberOf", null, "Finance"),
            new PlannedChange("dana@fab.example", "memberOf", null, "Finance")));
        await Log.AppendAsync(Entry(30, "Onboard user", true, "helpdesk@fab.example"));
    }

    [Fact]
    public async Task Entries_come_back_newest_first_with_all_fields()
    {
        await SeedAsync();

        var entries = await Log.QueryAsync(new AuditQuery());

        Assert.Equal(["Onboard user", "Add to group", "Reset password", "Disable account"], entries.Select(e => e.Operation));
        var reset = entries[2];
        Assert.Equal(T0.AddMinutes(10), reset.Timestamp);
        Assert.Equal(TimeSpan.FromHours(1), reset.Timestamp.Offset);
        Assert.Equal("helpdesk@fab.example", reset.Actor);
        Assert.Equal("Fabrikam", reset.Tenant);
        Assert.False(reset.Succeeded);
        Assert.Equal("Access denied", reset.Error);
        Assert.Equal([new PlannedChange("Björn Öberg", "password", null, "(set)")], reset.Changes);
        Assert.Equal(2, entries[1].Changes.Count);
        Assert.Equal("carl@fab.example", entries[1].Changes[0].Target);
        Assert.Empty(entries[0].Changes);
    }

    [Theory]
    [InlineData("ANNA@", new[] { "Disable account" })]
    [InlineData("öberg", new[] { "Reset password" })]
    [InlineData("finance", new[] { "Add to group" })]
    [InlineData("helpdesk", new[] { "Onboard user", "Reset password" })]
    [InlineData("denied", new[] { "Reset password" })]
    [InlineData("fabrikam", new[] { "Onboard user", "Add to group", "Reset password", "Disable account" })]
    [InlineData("nobody", new string[0])]
    public async Task Text_filter_matches_any_field_ignoring_case(string text, string[] expected)
    {
        await SeedAsync();

        var entries = await Log.QueryAsync(new AuditQuery(Text: text));

        Assert.Equal(expected, entries.Select(e => e.Operation));
    }

    [Fact]
    public async Task Time_range_is_inclusive_from_and_exclusive_until()
    {
        await SeedAsync();

        var entries = await Log.QueryAsync(new AuditQuery(Since: T0.AddMinutes(10), Until: T0.AddMinutes(30)));

        Assert.Equal(["Add to group", "Reset password"], entries.Select(e => e.Operation));
    }

    [Fact]
    public async Task Time_range_compares_instants_not_local_clock_times()
    {
        await SeedAsync();

        // 08:10 UTC is 09:10 at +01:00.
        var entries = await Log.QueryAsync(new AuditQuery(Since: new DateTimeOffset(2026, 12, 1, 8, 10, 0, TimeSpan.Zero)));

        Assert.Equal(3, entries.Count);
    }

    [Theory]
    [InlineData(AuditOutcome.Succeeded, 3)]
    [InlineData(AuditOutcome.Failed, 1)]
    [InlineData(AuditOutcome.Any, 4)]
    public async Task Outcome_filter(AuditOutcome outcome, int expected)
    {
        await SeedAsync();

        Assert.Equal(expected, (await Log.QueryAsync(new AuditQuery(Outcome: outcome))).Count);
    }

    [Fact]
    public async Task Max_keeps_the_newest_entries()
    {
        await SeedAsync();

        var entries = await Log.QueryAsync(new AuditQuery(Max: 2));

        Assert.Equal(["Onboard user", "Add to group"], entries.Select(e => e.Operation));
    }

    [Fact]
    public async Task Filters_combine()
    {
        await SeedAsync();

        var entries = await Log.QueryAsync(new AuditQuery(Since: T0.AddMinutes(5), Text: "admin@", Outcome: AuditOutcome.Succeeded));

        Assert.Equal(["Add to group"], entries.Select(e => e.Operation));
    }

    [Theory]
    [InlineData("admin finance", new[] { "Add to group" })]
    [InlineData("helpdesk password", new[] { "Reset password" })]
    [InlineData("\"add to\"", new[] { "Add to group" })]
    [InlineData("\"to add\"", new string[0])]
    [InlineData("anna finance", new string[0])]
    [InlineData("  \"  ", new[] { "Onboard user", "Add to group", "Reset password", "Disable account" })]
    public async Task Every_search_term_must_match(string text, string[] expected)
    {
        await SeedAsync();

        var entries = await Log.QueryAsync(new AuditQuery(Text: text));

        Assert.Equal(expected, entries.Select(e => e.Operation));
    }

    [Fact]
    public async Task Actor_and_operation_filters_match_the_whole_value_ignoring_case()
    {
        await SeedAsync();

        Assert.Equal(["Onboard user", "Reset password"], (await Log.QueryAsync(new AuditQuery(Actor: "HelpDesk@Fab.Example"))).Select(e => e.Operation));
        Assert.Empty(await Log.QueryAsync(new AuditQuery(Actor: "helpdesk")));
        Assert.Equal(["Reset password"], (await Log.QueryAsync(new AuditQuery(Operation: " reset PASSWORD "))).Select(e => e.Operation));
        Assert.Empty(await Log.QueryAsync(new AuditQuery(Operation: "Reset")));
    }

    [Fact]
    public async Task Facets_list_distinct_admins_and_operations_sorted()
    {
        await SeedAsync();
        await Log.AppendAsync(Entry(40, "disable ACCOUNT", true, "Admin@fab.example"));

        var facets = await Log.GetFacetsAsync();

        Assert.Equal(["admin@fab.example", "helpdesk@fab.example"], facets.Actors, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["Add to group", "Disable account", "Onboard user", "Reset password"], facets.Operations, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unlimited_returns_everything()
    {
        for (var i = 0; i < 600; i++)
        {
            await Log.AppendAsync(Entry(i));
        }

        Assert.Equal(600, (await Log.QueryAsync(new AuditQuery(Max: AuditQuery.Unlimited))).Count);
    }

    [Fact]
    public async Task Equal_timestamps_keep_the_later_append_first()
    {
        await Log.AppendAsync(Entry(0, "First"));
        await Log.AppendAsync(Entry(0, "Second"));

        Assert.Equal(["Second", "First"], (await Log.ReadAsync()).Select(e => e.Operation));
    }

    [Fact]
    public async Task Query_semantics_match_the_reference_filter()
    {
        await SeedAsync();
        var all = await Log.QueryAsync(new AuditQuery());
        AuditQuery[] queries =
        [
            new(Text: "fab.example"),
            new(Text: "  finance  "),
            new(Outcome: AuditOutcome.Failed, Text: "password"),
            new(Since: T0.AddMinutes(20)),
            new(Until: T0.AddMinutes(20)),
            new(Text: "admin finance"),
            new(Text: "\"reset password\" helpdesk"),
            new(Actor: "HELPDESK@fab.example"),
            new(Operation: "add to group", Text: "dana"),
        ];

        foreach (var query in queries)
        {
            var expected = all.Where(query.Matches).Select(e => e.Operation);
            Assert.Equal(expected, (await Log.QueryAsync(query)).Select(e => e.Operation));
        }
    }
}

public sealed class InMemoryAuditLogTests : AuditLogContractTests
{
    protected override IAuditLog Log { get; } = new InMemoryAuditLog();
}

public sealed class SqliteAuditLogContractTests : AuditLogContractTests
{
    private readonly TempDatabase _db = new();

    protected override IAuditLog Log => _db.Log;

    public override void Dispose()
    {
        _db.Dispose();
        base.Dispose();
    }
}

internal sealed class TempDatabase : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winadm-tests", Guid.NewGuid().ToString("n"));

    public TempDatabase()
    {
        FilePath = Path.Combine(_directory, "audit.db");
        Log = new SqliteAuditLog(FilePath);
    }

    public string FilePath { get; }

    public SqliteAuditLog Log { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a file still open elsewhere is left in the temp folder.
        }
    }
}
