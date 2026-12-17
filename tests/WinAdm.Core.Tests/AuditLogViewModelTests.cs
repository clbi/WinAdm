using WinAdm.Core.Abstractions;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.Core.Tests;

public class AuditLogViewModelTests
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");

    private sealed class FixedClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => zone;
    }

    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero), Stockholm);

    private static async Task<(AuditLogViewModel Vm, InMemoryAuditLog Log)> CreateAsync()
    {
        var log = new InMemoryAuditLog();
        // 2026-12-15 23:30 UTC is 2026-12-16 00:30 local.
        await log.AppendAsync(new AuditEntry(new DateTimeOffset(2026, 12, 15, 23, 30, 0, TimeSpan.Zero), "admin@fab.example", "Fabrikam", "Disable account", true,
            [new PlannedChange("anna@fab.example", "accountEnabled", "true", "false")], null));
        await log.AppendAsync(new AuditEntry(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero), "helpdesk@fab.example", "Fabrikam", "Reset password", false,
            [], "Access denied"));
        await log.AppendAsync(new AuditEntry(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero), "admin@fab.example", "Fabrikam", "Add to group", true,
            [new PlannedChange("carl@fab.example", "memberOf", null, "Finance"), new PlannedChange("dana@fab.example", "memberOf", null, "Finance")], null));
        var vm = new AuditLogViewModel(log, Clock);
        await vm.RefreshAsync();
        return (vm, log);
    }

    [Fact]
    public async Task Shows_all_entries_newest_first_in_local_time()
    {
        var (vm, _) = await CreateAsync();

        Assert.Equal(["Add to group", "Reset password", "Disable account"], vm.Entries.Select(e => e.Operation));
        Assert.Equal("2026-12-16 00:30:00", vm.Entries[2].TimeText);
        Assert.Equal("3 entries", vm.StatusText);
        Assert.Same(vm.Entries[0], vm.SelectedEntry);
    }

    [Fact]
    public async Task Entry_rows_summarise_changes()
    {
        var (vm, _) = await CreateAsync();

        Assert.Equal("carl@fab.example, dana@fab.example (2 changes)", vm.Entries[0].Summary);
        Assert.Equal("Access denied", vm.Entries[1].Summary);
        Assert.Equal("Failed", vm.Entries[1].OutcomeText);
        Assert.Equal("anna@fab.example: accountEnabled", vm.Entries[2].Summary);
        var change = vm.Entries[0].Changes[0];
        Assert.Equal("—", change.Before);
        Assert.Equal("Finance", change.After);
    }

    [Fact]
    public async Task Typing_in_search_filters()
    {
        var (vm, _) = await CreateAsync();

        vm.SearchText = "ANNA";
        await vm.PendingLoad!;

        Assert.Equal(["Disable account"], vm.Entries.Select(e => e.Operation));
        Assert.Equal("1 entry", vm.StatusText);
    }

    [Fact]
    public async Task Outcome_filter()
    {
        var (vm, _) = await CreateAsync();

        vm.Outcome = AuditOutcome.Failed;
        await vm.PendingLoad!;

        Assert.Equal(["Reset password"], vm.Entries.Select(e => e.Operation));
    }

    [Fact]
    public async Task Date_filters_use_whole_local_days()
    {
        var (vm, _) = await CreateAsync();

        vm.FromDate = new DateTime(2026, 12, 16);
        vm.ToDate = new DateTime(2026, 12, 16);
        await vm.PendingLoad!;

        // The 00:30 local entry belongs to the 16th even though it is the 15th in UTC; the 17th is excluded.
        Assert.Equal(["Reset password", "Disable account"], vm.Entries.Select(e => e.Operation));
        var query = vm.BuildQuery();
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 23, 0, 0, TimeSpan.Zero), query.Since);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 23, 0, 0, TimeSpan.Zero), query.Until);
    }

    [Fact]
    public async Task No_match_and_clear_filters()
    {
        var (vm, _) = await CreateAsync();

        vm.SearchText = "nobody";
        await vm.PendingLoad!;
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
        Assert.Equal("No entries match the filter.", vm.StatusText);

        vm.ClearFiltersCommand.Execute(null);
        await vm.PendingLoad!;
        Assert.Equal(3, vm.Entries.Count);
        Assert.Equal(string.Empty, vm.SearchText);
    }

    [Fact]
    public async Task Empty_log_says_so()
    {
        var vm = new AuditLogViewModel(new InMemoryAuditLog(), Clock);

        await vm.RefreshAsync();

        Assert.Equal("No changes have been logged yet.", vm.StatusText);
    }

    [Fact]
    public async Task Refresh_picks_up_new_entries()
    {
        var (vm, log) = await CreateAsync();
        await log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "admin@fab.example", "Fabrikam", "Offboard user", true, [], null));

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Offboard user", vm.Entries[0].Operation);
    }

    [Fact]
    public async Task Refresh_keeps_the_selected_entry()
    {
        var (vm, log) = await CreateAsync();
        vm.SelectedEntry = vm.Entries[1];
        await log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "admin@fab.example", "Fabrikam", "Offboard user", true, [], null));

        await vm.RefreshAsync();

        Assert.Equal("Reset password", vm.SelectedEntry!.Operation);
    }

    [Fact]
    public async Task Verify_is_only_offered_for_verifiable_logs()
    {
        var (vm, _) = await CreateAsync();

        Assert.False(vm.CanVerify);
        Assert.False(vm.VerifyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Verify_reports_an_intact_sqlite_log()
    {
        using var db = new TempDatabase();
        await db.Log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "admin@fab.example", "Fabrikam", "Disable account", true, [], null));
        var vm = new AuditLogViewModel(db.Log, Clock);

        await vm.VerifyCommand.ExecuteAsync(null);

        Assert.True(vm.IsIntact);
        Assert.Equal("Log intact: all 1 entries match their checksums.", vm.IntegrityText);
    }
}
